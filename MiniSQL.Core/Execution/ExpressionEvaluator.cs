using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Обчислює типізовані вирази (BoundExpression) поверх рядка значень із дотриманням
/// тризначної SQL-логіки (TRUE / FALSE / NULL) та правил NULL-пропагації.
/// </summary>
public static class ExpressionEvaluator
{
    public static DataValue Evaluate(BoundExpression expression) =>
        Evaluate(expression, Array.Empty<DataValue>());

    public static DataValue Evaluate(BoundExpression expression, IReadOnlyList<DataValue> row)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(row);

        return expression switch
        {
            BoundLiteralExpression literal => literal.Value,
            BoundColumnExpression column => EvaluateColumn(column, row),
            BoundCastExpression cast => EvaluateCast(cast, row),
            BoundUnaryExpression unary => EvaluateUnary(unary, row),
            BoundBinaryExpression binary => EvaluateBinary(binary, row),
            BoundIsNullExpression isNull => EvaluateIsNull(isNull, row),
            _ => throw new ExecutionException($"Unsupported bound expression: {expression.GetType().Name}.")
        };
    }

    /// <summary>
    /// Обчислює предикат (наприклад, WHERE): тільки TRUE проходить фільтр; FALSE і NULL повертають false.
    /// </summary>
    public static bool EvaluatePredicate(BoundExpression predicate, IReadOnlyList<DataValue> row)
    {
        var result = Evaluate(predicate, row);
        return !result.IsNull && result.AsBoolean;
    }

    private static DataValue EvaluateColumn(BoundColumnExpression column, IReadOnlyList<DataValue> row)
    {
        if (column.ColumnIndex < 0 || column.ColumnIndex >= row.Count)
        {
            throw new ExecutionException(
                $"Column '{column.ColumnName}' index {column.ColumnIndex} is out of range for row width {row.Count}.");
        }

        return row[column.ColumnIndex];
    }

    private static DataValue EvaluateIsNull(BoundIsNullExpression expr, IReadOnlyList<DataValue> row)
    {
        var value = Evaluate(expr.Operand, row);
        return DataValue.FromBoolean(expr.IsNegated ? !value.IsNull : value.IsNull);
    }

    private static DataValue EvaluateUnary(BoundUnaryExpression expr, IReadOnlyList<DataValue> row)
    {
        var value = Evaluate(expr.Operand, row);
        if (value.IsNull)
        {
            return DataValue.Null;
        }

        return expr.Operator switch
        {
            UnaryOperator.Not => DataValue.FromBoolean(!value.AsBoolean),
            UnaryOperator.Plus => value.Type switch
            {
                DataType.Int32 => value,
                DataType.Double => value,
                _ => throw new ExecutionException($"Unary '+' is not supported for type {value.Type}.")
            },
            UnaryOperator.Negate => value.Type switch
            {
                DataType.Int32 => NegateInt32(value.AsInt32),
                DataType.Double => DataValue.FromDouble(-value.AsDouble),
                _ => throw new ExecutionException($"Unary '-' is not supported for type {value.Type}.")
            },
            _ => throw new ExecutionException($"Unsupported unary operator: {expr.Operator}.")
        };
    }

    private static DataValue NegateInt32(int value)
    {
        try
        {
            return DataValue.FromInt32(checked(-value));
        }
        catch (OverflowException)
        {
            throw new ExecutionException($"Integer overflow while negating {value}.");
        }
    }

    private static DataValue EvaluateBinary(BoundBinaryExpression expr, IReadOnlyList<DataValue> row)
    {
        // Тризначна логіка (логіка Кліні) обчислюється окремо, бо FALSE AND NULL == FALSE, а TRUE OR NULL == TRUE.
        if (expr.Operator == BinaryOperator.And)
        {
            return EvaluateAnd(expr.Left, expr.Right, row);
        }

        if (expr.Operator == BinaryOperator.Or)
        {
            return EvaluateOr(expr.Left, expr.Right, row);
        }

        var left = Evaluate(expr.Left, row);
        var right = Evaluate(expr.Right, row);

        // Для всіх операторів порівняння й арифметики будь-який NULL дає NULL.
        if (left.IsNull || right.IsNull)
        {
            return DataValue.Null;
        }

        return expr.Operator switch
        {
            BinaryOperator.Equal or BinaryOperator.NotEqual or
            BinaryOperator.Less or BinaryOperator.LessOrEqual or
            BinaryOperator.Greater or BinaryOperator.GreaterOrEqual
                => EvaluateComparison(left, expr.Operator, right),

            BinaryOperator.Add or BinaryOperator.Subtract or
            BinaryOperator.Multiply or BinaryOperator.Divide
                => EvaluateArithmetic(left, expr.Operator, right),

            _ => throw new ExecutionException($"Unsupported binary operator: {expr.Operator}.")
        };
    }

    private static DataValue EvaluateAnd(BoundExpression leftExpr, BoundExpression rightExpr, IReadOnlyList<DataValue> row)
    {
        var left = Evaluate(leftExpr, row);
        if (!left.IsNull && !left.AsBoolean)
        {
            return DataValue.FromBoolean(false);
        }

        var right = Evaluate(rightExpr, row);
        if (!right.IsNull && !right.AsBoolean)
        {
            return DataValue.FromBoolean(false);
        }

        if (left.IsNull || right.IsNull)
        {
            return DataValue.Null;
        }

        return DataValue.FromBoolean(true);
    }

    private static DataValue EvaluateOr(BoundExpression leftExpr, BoundExpression rightExpr, IReadOnlyList<DataValue> row)
    {
        var left = Evaluate(leftExpr, row);
        if (!left.IsNull && left.AsBoolean)
        {
            return DataValue.FromBoolean(true);
        }

        var right = Evaluate(rightExpr, row);
        if (!right.IsNull && right.AsBoolean)
        {
            return DataValue.FromBoolean(true);
        }

        if (left.IsNull || right.IsNull)
        {
            return DataValue.Null;
        }

        return DataValue.FromBoolean(false);
    }

    private static DataValue EvaluateComparison(DataValue left, BinaryOperator op, DataValue right)
    {
        int cmp;
        if (left.Type == right.Type)
        {
            cmp = left.CompareTo(right);
        }
        else if (IsNumeric(left.Type) && IsNumeric(right.Type))
        {
            cmp = ToDouble(left).CompareTo(ToDouble(right));
        }
        else
        {
            throw new ExecutionException($"Cannot compare values of types {left.Type} and {right.Type}.");
        }

        bool result = op switch
        {
            BinaryOperator.Equal => cmp == 0,
            BinaryOperator.NotEqual => cmp != 0,
            BinaryOperator.Less => cmp < 0,
            BinaryOperator.LessOrEqual => cmp <= 0,
            BinaryOperator.Greater => cmp > 0,
            BinaryOperator.GreaterOrEqual => cmp >= 0,
            _ => throw new ExecutionException($"Unsupported comparison operator: {op}.")
        };

        return DataValue.FromBoolean(result);
    }

    private static DataValue EvaluateArithmetic(DataValue left, BinaryOperator op, DataValue right)
    {
        if (!IsNumeric(left.Type) || !IsNumeric(right.Type))
        {
            throw new ExecutionException($"Arithmetic operator '{op}' is not supported for types {left.Type} and {right.Type}.");
        }

        if (left.Type == DataType.Int32 && right.Type == DataType.Int32)
        {
            int a = left.AsInt32;
            int b = right.AsInt32;

            if (op == BinaryOperator.Divide && b == 0)
            {
                throw new ExecutionException("Division by zero.");
            }

            try
            {
                int res = op switch
                {
                    BinaryOperator.Add => checked(a + b),
                    BinaryOperator.Subtract => checked(a - b),
                    BinaryOperator.Multiply => checked(a * b),
                    BinaryOperator.Divide => checked(a / b),
                    _ => throw new ExecutionException($"Unsupported arithmetic operator: {op}.")
                };

                return DataValue.FromInt32(res);
            }
            catch (OverflowException)
            {
                throw new ExecutionException($"Integer overflow while evaluating {a} {op} {b}.");
            }
        }

        double x = ToDouble(left);
        double y = ToDouble(right);

        if (op == BinaryOperator.Divide && y == 0.0)
        {
            throw new ExecutionException("Division by zero.");
        }

        double doubleRes = op switch
        {
            BinaryOperator.Add => x + y,
            BinaryOperator.Subtract => x - y,
            BinaryOperator.Multiply => x * y,
            BinaryOperator.Divide => x / y,
            _ => throw new ExecutionException($"Unsupported arithmetic operator: {op}.")
        };

        if (double.IsNaN(doubleRes) || double.IsInfinity(doubleRes))
        {
            throw new ExecutionException($"Floating-point overflow while evaluating {x} {op} {y}.");
        }

        return DataValue.FromDouble(doubleRes);
    }

    private static DataValue EvaluateCast(BoundCastExpression cast, IReadOnlyList<DataValue> row)
    {
        var value = Evaluate(cast.Operand, row);
        if (value.IsNull)
        {
            return DataValue.Null;
        }

        if (value.Type == cast.TargetType)
        {
            return value;
        }

        return (value.Type, cast.TargetType) switch
        {
            (DataType.Int32, DataType.Double) => DataValue.FromDouble(value.AsInt32),
            _ => throw new ExecutionException($"Cannot cast value of type {value.Type} to {cast.TargetType}.")
        };
    }

    private static bool IsNumeric(DataType? type) => type is DataType.Int32 or DataType.Double;

    private static double ToDouble(DataValue value) => value.Type switch
    {
        DataType.Int32 => value.AsInt32,
        DataType.Double => value.AsDouble,
        _ => throw new ExecutionException($"Expected numeric value, but got {value.Type?.ToString() ?? "NULL"}.")
    };
}
