using System.Collections.Frozen;
using System.Text;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Parsing;

/// <summary>
/// Перетворює сирий SQL-рядок у плоский список токенів з точним відстеженням рядка й колонки.
/// </summary>
public sealed class Lexer
{
    private static readonly FrozenDictionary<string, TokenType> Keywords =
        new Dictionary<string, TokenType>(StringComparer.OrdinalIgnoreCase)
        {
            ["CREATE"] = TokenType.Create,
            ["TABLE"] = TokenType.Table,
            ["DROP"] = TokenType.Drop,
            ["NOT"] = TokenType.Not,
            ["NULL"] = TokenType.Null,
            ["INT"] = TokenType.Int,
            ["INTEGER"] = TokenType.Int,
            ["TEXT"] = TokenType.Text,
            ["STRING"] = TokenType.Text,
            ["VARCHAR"] = TokenType.Varchar,
            ["BOOL"] = TokenType.Bool,
            ["BOOLEAN"] = TokenType.Bool,
            ["DOUBLE"] = TokenType.Double,
            ["FLOAT"] = TokenType.Double,

            ["INSERT"] = TokenType.Insert,
            ["INTO"] = TokenType.Into,
            ["VALUES"] = TokenType.Values,
            ["SELECT"] = TokenType.Select,
            ["FROM"] = TokenType.From,
            ["WHERE"] = TokenType.Where,
            ["UPDATE"] = TokenType.Update,
            ["SET"] = TokenType.Set,
            ["DELETE"] = TokenType.Delete,
            ["ORDER"] = TokenType.Order,
            ["BY"] = TokenType.By,
            ["ASC"] = TokenType.Asc,
            ["DESC"] = TokenType.Desc,
            ["LIMIT"] = TokenType.Limit,
            ["OFFSET"] = TokenType.Offset,
            ["AS"] = TokenType.As,
            ["INNER"] = TokenType.Inner,
            ["JOIN"] = TokenType.Join,
            ["ON"] = TokenType.On,

            ["AND"] = TokenType.And,
            ["OR"] = TokenType.Or,
            ["IS"] = TokenType.Is,
            ["TRUE"] = TokenType.True,
            ["FALSE"] = TokenType.False
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly string _source;
    private int _position;
    private int _line = 1;
    private int _column = 1;

    public Lexer(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public List<Token> Tokenize()
    {
        var tokens = new List<Token>();

        while (!IsAtEnd)
        {
            SkipWhitespaceAndComments();
            if (IsAtEnd)
            {
                break;
            }

            tokens.Add(ReadNextToken());
        }

        tokens.Add(new Token(TokenType.EndOfFile, string.Empty, _line, _column));
        return tokens;
    }

    private bool IsAtEnd => _position >= _source.Length;
    private char Current => _source[_position];
    private char PeekNext() => _position + 1 < _source.Length ? _source[_position + 1] : '\0';

    private char Advance()
    {
        char ch = _source[_position++];
        if (ch == '\r')
        {
            if (!IsAtEnd && _source[_position] == '\n')
            {
                _column++; // "\r\n" це один перенос: рядок збільшить наступний '\n'
            }
            else
            {
                _line++; // одинокий '\r' теж вважається переносом
                _column = 1;
            }
        }
        else if (ch == '\n')
        {
            _line++;
            _column = 1;
        }
        else
        {
            _column++;
        }

        return ch;
    }

    private void SkipWhitespaceAndComments()
    {
        while (!IsAtEnd)
        {
            if (char.IsWhiteSpace(Current))
            {
                Advance();
                continue;
            }

            // Однорядковий коментар: -- ...
            if (Current == '-' && PeekNext() == '-')
            {
                Advance();
                Advance();
                while (!IsAtEnd && Current != '\n' && Current != '\r')
                {
                    Advance();
                }

                continue;
            }

            // Багаторядковий коментар: /* ... */
            if (Current == '/' && PeekNext() == '*')
            {
                int startLine = _line;
                int startCol = _column;
                Advance();
                Advance();

                bool closed = false;
                while (!IsAtEnd)
                {
                    if (Current == '*' && PeekNext() == '/')
                    {
                        Advance();
                        Advance();
                        closed = true;
                        break;
                    }

                    Advance();
                }

                if (!closed)
                {
                    throw new SqlSyntaxException("Unterminated block comment.", startLine, startCol);
                }

                continue;
            }

            break;
        }
    }

    private Token ReadNextToken()
    {
        int startLine = _line;
        int startCol = _column;
        char ch = Current;

        if (ch == '\'')
        {
            return ReadStringLiteral(startLine, startCol);
        }

        if (IsAsciiDigit(ch))
        {
            return ReadNumberLiteral(startLine, startCol);
        }

        if (char.IsLetter(ch) || ch == '_')
        {
            return ReadIdentifierOrKeyword(startLine, startCol);
        }

        Advance();

        return ch switch
        {
            '(' => new Token(TokenType.LeftParen, "(", startLine, startCol),
            ')' => new Token(TokenType.RightParen, ")", startLine, startCol),
            ',' => new Token(TokenType.Comma, ",", startLine, startCol),
            ';' => new Token(TokenType.Semicolon, ";", startLine, startCol),
            '.' => new Token(TokenType.Dot, ".", startLine, startCol),
            '+' => new Token(TokenType.Plus, "+", startLine, startCol),
            '-' => new Token(TokenType.Minus, "-", startLine, startCol),
            '*' => new Token(TokenType.Star, "*", startLine, startCol),
            '/' => new Token(TokenType.Slash, "/", startLine, startCol),
            '=' => new Token(TokenType.Equal, "=", startLine, startCol),
            '!' => Match('=')
                ? new Token(TokenType.NotEqual, "!=", startLine, startCol)
                : throw new SqlSyntaxException("Unexpected character '!'. Did you mean '!='?", startLine, startCol),
            '<' => Match('=')
                ? new Token(TokenType.LessOrEqual, "<=", startLine, startCol)
                : Match('>')
                    ? new Token(TokenType.NotEqual, "<>", startLine, startCol)
                    : new Token(TokenType.Less, "<", startLine, startCol),
            '>' => Match('=')
                ? new Token(TokenType.GreaterOrEqual, ">=", startLine, startCol)
                : new Token(TokenType.Greater, ">", startLine, startCol),
            _ => throw new SqlSyntaxException($"Unexpected character '{ch}'.", startLine, startCol)
        };
    }

    private bool Match(char expected)
    {
        if (IsAtEnd || Current != expected)
        {
            return false;
        }

        Advance();
        return true;
    }

    private Token ReadStringLiteral(int startLine, int startCol)
    {
        Advance(); // Пропускаємо відкриваючу лапку '
        var sb = new StringBuilder();

        while (!IsAtEnd)
        {
            char ch = Advance();
            if (ch == '\'')
            {
                // Стандартне SQL-екранування: '' всередині рядка означає один символ '
                if (!IsAtEnd && Current == '\'')
                {
                    Advance();
                    sb.Append('\'');
                    continue;
                }

                return new Token(TokenType.StringLiteral, sb.ToString(), startLine, startCol);
            }

            sb.Append(ch);
        }

        throw new SqlSyntaxException("Unterminated string literal.", startLine, startCol);
    }

    // char.IsDigit повертає true і для арабських, деванагарі та інших Unicode-цифр, які парсер чисел не розуміє
    private static bool IsAsciiDigit(char ch) => ch is >= '0' and <= '9';

    private Token ReadNumberLiteral(int startLine, int startCol)
    {
        int startPos = _position;
        while (!IsAtEnd && IsAsciiDigit(Current))
        {
            Advance();
        }

        bool isFloat = false;
        if (!IsAtEnd && Current == '.' && IsAsciiDigit(PeekNext()))
        {
            isFloat = true;
            Advance(); // Споживаємо крапку
            while (!IsAtEnd && IsAsciiDigit(Current))
            {
                Advance();
            }
        }

        string lexeme = _source[startPos.._position];

        if (!IsAtEnd && (char.IsLetterOrDigit(Current) || Current == '_'))
        {
            throw new SqlSyntaxException(
                $"Invalid numeric literal '{lexeme}{Current}': a number cannot be directly followed by a letter.",
                startLine, startCol);
        }

        return new Token(isFloat ? TokenType.FloatLiteral : TokenType.IntegerLiteral, lexeme, startLine, startCol);
    }

    private Token ReadIdentifierOrKeyword(int startLine, int startCol)
    {
        int startPos = _position;
        while (!IsAtEnd && (char.IsLetterOrDigit(Current) || Current == '_'))
        {
            Advance();
        }

        string lexeme = _source[startPos.._position];
        TokenType type = Keywords.GetValueOrDefault(lexeme, TokenType.Identifier);
        return new Token(type, lexeme, startLine, startCol);
    }
}
