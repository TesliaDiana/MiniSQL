using MiniSQL.Core.Common;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Core.Binding;

/// <summary>
/// Базовий вузол типізованого виразу після семантичного аналізу.
/// ResultType == null означає нетипізований NULL-вираз (наприклад, літерал NULL).
/// </summary>
public abstract record BoundExpression(DataType? ResultType);

public sealed record BoundLiteralExpression(DataValue Value)
    : BoundExpression(Value.Type);

/// <param name="ColumnIndex">
/// Індекс у рядку, який бачить вираз: для SELECT із JOIN це об'єднаний рядок
/// "головна таблиця + JOIN-таблиці", для INSERT/UPDATE/DELETE це рядок однієї таблиці.
/// </param>
public sealed record BoundColumnExpression(
    int ColumnIndex,
    string ColumnName,
    DataType ColumnType) : BoundExpression(ColumnType);

/// <summary>
/// Явне приведення типу, додане біндером (наприклад, Int32 -> Double).
/// </summary>
public sealed record BoundCastExpression(
    BoundExpression Operand,
    DataType TargetType) : BoundExpression(TargetType);

public sealed record BoundUnaryExpression(
    UnaryOperator Operator,
    BoundExpression Operand,
    DataType? ResultType) : BoundExpression(ResultType);

public sealed record BoundBinaryExpression(
    BoundExpression Left,
    BinaryOperator Operator,
    BoundExpression Right,
    DataType? ResultType) : BoundExpression(ResultType);

public sealed record BoundIsNullExpression(
    BoundExpression Operand,
    bool IsNegated) : BoundExpression(DataType.Boolean);
    