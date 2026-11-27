namespace MiniSQL.Core.Parsing.Ast;

public enum SqlTypeKind
{
    Int,
    String,
    Bool,
    Double
}

/// <summary>
/// Базовий вузол синтаксичного дерева для верхньорівневих SQL-команд.
/// </summary>
public abstract record StatementNode;

public sealed record ColumnDefinitionNode(
    string Name,
    SqlTypeKind TypeKind,
    int? MaxLength,
    bool IsNullable);

public sealed record CreateTableStatement(
    string TableName,
    IReadOnlyList<ColumnDefinitionNode> Columns) : StatementNode;

public sealed record DropTableStatement(string TableName) : StatementNode;

public sealed record InsertStatement(
    string TableName,
    IReadOnlyList<string>? ColumnNames,
    IReadOnlyList<IReadOnlyList<ExpressionNode>> Rows) : StatementNode;

public abstract record SelectItemNode;

public sealed record StarSelectItem(string? TableName = null) : SelectItemNode;

public sealed record ExpressionSelectItem(
    ExpressionNode Expression,
    string? Alias = null) : SelectItemNode;

public sealed record OrderByItem(
    ExpressionNode Expression,
    bool IsDescending = false);

/// <summary>
/// Один INNER JOIN: таблиця, що приєднується, та умова ON.
/// </summary>
public sealed record JoinClause(string TableName, ExpressionNode Condition);

public sealed record SelectStatement(
    IReadOnlyList<SelectItemNode> Columns,
    string TableName,
    ExpressionNode? WhereClause = null,
    IReadOnlyList<OrderByItem>? OrderBy = null,
    int? Limit = null,
    int? Offset = null,
    IReadOnlyList<JoinClause>? Joins = null) : StatementNode;

public sealed record AssignmentNode(string ColumnName, ExpressionNode Value);

public sealed record UpdateStatement(
    string TableName,
    IReadOnlyList<AssignmentNode> Assignments,
    ExpressionNode? WhereClause = null) : StatementNode;

public sealed record DeleteStatement(
    string TableName,
    ExpressionNode? WhereClause = null) : StatementNode;
    