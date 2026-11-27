using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Binding;

/// <summary>
/// Базовий вузол типізованої SQL-команди, готової до виконання.
/// </summary>
public abstract record BoundStatement;

public sealed record BoundCreateTableStatement(
    string TableName,
    Schema Schema) : BoundStatement;

public sealed record BoundDropTableStatement(string TableName) : BoundStatement;

/// <summary>
/// Кожен рядок у Rows вже вирівняний за порядком колонок Table.Schema
/// (пропущені nullable-колонки заповнені BoundLiteralExpression(DataValue.Null)).
/// </summary>
public sealed record BoundInsertStatement(
    TableMetadata Table,
    IReadOnlyList<IReadOnlyList<BoundExpression>> Rows) : BoundStatement;

public sealed record BoundSelectColumn(
    string OutputName,
    BoundExpression Expression);

public sealed record BoundOrderByItem(
    BoundExpression Expression,
    bool IsDescending);

/// <summary>
/// Один JOIN: таблиця та умова ON. Індекси колонок в умові відповідають
/// об'єднаному рядку "головна таблиця + усі JOIN-таблиці до цього включно".
/// </summary>
public sealed record BoundJoin(
    TableMetadata Table,
    BoundExpression Condition);

public sealed record BoundSelectStatement(
    TableMetadata Table,
    IReadOnlyList<BoundJoin> Joins,
    IReadOnlyList<BoundSelectColumn> Columns,
    Schema OutputSchema,
    BoundExpression? WhereClause,
    IReadOnlyList<BoundOrderByItem> OrderBy,
    int? Limit,
    int? Offset) : BoundStatement;

public sealed record BoundAssignment(
    int ColumnIndex,
    string ColumnName,
    BoundExpression Value);

public sealed record BoundUpdateStatement(
    TableMetadata Table,
    IReadOnlyList<BoundAssignment> Assignments,
    BoundExpression? WhereClause) : BoundStatement;

public sealed record BoundDeleteStatement(
    TableMetadata Table,
    BoundExpression? WhereClause) : BoundStatement;
    