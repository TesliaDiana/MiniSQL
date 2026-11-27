using MiniSQL.Core.Common;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Core.Binding;

/// <summary>
/// Базовий вузол типізованого (зв'язаного) виразу після семантичного аналізу.
/// ResultType == null означає нетипізований NULL-літерал.
/// </summary>
public abstract record BoundExpression(DataType? ResultType);

public sealed record BoundLiteralExpression(DataValue Value)
    : BoundExpression(Value.Type);

public sealed record BoundColumnExpression(
    int ColumnIndex,
    string ColumnName,
    DataType ColumnType)
    : BoundExpression(ColumnType);

public sealed record BoundUnaryExpression(
    UnaryOperator Operator,
    BoundExpression Operand,
    DataType? ResultType)
    : BoundExpression(ResultType);

public sealed record BoundBinaryExpression(
    BoundExpression Left,
    BinaryOperator Operator,
    BoundExpression Right,
    DataType? ResultType)
    : BoundExpression(ResultType);

public sealed record BoundIsNullExpression(
    BoundExpression Operand,
    bool IsNegated)
    : BoundExpression(DataType.Boolean);
    