using System.Globalization;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Core.Parsing;

/// <summary>
/// Рекурсивний спадний парсер SQL-інструкцій із Pratt-парсингом виразів (Binding Power).
/// Пріоритети (від найнижчого): OR -> AND -> NOT -> (=, !=, <>, IS [NOT] NULL) 
/// -> (<, <=, >, >=) -> (+, -) -> (*, /) -> унарні (+, -).
/// </summary>
public sealed class Parser
{
    private const int MaxExpressionDepth = 128;

    // Binding Power: чим більше число, тим сильніше оператор "тримає" операнди
    private const int BpOr = 1;
    private const int BpAnd = 3;
    private const int BpNot = 5;
    private const int BpEquality = 7;   // =, !=, <>, IS [NOT] NULL
    private const int BpRelational = 8; // <, <=, >, >= (зв'язують сильніше за =, як у SQLite)
    private const int BpAdditive = 9;
    private const int BpMultiplicative = 11;
    private const int BpUnary = 13;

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
        else
        {
            Match(TokenType.Null); // явне NULL означає те саме, що значення за замовчуванням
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

        // DISTINCT не підтримується. Без цієї перевірки "SELECT DISTINCT a" читається як колонка DISTINCT з аліасом a
        if (Current.Type == TokenType.Identifier
            && Current.Lexeme.Equals("DISTINCT", StringComparison.OrdinalIgnoreCase)
            && Peek(1).Type is not (TokenType.Comma or TokenType.From or TokenType.Dot))
        {
            throw SyntaxError("DISTINCT is not supported.", Current);
        }

        var columns = new List<SelectItemNode>();
        do
        {
            columns.Add(ParseSelectItem());
        } while (Match(TokenType.Comma));

        Expect(TokenType.From, "Expected 'FROM' clause in SELECT statement.");
        string tableName = ExpectIdentifier("table name").Lexeme;

        var joins = new List<JoinClause>();
        while (Current.Type is TokenType.Inner or TokenType.Join)
        {
            if (Match(TokenType.Inner))
            {
                Expect(TokenType.Join, "Expected 'JOIN' after 'INNER'.");
            }
            else
            {
                Advance(); // Голе JOIN трактуємо як INNER JOIN
            }

            string joinTableName = ExpectIdentifier("table name").Lexeme;
            Expect(TokenType.On, "Expected 'ON' after joined table name.");
            joins.Add(new JoinClause(joinTableName, ParseExpression()));
        }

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

        return new SelectStatement(
            columns, tableName, whereClause, orderBy, limit, offset, joins.Count > 0 ? joins : null);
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
        EnterNesting();
        try
        {
            return ParseBindingPower(0);
        }
        finally
        {
            _expressionDepth--;
        }
    }

    private void EnterNesting()
    {
        if (++_expressionDepth > MaxExpressionDepth)
        {
            throw SyntaxError($"Expression nesting exceeds maximum depth ({MaxExpressionDepth}).", Current);
        }
    }

    /// <summary>
    /// Ядро Pratt-парсера: парсить вираз, поки наступний оператор має Binding Power не менший за minBp.
    /// </summary>
    private ExpressionNode ParseBindingPower(int minBp)
    {
        // Кожен оператор у ланцюжку (a + b + c ...) робить ліве піддерево на рівень глибшим.
        // Рахуємо їх разом із вкладеністю: інакше "1+1+1+..." на 100 000 членів дав би дерево,
        // на якому Binder та ExpressionEvaluator вичерпали б стек (StackOverflow неможливо перехопити).
        int chainLength = 0;

        try
        {
            var left = ParsePrefix();

            while (true)
            {
                // IS [NOT] NULL — постфіксний оператор із пріоритетом порівняння
                if (Current.Type == TokenType.Is)
                {
                    if (BpEquality < minBp)
                    {
                        break;
                    }

                    Advance();
                    bool isNegated = Match(TokenType.Not);
                    Expect(TokenType.Null, "Expected 'NULL' after 'IS'.");

                    chainLength++;
                    EnterNesting();
                    left = new IsNullExpression(left, isNegated);
                    continue;
                }

                if (!TryGetInfix(Current.Type, out var op, out int bp) || bp < minBp)
                {
                    break;
                }

                Advance();
                chainLength++;
                EnterNesting();
                var right = ParseBindingPower(bp + 1); // +1 дає ліву асоціативність
                left = new BinaryExpression(left, op, right);
            }

            return left;
        }
        finally
        {
            _expressionDepth -= chainLength;
        }
    }

    private ExpressionNode ParsePrefix()
    {
        switch (Current.Type)
        {
            case TokenType.Not:
                Advance();
                EnterNesting();
                try
                {
                    return new UnaryExpression(UnaryOperator.Not, ParseBindingPower(BpNot));
                }
                finally
                {
                    _expressionDepth--;
                }

            case TokenType.Minus:
            case TokenType.Plus:
                var op = Advance().Type == TokenType.Minus ? UnaryOperator.Negate : UnaryOperator.Plus;
                EnterNesting();
                try
                {
                    return new UnaryExpression(op, ParseBindingPower(BpUnary));
                }
                finally
                {
                    _expressionDepth--;
                }

            default:
                return ParsePrimary();
        }
    }

    private static bool TryGetInfix(TokenType type, out BinaryOperator op, out int bindingPower)
    {
        switch (type)
        {
            case TokenType.Or: op = BinaryOperator.Or; bindingPower = BpOr; return true;
            case TokenType.And: op = BinaryOperator.And; bindingPower = BpAnd; return true;
            case TokenType.Equal: op = BinaryOperator.Equal; bindingPower = BpEquality; return true;
            case TokenType.NotEqual: op = BinaryOperator.NotEqual; bindingPower = BpEquality; return true;
            case TokenType.Less: op = BinaryOperator.Less; bindingPower = BpRelational; return true;
            case TokenType.LessOrEqual: op = BinaryOperator.LessOrEqual; bindingPower = BpRelational; return true;
            case TokenType.Greater: op = BinaryOperator.Greater; bindingPower = BpRelational; return true;
            case TokenType.GreaterOrEqual: op = BinaryOperator.GreaterOrEqual; bindingPower = BpRelational; return true;
            case TokenType.Plus: op = BinaryOperator.Add; bindingPower = BpAdditive; return true;
            case TokenType.Minus: op = BinaryOperator.Subtract; bindingPower = BpAdditive; return true;
            case TokenType.Star: op = BinaryOperator.Multiply; bindingPower = BpMultiplicative; return true;
            case TokenType.Slash: op = BinaryOperator.Divide; bindingPower = BpMultiplicative; return true;
            default: op = default; bindingPower = 0; return false;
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

                // .NET повертає Infinity для надто великих чисел замість помилки
                if (double.IsInfinity(floatVal))
                {
                    throw SyntaxError("Floating-point literal is out of range.", token);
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
