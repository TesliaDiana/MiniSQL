using System.Globalization;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Tests.Properties;

/// <summary>
/// Перетворює AST на канонічний текст для порівняння: записи (record) порівнюють IReadOnlyList за посиланням,
/// тому два структурно однакових дерева не були б рівні через Equals.
/// </summary>
internal static class AstDump
{
    public static string Statement(StatementNode statement) => statement switch
    {
        CreateTableStatement s =>
            "CREATE " + s.TableName + " [" + string.Join(", ", s.Columns.Select(ColumnDefinition)) + "]",

        DropTableStatement s => "DROP " + s.TableName,

        InsertStatement s =>
            "INSERT " + s.TableName
            + " cols=" + (s.ColumnNames is null ? "*" : string.Join(",", s.ColumnNames))
            + " rows=" + string.Join(" | ", s.Rows.Select(row => string.Join(", ", row.Select(Expr)))),

        SelectStatement s =>
            "SELECT [" + string.Join(", ", s.Columns.Select(SelectItem)) + "] FROM " + s.TableName
            + " JOINS [" + string.Join(" | ",
                (s.Joins ?? Array.Empty<JoinClause>()).Select(j => j.TableName + " ON " + Expr(j.Condition))) + "]"
            + " WHERE " + Optional(s.WhereClause)
            + " ORDER [" + string.Join(", ",
                (s.OrderBy ?? Array.Empty<OrderByItem>()).Select(o => Expr(o.Expression) + (o.IsDescending ? " DESC" : " ASC"))) + "]"
            + " LIMIT " + (s.Limit?.ToString() ?? "-")
            + " OFFSET " + (s.Offset?.ToString() ?? "-"),

        UpdateStatement s =>
            "UPDATE " + s.TableName
            + " SET [" + string.Join(", ", s.Assignments.Select(a => a.ColumnName + " = " + Expr(a.Value))) + "]"
            + " WHERE " + Optional(s.WhereClause),

        DeleteStatement s => "DELETE " + s.TableName + " WHERE " + Optional(s.WhereClause),

        _ => throw new ArgumentOutOfRangeException(nameof(statement), statement.GetType().Name)
    };

    public static string Expr(ExpressionNode expression) => expression switch
    {
        LiteralExpression l => l.Kind + ":" + Convert.ToString(l.Value, CultureInfo.InvariantCulture),
        ColumnReferenceExpression c => (c.TableName ?? string.Empty) + "." + c.ColumnName,
        UnaryExpression u => "(" + u.Operator + " " + Expr(u.Operand) + ")",
        BinaryExpression b => "(" + Expr(b.Left) + " " + b.Operator + " " + Expr(b.Right) + ")",
        IsNullExpression n => "(" + Expr(n.Operand) + (n.IsNegated ? " IS NOT NULL)" : " IS NULL)"),
        _ => throw new ArgumentOutOfRangeException(nameof(expression), expression.GetType().Name)
    };

    private static string Optional(ExpressionNode? expression) => expression is null ? "-" : Expr(expression);

    private static string ColumnDefinition(ColumnDefinitionNode c) =>
        c.Name + ":" + c.TypeKind + ":" + (c.MaxLength?.ToString() ?? "-") + ":" + (c.IsNullable ? "NULL" : "NOT NULL");

    private static string SelectItem(SelectItemNode item) => item switch
    {
        StarSelectItem s => (s.TableName ?? string.Empty) + ".*",
        ExpressionSelectItem e => Expr(e.Expression) + " AS " + (e.Alias ?? "-"),
        _ => throw new ArgumentOutOfRangeException(nameof(item), item.GetType().Name)
    };
}
