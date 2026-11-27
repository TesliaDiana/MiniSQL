using System.Globalization;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Core.Parsing;

/// <summary>
/// Рекурсивний спадний (LL) парсер SQL-запитів.
/// Пріоритет виразів (від найнижчого до найвищого):
/// OR -> AND -> NOT -> (=, !=, <, <=, >, >=, IS [NOT] NULL) -> (+, -) -> (*, /) -> унарні (+, -) -> первинні.
/// </summary>
public sealed class Parser
{
    private const int MaxExpressionDepth = 128;

    private readonly IReadOnlyList<Token> _tokens;
    private int _position;
    private int _expressionDepth;

    public Parser(IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0 || tokens[^1].Type != TokenType.EndOfFile)
        {
            throw new ArgumentException("Token stream must terminate with EndOfFile.", nameof(tokens));
        }

        _tokens = tokens;
    }

    public static StatementNode Parse(string sql)
    {
        var tokens = new Lexer(sql).Tokenize();
        return new Parser(tokens).ParseStatement();
    }

    public static IReadOnlyList<StatementNode> ParseAll(string sql)
    {
        var tokens = new Lexer(sql).Tokenize();
        return new Parser(tokens).ParseScript();
    }

    /// <summary>
    /// Парсить рівно одну SQL-інструкцію (з опціональною крапкою з комою в кінці).
    /// </summary>
    public StatementNode ParseStatement()
    {
        if (Current.Type == TokenType.EndOfFile || Current.Type == TokenType.Semicolon)
        {
            throw SyntaxError("Expected SQL statement.", Current);
        }

        var statement = ParseSingleStatement();
        Match(TokenType.Semicolon);

        if (Current.Type != TokenType.EndOfFile)
        {
            throw SyntaxError($"Unexpected token '{Current.Lexeme}' after end of statement.", Current);
        }

        return statement;
    }

    /// <summary>
    /// Парсить скрипт із нуля або більше інструкцій, розділених крапкою з комою.
    /// </summary>
    public IReadOnlyList<StatementNode> ParseScript()
    {
        var statements = new List<StatementNode>();

        while (Current.Type != TokenType.EndOfFile)
        {
            while (Match(TokenType.Semicolon))
            {
            }

            if (Current.Type == TokenType.EndOfFile)
            {
                break;
            }

            statements.Add(ParseSingleStatement());

            if (Current.Type != TokenType.EndOfFile)
            {
                Expect(TokenType.Semicolon, "Expected ';' between SQL statements.");
            }
        }

        return statements;
    }

    private Token Current => _tokens[_position];
    private Token Peek(int offset) =>
        _position + offset < _tokens.Count ? _tokens[_position + offset] : _tokens[^1];

    private Token Advance()
    {
        var token = _tokens[_position];
        if (token.Type != TokenType.EndOfFile)
        {
            _position++;
        }

        return token;
    }

    private bool Match(TokenType type)
    {
        if (Current.Type != type)
        {
            return false;
        }

        Advance();
        return true;
    }

    private Token Expect(TokenType type, string message)
    {
        if (Current.Type != type)
        {
            throw SyntaxError(message, Current);
        }

        return Advance();
    }

    private Token ExpectIdentifier(string context) =>
        Expect(TokenType.Identifier, $"Expected {context}, got '{Describe(Current)}'.");

    private static SqlSyntaxException SyntaxError(string message, Token token) =>
        new(message, token.Line, token.Column);

    private static string Describe(Token token) =>
        token.Type == TokenType.EndOfFile ? "end of input" : token.Lexeme;

    // ==================== Інструкції (Statements) ====================

    private StatementNode ParseSingleStatement() => Current.Type switch
    {
        TokenType.Create => ParseCreateTable(),
        TokenType.Drop => ParseDropTable(),
        TokenType.Insert => ParseInsert(),
        TokenType.Select => ParseSelect(),
        TokenType.Update => ParseUpdate(),
        TokenType.Delete => ParseDelete(),
        _ => throw SyntaxError($"Unexpected token '{Describe(Current)}' at start of statement.", Current)
    };

    private CreateTableStatement ParseCreateTable()
    {
        Expect(TokenType.Create, "Expected 'CREATE'.");
        Expect(TokenType.Table, "Expected 'TABLE' after 'CREATE'.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        Expect(TokenType.LeftParen, "Expected '(' to begin column definitions.");
        var columns = new List<ColumnDefinitionNode>();

        if (Current.Type == TokenType.RightParen)
        {
            throw SyntaxError("CREATE TABLE must define at least one column.", Current);
        }

        do
        {
            columns.Add(ParseColumnDefinition());
        } while (Match(TokenType.Comma));

        Expect(TokenType.RightParen, "Expected ')' after column definitions.");
        return new CreateTableStatement(tableName, columns);
    }

    private ColumnDefinitionNode ParseColumnDefinition()
    {
        string name = ExpectIdentifier("column name").Lexeme;
        var (typeKind, maxLength) = ParseColumnType();

        bool isNullable = true;
        if (Match(TokenType.Not))
        {
            Expect(TokenType.Null, "Expected 'NULL' after 'NOT' in column constraint.");
            isNullable = false;
        }
        else if (Match(TokenType.Null))
        {
            isNullable = true;
        }

        return new ColumnDefinitionNode(name, typeKind, maxLength, isNullable);
    }

    private (SqlTypeKind TypeKind, int? MaxLength) ParseColumnType()
    {
        var token = Current;
        switch (token.Type)
        {
            case TokenType.Int:
                Advance();
                return (SqlTypeKind.Int, null);

            case TokenType.Text:
                Advance();
                return (SqlTypeKind.String, null);

            case TokenType.Varchar:
                Advance();
                int? maxLength = null;
                if (Match(TokenType.LeftParen))
                {
                    var lenToken = Expect(TokenType.IntegerLiteral, "Expected positive integer length for VARCHAR.");
                    if (!int.TryParse(lenToken.Lexeme, NumberStyles.None, CultureInfo.InvariantCulture, out int len) || len <= 0)
                    {
                        throw SyntaxError($"Invalid VARCHAR length '{lenToken.Lexeme}'.", lenToken);
                    }

                    Expect(TokenType.RightParen, "Expected ')' after VARCHAR length.");
                    maxLength = len;
                }

                return (SqlTypeKind.String, maxLength);

            case TokenType.Bool:
                Advance();
                return (SqlTypeKind.Bool, null);

            case TokenType.Double:
                Advance();
                return (SqlTypeKind.Double, null);

            default:
                throw SyntaxError($"Expected column data type, got '{Describe(token)}'.", token);
        }
    }

    private DropTableStatement ParseDropTable()
    {
        Expect(TokenType.Drop, "Expected 'DROP'.");
        Expect(TokenType.Table, "Expected 'TABLE' after 'DROP'.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        return new DropTableStatement(tableName);
    }

    private InsertStatement ParseInsert()
    {
        Expect(TokenType.Insert, "Expected 'INSERT'.");
        Expect(TokenType.Into, "Expected 'INTO' after 'INSERT'.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        List<string>? columnNames = null;
        if (Match(TokenType.LeftParen))
        {
            columnNames = [];
            if (Current.Type == TokenType.RightParen)
            {
                throw SyntaxError("Column list in INSERT cannot be empty.", Current);
            }

            do
            {
                columnNames.Add(ExpectIdentifier("column name").Lexeme);
            } while (Match(TokenType.Comma));

            Expect(TokenType.RightParen, "Expected ')' after column list.");
        }

        Expect(TokenType.Values, "Expected 'VALUES' in INSERT statement.");

        var rows = new List<IReadOnlyList<ExpressionNode>>();
        do
        {
            Expect(TokenType.LeftParen, "Expected '(' before row values.");
            if (Current.Type == TokenType.RightParen)
            {
                throw SyntaxError("VALUES tuple cannot be empty.", Current);
            }

            var row = new List<ExpressionNode>();
            do
            {
                row.Add(ParseExpression());
            } while (Match(TokenType.Comma));

            Expect(TokenType.RightParen, "Expected ')' after row values.");
            rows.Add(row);
        } while (Match(TokenType.Comma));

        return new InsertStatement(tableName, columnNames, rows);
    }

    private SelectStatement ParseSelect()
    {
        Expect(TokenType.Select, "Expected 'SELECT'.");

        var columns = new List<SelectItemNode>();
        do
        {
            columns.Add(ParseSelectItem());
        } while (Match(TokenType.Comma));

        Expect(TokenType.From, "Expected 'FROM' clause in SELECT statement.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        ExpressionNode? whereClause = null;
        if (Match(TokenType.Where))
        {
            whereClause = ParseExpression();
        }

        List<OrderByItem>? orderBy = null;
        if (Match(TokenType.Order))
        {
            Expect(TokenType.By, "Expected 'BY' after 'ORDER'.");
            orderBy = [];

            do
            {
                var expr = ParseExpression();
                bool isDesc = false;
                if (Match(TokenType.Desc))
                {
                    isDesc = true;
                }
                else
                {
                    Match(TokenType.Asc);
                }

                orderBy.Add(new OrderByItem(expr, isDesc));
            } while (Match(TokenType.Comma));
        }

        int? limit = null;
        if (Match(TokenType.Limit))
        {
            limit = ParseNonNegativeInt("LIMIT");
        }

        int? offset = null;
        if (Match(TokenType.Offset))
        {
            offset = ParseNonNegativeInt("OFFSET");
        }

        return new SelectStatement(columns, tableName, whereClause, orderBy, limit, offset);
    }

    private SelectItemNode ParseSelectItem()
    {
        if (Match(TokenType.Star))
        {
            return new StarSelectItem();
        }

        // Підтримка table.*
        if (Current.Type == TokenType.Identifier
            && Peek(1).Type == TokenType.Dot
            && Peek(2).Type == TokenType.Star)
        {
            string tableName = Advance().Lexeme;
            Advance(); // .
            Advance(); // *
            return new StarSelectItem(tableName);
        }

        var expr = ParseExpression();
        string? alias = null;

        if (Match(TokenType.As))
        {
            alias = ExpectIdentifier("column alias").Lexeme;
        }
        else if (Current.Type == TokenType.Identifier)
        {
            alias = Advance().Lexeme;
        }

        return new ExpressionSelectItem(expr, alias);
    }

    private int ParseNonNegativeInt(string clauseName)
    {
        var token = Expect(TokenType.IntegerLiteral, $"Expected non-negative integer after '{clauseName}'.");
        if (!int.TryParse(token.Lexeme, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
        {
            throw SyntaxError($"{clauseName} value '{token.Lexeme}' is out of Int32 range.", token);
        }

        return value;
    }

    private UpdateStatement ParseUpdate()
    {
        Expect(TokenType.Update, "Expected 'UPDATE'.");
        string tableName = ExpectIdentifier("table name").Lexeme;
        Expect(TokenType.Set, "Expected 'SET' after table name in UPDATE.");

        var assignments = new List<AssignmentNode>();
        do
        {
            string colName = ExpectIdentifier("column name").Lexeme;
            Expect(TokenType.Equal, "Expected '=' in SET assignment.");
            var valueExpr = ParseExpression();
            assignments.Add(new AssignmentNode(colName, valueExpr));
        } while (Match(TokenType.Comma));

        ExpressionNode? whereClause = null;
        if (Match(TokenType.Where))
        {
            whereClause = ParseExpression();
        }

        return new UpdateStatement(tableName, assignments, whereClause);
    }

    private DeleteStatement ParseDelete()
    {
        Expect(TokenType.Delete, "Expected 'DELETE'.");
        Expect(TokenType.From, "Expected 'FROM' after 'DELETE'.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        ExpressionNode? whereClause = null;
        if (Match(TokenType.Where))
        {
            whereClause = ParseExpression();
        }

        return new DeleteStatement(tableName, whereClause);
    }

    // ==================== Вирази (Expressions) ====================

    private ExpressionNode ParseExpression()
    {
        if (++_expressionDepth > MaxExpressionDepth)
        {
            throw SyntaxError($"Expression nesting exceeds maximum depth ({MaxExpressionDepth}).", Current);
        }

        try
        {
            return ParseOr();
        }
        finally
        {
            _expressionDepth--;
        }
    }

    private ExpressionNode ParseOr()
    {
        var left = ParseAnd();
        while (Match(TokenType.Or))
        {
            var right = ParseAnd();
            left = new BinaryExpression(left, BinaryOperator.Or, right);
        }

        return left;
    }

    private ExpressionNode ParseAnd()
    {
        var left = ParseNot();
        while (Match(TokenType.And))
        {
            var right = ParseNot();
            left = new BinaryExpression(left, BinaryOperator.And, right);
        }

        return left;
    }

    private ExpressionNode ParseNot()
    {
        if (Match(TokenType.Not))
        {
            EnterNesting();
            try
            {
                return new UnaryExpression(UnaryOperator.Not, ParseNot());
            }
            finally
            {
                _expressionDepth--;
            }
        }

        return ParseComparison();
    }

    private ExpressionNode ParseComparison()
    {
        var left = ParseAdditive();

        if (Match(TokenType.Is))
        {
            bool isNegated = Match(TokenType.Not);
            Expect(TokenType.Null, "Expected 'NULL' after 'IS'.");
            return new IsNullExpression(left, isNegated);
        }

        BinaryOperator? op = Current.Type switch
        {
            TokenType.Equal => BinaryOperator.Equal,
            TokenType.NotEqual => BinaryOperator.NotEqual,
            TokenType.Less => BinaryOperator.Less,
            TokenType.LessOrEqual => BinaryOperator.LessOrEqual,
            TokenType.Greater => BinaryOperator.Greater,
            TokenType.GreaterOrEqual => BinaryOperator.GreaterOrEqual,
            _ => null
        };

        if (op is not null)
        {
            Advance();
            var right = ParseAdditive();
            return new BinaryExpression(left, op.Value, right);
        }

        return left;
    }

    private ExpressionNode ParseAdditive()
    {
        var left = ParseMultiplicative();

        while (Current.Type is TokenType.Plus or TokenType.Minus)
        {
            var op = Advance().Type == TokenType.Plus ? BinaryOperator.Add : BinaryOperator.Subtract;
            var right = ParseMultiplicative();
            left = new BinaryExpression(left, op, right);
        }

        return left;
    }

    private ExpressionNode ParseMultiplicative()
    {
        var left = ParseUnary();

        while (Current.Type is TokenType.Star or TokenType.Slash)
        {
            var op = Advance().Type == TokenType.Star ? BinaryOperator.Multiply : BinaryOperator.Divide;
            var right = ParseUnary();
            left = new BinaryExpression(left, op, right);
        }

        return left;
    }

    private ExpressionNode ParseUnary()
    {
        if (Current.Type is TokenType.Minus or TokenType.Plus)
        {
            var op = Advance().Type == TokenType.Minus ? UnaryOperator.Negate : UnaryOperator.Plus;
            EnterNesting();
            try
            {
                return new UnaryExpression(op, ParseUnary());
            }
            finally
            {
                _expressionDepth--;
            }
        }

        return ParsePrimary();
    }

    private void EnterNesting()
    {
        if (++_expressionDepth > MaxExpressionDepth)
        {
            throw SyntaxError($"Expression nesting exceeds maximum depth ({MaxExpressionDepth}).", Current);
        }
    }

    private ExpressionNode ParsePrimary()
    {
        var token = Current;
        switch (token.Type)
        {
            case TokenType.IntegerLiteral:
                Advance();
                if (!long.TryParse(token.Lexeme, NumberStyles.None, CultureInfo.InvariantCulture, out long intVal))
                {
                    throw SyntaxError($"Integer literal '{token.Lexeme}' is out of Int64 range.", token);
                }

                return new LiteralExpression(LiteralKind.Integer, intVal);

            case TokenType.FloatLiteral:
                Advance();
                if (!double.TryParse(token.Lexeme, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double floatVal))
                {
                    throw SyntaxError($"Invalid floating-point literal '{token.Lexeme}'.", token);
                }

                return new LiteralExpression(LiteralKind.Float, floatVal);

            case TokenType.StringLiteral:
                Advance();
                return new LiteralExpression(LiteralKind.String, token.Lexeme);

            case TokenType.True:
                Advance();
                return new LiteralExpression(LiteralKind.Boolean, true);

            case TokenType.False:
                Advance();
                return new LiteralExpression(LiteralKind.Boolean, false);

            case TokenType.Null:
                Advance();
                return new LiteralExpression(LiteralKind.Null, null);

            case TokenType.Identifier:
                Advance();
                if (Match(TokenType.Dot))
                {
                    string colName = ExpectIdentifier("column name after '.'").Lexeme;
                    return new ColumnReferenceExpression(token.Lexeme, colName);
                }

                return new ColumnReferenceExpression(null, token.Lexeme);

            case TokenType.LeftParen:
                Advance();
                var inner = ParseExpression();
                Expect(TokenType.RightParen, "Expected ')' to close parenthesized expression.");
                return inner;

            default:
                throw SyntaxError($"Expected expression, got '{Describe(token)}'.", token);
        }
    }
}
