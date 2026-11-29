using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing.Ast;
using Xunit;

namespace MiniSQL.Tests.Execution;

public class ExpressionEvaluatorEdgeTests
{
    private sealed record UnknownExpression() : BoundExpression((DataType?)null);

    private static BoundLiteralExpression Lit(DataValue value) => new(value);

    private static BoundBinaryExpression Bin(DataValue left, BinaryOperator op, DataValue right, DataType? type) =>
        new(Lit(left), op, Lit(right), type);

    private static DataValue Eval(BoundExpression expression) => ExpressionEvaluator.Evaluate(expression);

    // ---------- Аргументи та невідомі вузли ----------

    [Fact]
    public void Evaluate_NullArguments_ShouldThrowArgumentNullException()
    {
        Action nullExpression = () => ExpressionEvaluator.Evaluate(null!);
        Action nullRow = () => ExpressionEvaluator.Evaluate(Lit(1), null!);

        nullExpression.Should().Throw<ArgumentNullException>();
        nullRow.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Evaluate_UnknownNodeOrOperator_ShouldThrowExecutionException()
    {
        Action node = () => Eval(new UnknownExpression());
        Action unary = () => Eval(new BoundUnaryExpression((UnaryOperator)99, Lit(1), DataType.Int32));
        Action binary = () => Eval(Bin(1, (BinaryOperator)99, 2, DataType.Int32));

        node.Should().Throw<ExecutionException>().WithMessage("*Unsupported bound expression*UnknownExpression*");
        unary.Should().Throw<ExecutionException>().WithMessage("*Unsupported unary operator*");
        binary.Should().Throw<ExecutionException>().WithMessage("*Unsupported binary operator*");
    }

    [Fact]
    public void Evaluate_ColumnWithNegativeIndex_ShouldThrowOutOfRange()
    {
        var column = new BoundColumnExpression(-1, "x", DataType.Int32);

        Action act = () => ExpressionEvaluator.Evaluate(column, new DataValue[] { 1 });

        act.Should().Throw<ExecutionException>().WithMessage("*out of range*");
    }

    // ---------- Унарні оператори ----------

    [Fact]
    public void Evaluate_UnaryPlusAndNegate_ShouldHandleIntAndDouble()
    {
        Eval(new BoundUnaryExpression(UnaryOperator.Plus, Lit(5), DataType.Int32)).Should().Be(DataValue.FromInt32(5));
        Eval(new BoundUnaryExpression(UnaryOperator.Plus, Lit(2.5), DataType.Double)).Should().Be(DataValue.FromDouble(2.5));
        Eval(new BoundUnaryExpression(UnaryOperator.Negate, Lit(7), DataType.Int32)).Should().Be(DataValue.FromInt32(-7));
        Eval(new BoundUnaryExpression(UnaryOperator.Negate, Lit(2.5), DataType.Double)).Should().Be(DataValue.FromDouble(-2.5));
    }

    [Fact]
    public void Evaluate_UnaryOperatorsOnWrongTypes_ShouldThrowExecutionException()
    {
        Action plusString = () => Eval(new BoundUnaryExpression(UnaryOperator.Plus, Lit("a"), DataType.String));
        Action negateBool = () => Eval(new BoundUnaryExpression(UnaryOperator.Negate, Lit(true), DataType.Boolean));
        Action notInt = () => Eval(new BoundUnaryExpression(UnaryOperator.Not, Lit(1), DataType.Boolean));

        plusString.Should().Throw<ExecutionException>().WithMessage("*Unary '+' is not supported for type String*");
        negateBool.Should().Throw<ExecutionException>().WithMessage("*Unary '-' is not supported for type Boolean*");
        notInt.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*");
    }

    // ---------- Логічні оператори ----------

    [Fact]
    public void Evaluate_AndOr_ShouldShortCircuitWithoutTouchingTheOtherOperand()
    {
        // Правий операнд не булів: якщо він обчислюється, буде виняток
        Eval(Bin(false, BinaryOperator.And, "x", DataType.Boolean)).Should().Be(DataValue.FromBoolean(false));
        Eval(Bin(true, BinaryOperator.Or, "x", DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
    }

    [Fact]
    public void Evaluate_AndOrWithNonBooleanOperands_ShouldThrowExecutionException()
    {
        Action andLeft = () => Eval(Bin(1, BinaryOperator.And, true, DataType.Boolean));
        Action andRight = () => Eval(Bin(true, BinaryOperator.And, 1, DataType.Boolean));
        Action orLeft = () => Eval(Bin(1, BinaryOperator.Or, true, DataType.Boolean));
        Action orRight = () => Eval(Bin(false, BinaryOperator.Or, 1, DataType.Boolean));

        andLeft.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*");
        andRight.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*");
        orLeft.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*");
        orRight.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*");
    }

    // ---------- Порівняння ----------

    [Theory]
    [InlineData(BinaryOperator.Equal, 2, 3, false)]
    [InlineData(BinaryOperator.NotEqual, 2, 3, true)]
    [InlineData(BinaryOperator.Less, 2, 3, true)]
    [InlineData(BinaryOperator.LessOrEqual, 2, 3, true)]
    [InlineData(BinaryOperator.Greater, 2, 3, false)]
    [InlineData(BinaryOperator.GreaterOrEqual, 2, 3, false)]
    [InlineData(BinaryOperator.Equal, 3, 3, true)]
    [InlineData(BinaryOperator.NotEqual, 3, 3, false)]
    [InlineData(BinaryOperator.Less, 3, 3, false)]
    [InlineData(BinaryOperator.LessOrEqual, 3, 3, true)]
    [InlineData(BinaryOperator.Greater, 3, 3, false)]
    [InlineData(BinaryOperator.GreaterOrEqual, 3, 3, true)]
    public void Evaluate_IntComparisons_ShouldMatchOperatorSemantics(BinaryOperator op, int left, int right, bool expected)
    {
        Eval(Bin(left, op, right, DataType.Boolean)).Should().Be(DataValue.FromBoolean(expected));
    }

    [Fact]
    public void Evaluate_ComparisonsOfOtherTypesAndMixedNumbers_ShouldWork()
    {
        Eval(Bin("a", BinaryOperator.Less, "b", DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
        Eval(Bin("b", BinaryOperator.Less, "a", DataType.Boolean)).Should().Be(DataValue.FromBoolean(false));
        Eval(Bin(false, BinaryOperator.Less, true, DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
        Eval(Bin(1.5, BinaryOperator.Less, 2.5, DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
        Eval(Bin(1, BinaryOperator.Less, 1.5, DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
        Eval(Bin(2, BinaryOperator.GreaterOrEqual, 1.5, DataType.Boolean)).Should().Be(DataValue.FromBoolean(true));
        Eval(Bin(1, BinaryOperator.NotEqual, 1.0, DataType.Boolean)).Should().Be(DataValue.FromBoolean(false));
    }

    [Fact]
    public void Evaluate_ComparisonOfIncompatibleTypes_ShouldThrowExecutionException()
    {
        Action act = () => Eval(Bin(1, BinaryOperator.Equal, "a", DataType.Boolean));

        act.Should().Throw<ExecutionException>().WithMessage("*Cannot compare values of types Int32 and String*");
    }

    // ---------- Арифметика ----------

    [Theory]
    [InlineData(BinaryOperator.Add, 7, 3, 10)]
    [InlineData(BinaryOperator.Subtract, 7, 3, 4)]
    [InlineData(BinaryOperator.Multiply, 7, 3, 21)]
    [InlineData(BinaryOperator.Divide, 7, 3, 2)]
    [InlineData(BinaryOperator.Divide, -7, 2, -3)]
    public void Evaluate_IntArithmetic_ShouldMatchOperatorSemantics(BinaryOperator op, int left, int right, int expected)
    {
        Eval(Bin(left, op, right, DataType.Int32)).Should().Be(DataValue.FromInt32(expected));
    }

    [Theory]
    [InlineData(BinaryOperator.Add, 1.5, 2.5, 4.0)]
    [InlineData(BinaryOperator.Subtract, 1.5, 2.5, -1.0)]
    [InlineData(BinaryOperator.Multiply, 1.5, 2.0, 3.0)]
    [InlineData(BinaryOperator.Divide, 7.5, 2.5, 3.0)]
    public void Evaluate_DoubleArithmetic_ShouldMatchOperatorSemantics(
        BinaryOperator op, double left, double right, double expected)
    {
        Eval(Bin(left, op, right, DataType.Double)).Should().Be(DataValue.FromDouble(expected));
    }

    [Fact]
    public void Evaluate_ArithmeticOfIntAndDouble_ShouldPromoteToDouble()
    {
        Eval(Bin(1, BinaryOperator.Add, 1.5, DataType.Double)).Should().Be(DataValue.FromDouble(2.5));
        Eval(Bin(1.5, BinaryOperator.Multiply, 2, DataType.Double)).Should().Be(DataValue.FromDouble(3.0));
    }

    [Theory]
    [InlineData(BinaryOperator.Add, int.MaxValue, 1)]
    [InlineData(BinaryOperator.Subtract, int.MinValue, 1)]
    [InlineData(BinaryOperator.Multiply, int.MaxValue, 2)]
    [InlineData(BinaryOperator.Divide, int.MinValue, -1)]
    public void Evaluate_IntOverflow_ShouldThrowExecutionException(BinaryOperator op, int left, int right)
    {
        Action act = () => Eval(Bin(left, op, right, DataType.Int32));

        act.Should().Throw<ExecutionException>().WithMessage("*overflow*");
    }

    [Fact]
    public void Evaluate_DoubleOverflowAndNonNumericArithmetic_ShouldThrowExecutionException()
    {
        Action overflow = () => Eval(Bin(double.MaxValue, BinaryOperator.Multiply, 2.0, DataType.Double));
        Action text = () => Eval(Bin("a", BinaryOperator.Add, "b", DataType.String));
        Action boolean = () => Eval(Bin(true, BinaryOperator.Multiply, 2, DataType.Int32));

        overflow.Should().Throw<ExecutionException>().WithMessage("*Floating-point overflow*");
        text.Should().Throw<ExecutionException>().WithMessage("*not supported for types String and String*");
        boolean.Should().Throw<ExecutionException>().WithMessage("*not supported for types Boolean and Int32*");
    }

    // ---------- Приведення типів ----------

    [Fact]
    public void Evaluate_Cast_ShouldWidenIntKeepSameTypeAndPropagateNull()
    {
        Eval(new BoundCastExpression(Lit(3), DataType.Double)).Should().Be(DataValue.FromDouble(3.0));
        Eval(new BoundCastExpression(Lit(2.5), DataType.Double)).Should().Be(DataValue.FromDouble(2.5));
        Eval(new BoundCastExpression(Lit(DataValue.Null), DataType.Double)).Should().Be(DataValue.Null);
    }

    [Fact]
    public void Evaluate_UnsupportedCast_ShouldThrowExecutionException()
    {
        Action act = () => Eval(new BoundCastExpression(Lit("x"), DataType.Int32));

        act.Should().Throw<ExecutionException>().WithMessage("*Cannot cast value of type String to Int32*");
    }
}
