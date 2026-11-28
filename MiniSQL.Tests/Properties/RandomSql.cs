using System.Globalization;
using System.Text;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Tests.Properties;

/// <summary>
/// Генератори SQL: (1) варіанти запису однієї й тієї ж інструкції з випадковим регістром ключових слів,
/// пробілами та коментарями; (2) випадкові дерева виразів та їх повністю дужковий SQL-запис.
/// </summary>
internal static class RandomSql
{
    // Кожен токен окремим елементом: рядкові літерали з пробілами лишаються цілими токенами
    public static readonly string[][] Templates =
    [
        ["CREATE", "TABLE", "users", "(", "id", "INT", "NOT", "NULL", ",", "name", "VARCHAR", "(", "64", ")", ",",
            "bio", "TEXT", ",", "score", "DOUBLE", ",", "active", "BOOL", ")", ";"],

        ["DROP", "TABLE", "users", ";"],

        ["INSERT", "INTO", "users", "(", "id", ",", "name", ")", "VALUES", "(", "1", ",", "'O''Brien'", ")", ",",
            "(", "2", ",", "NULL", ")", ";"],

        ["SELECT", "u", ".", "*", ",", "id", "AS", "user_id", ",", "age", "+", "1", "next_age", "FROM", "users",
            "WHERE", "active", "=", "TRUE", "AND", "bio", "IS", "NOT", "NULL", "ORDER", "BY", "age", "DESC", ",",
            "id", "ASC", "LIMIT", "20", "OFFSET", "5", ";"],

        ["SELECT", "users", ".", "name", ",", "orders", ".", "total", "FROM", "users", "INNER", "JOIN", "orders",
            "ON", "users", ".", "id", "=", "orders", ".", "user_id", "JOIN", "items", "ON", "orders", ".", "id",
            "=", "items", ".", "order_id", "WHERE", "NOT", "(", "orders", ".", "total", "<", "10.5", "OR", "items",
            ".", "qty", "<>", "0", ")", ";"],

        ["UPDATE", "users", "SET", "age", "=", "age", "+", "1", ",", "name", "=", "'Max Payne'", "WHERE", "id", "=",
            "7", ";"],

        ["DELETE", "FROM", "users", "WHERE", "age", "<", "18", "AND", "name", "!=", "'x'", ";"]
    ];

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREATE", "TABLE", "DROP", "NOT", "NULL", "INT", "TEXT", "VARCHAR", "BOOL", "DOUBLE",
        "INSERT", "INTO", "VALUES", "SELECT", "FROM", "WHERE", "UPDATE", "SET", "DELETE",
        "ORDER", "BY", "ASC", "DESC", "LIMIT", "OFFSET", "AS", "INNER", "JOIN", "ON",
        "AND", "OR", "IS", "TRUE", "FALSE"
    };

    private static readonly string[] Whitespace = [" ", "  ", "\t", "\n", "\r\n", "\r", " \n\t "];

    private static readonly string[] Comments =
        ["/* note */", "/* ; ' -- */", "/**/", "-- line comment; 'x'\n", "-- \r\n"];

    public static string Canonical(string[] template) => string.Join(" ", template);

    public static string Variant(string[] template, Random rng)
    {
        var sb = new StringBuilder();
        sb.Append(RandomSeparator(rng, allowEmpty: true));

        for (int i = 0; i < template.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(RandomSeparator(rng, allowEmpty: false));
            }

            sb.Append(Keywords.Contains(template[i]) ? RandomCase(template[i], rng) : template[i]);
        }

        sb.Append(RandomSeparator(rng, allowEmpty: true));
        return sb.ToString();
    }

    private static string RandomSeparator(Random rng, bool allowEmpty)
    {
        if (allowEmpty && rng.Next(3) == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Whitespace[rng.Next(Whitespace.Length)]);
        if (rng.Next(4) == 0)
        {
            sb.Append(Comments[rng.Next(Comments.Length)]);
            sb.Append(Whitespace[rng.Next(Whitespace.Length)]);
        }

        return sb.ToString();
    }

    private static string RandomCase(string word, Random rng)
    {
        char[] chars = word.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = rng.Next(2) == 0 ? char.ToUpperInvariant(chars[i]) : char.ToLowerInvariant(chars[i]);
        }

        return new string(chars);
    }

    // ---------- Випадкові вирази ----------

    private static readonly string[] Identifiers = ["a", "b", "c", "price", "qty"];
    private static readonly string[] TableNames = ["t", "users"];
    private static readonly string[] TextAlphabet = ["a", "B", " ", "'", ";", "-", "/", "*", "_", "1", "Ж", "🙂"];

    private static readonly UnaryOperator[] UnaryOperators =
        [UnaryOperator.Not, UnaryOperator.Negate, UnaryOperator.Plus];

    private static readonly BinaryOperator[] BinaryOperators = Enum.GetValues<BinaryOperator>();

    public static ExpressionNode RandomExpression(Random rng, int depth)
    {
        if (depth <= 0 || rng.Next(4) == 0)
        {
            return RandomLeaf(rng);
        }

        return rng.Next(5) switch
        {
            0 => new UnaryExpression(UnaryOperators[rng.Next(UnaryOperators.Length)], RandomExpression(rng, depth - 1)),
            1 => new IsNullExpression(RandomExpression(rng, depth - 1), rng.Next(2) == 0),
            _ => new BinaryExpression(
                RandomExpression(rng, depth - 1),
                BinaryOperators[rng.Next(BinaryOperators.Length)],
                RandomExpression(rng, depth - 1))
        };
    }

    private static ExpressionNode RandomLeaf(Random rng) => rng.Next(7) switch
    {
        0 => new LiteralExpression(LiteralKind.Integer, (long)rng.Next(0, 100000)),
        1 => new LiteralExpression(LiteralKind.Float, rng.Next(0, 1000) + 0.5), // завжди з дробовою частиною
        2 => new LiteralExpression(LiteralKind.String, RandomText(rng)),
        3 => new LiteralExpression(LiteralKind.Boolean, rng.Next(2) == 0),
        4 => new LiteralExpression(LiteralKind.Null, null),
        5 => new ColumnReferenceExpression(null, Identifiers[rng.Next(Identifiers.Length)]),
        _ => new ColumnReferenceExpression(
            TableNames[rng.Next(TableNames.Length)], Identifiers[rng.Next(Identifiers.Length)])
    };

    private static string RandomText(Random rng)
    {
        var sb = new StringBuilder();
        int length = rng.Next(0, 12);
        for (int i = 0; i < length; i++)
        {
            sb.Append(TextAlphabet[rng.Next(TextAlphabet.Length)]);
        }

        return sb.ToString();
    }

    /// <summary>
    /// SQL-запис виразу з дужками навколо кожного унарного, бінарного та IS NULL вузла:
    /// парсер має відновити точно те саме дерево.
    /// </summary>
    public static string Render(ExpressionNode expression) => expression switch
    {
        LiteralExpression { Kind: LiteralKind.Null } => "NULL",
        LiteralExpression { Kind: LiteralKind.Boolean } l => (bool)l.Value! ? "TRUE" : "FALSE",
        LiteralExpression { Kind: LiteralKind.Integer } l => Convert.ToString(l.Value, CultureInfo.InvariantCulture)!,
        LiteralExpression { Kind: LiteralKind.Float } l => ((double)l.Value!).ToString("R", CultureInfo.InvariantCulture),
        LiteralExpression { Kind: LiteralKind.String } l => "'" + ((string)l.Value!).Replace("'", "''") + "'",
        ColumnReferenceExpression c => c.TableName is null ? c.ColumnName : c.TableName + "." + c.ColumnName,
        UnaryExpression u => "(" + UnarySymbol(u.Operator) + " " + Render(u.Operand) + ")",
        BinaryExpression b => "(" + Render(b.Left) + " " + BinarySymbol(b.Operator) + " " + Render(b.Right) + ")",
        IsNullExpression n => "(" + Render(n.Operand) + (n.IsNegated ? " IS NOT NULL)" : " IS NULL)"),
        _ => throw new ArgumentOutOfRangeException(nameof(expression), expression.GetType().Name)
    };

    private static string UnarySymbol(UnaryOperator op) => op switch
    {
        UnaryOperator.Not => "NOT",
        UnaryOperator.Negate => "-",
        _ => "+"
    };

    private static string BinarySymbol(BinaryOperator op) => op switch
    {
        BinaryOperator.Or => "OR",
        BinaryOperator.And => "AND",
        BinaryOperator.Equal => "=",
        BinaryOperator.NotEqual => "<>",
        BinaryOperator.Less => "<",
        BinaryOperator.LessOrEqual => "<=",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterOrEqual => ">=",
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.Multiply => "*",
        BinaryOperator.Divide => "/",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null)
    };
}
