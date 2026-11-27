using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing.Ast;
using Xunit;

namespace MiniSQL.Tests.Execution;

public sealed class ExpressionEvaluatorTests
{
    private static BoundLiteralExpression Lit(DataValue value) => new(value);

    [Fact]
    public void DataValue_BooleanAndDouble_ShouldSupportEqualityComparisonAndInvariantToString()
    {
        DataValue t = true;
        DataValue f = false;
        DataValue pi = 3.14;

        t.Type.Should().Be(DataType.Boolean);
        t.AsBoolean.Should().BeTrue();
        t.ToString().Should().Be("TRUE");
        f.ToString().Should().Be("FALSE");
        f.CompareTo(t).Should().BeLessThan(0);

        pi.Type.Should().Be(DataType.Double);
        pi.AsDouble.Should().Be(3.14);
        pi.ToString().Should().Be("3.14");
        DataValue.FromDouble(2.5).CompareTo(pi).Should().BeLessThan(0);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, null, false)]
    [InlineData(null, false, false)]
    [InlineData(true, null, null)]
    [InlineData(null, true, null)]
    [InlineData(null, null, null)]
    public void Evaluate_And_ShouldFollowThreeValuedKleeneLogic(bool? left, bool? right, bool? expected)
    {
        var expr = new BoundBinaryExpression(
            Lit(left.HasValue ? DataValue.FromBoolean(left.Value) : DataValue.Null),
            BinaryOperator.And,
            Lit(right.HasValue ? DataValue.FromBoolean(right.Value) : DataValue.Null),
            DataType.Boolean);

        var expectedVal = expected.HasValue ? DataValue.FromBoolean(expected.Value) : DataValue.Null;
        ExpressionEvaluator.Evaluate(expr).Should().Be(expectedVal);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, null, true)]
    [InlineData(null, true, true)]
    [InlineData(false, null, null)]
    [InlineData(null, false, null)]
    [InlineData(null, null, null)]
    public void Evaluate_Or_ShouldFollowThreeValuedKleeneLogic(bool? left, bool? right, bool? expected)
    {
        var expr = new BoundBinaryExpression(
            Lit(left.HasValue ? DataValue.FromBoolean(left.Value) : DataValue.Null),
            BinaryOperator.Or,
            Lit(right.HasValue ? DataValue.FromBoolean(right.Value) : DataValue.Null),
            DataType.Boolean);

        var expectedVal = expected.HasValue ? DataValue.FromBoolean(expected.Value) : DataValue.Null;
        ExpressionEvaluator.Evaluate(expr).Should().Be(expectedVal);
    }

    [Fact]
    public void Evaluate_NotAndPredicate_ShouldHandleNullCorrectly()
    {
        var notNull = new BoundUnaryExpression(UnaryOperator.Not, Lit(DataValue.Null), DataType.Boolean);
        var notTrue = new BoundUnaryExpression(UnaryOperator.Not, Lit(true), DataType.Boolean);

        ExpressionEvaluator.Evaluate(notNull).Should().Be(DataValue.Null);
        ExpressionEvaluator.Evaluate(notTrue).Should().Be(DataValue.FromBoolean(false));

        ExpressionEvaluator.EvaluatePredicate(Lit(true), []).Should().BeTrue();
        ExpressionEvaluator.EvaluatePredicate(Lit(false), []).Should().BeFalse();
        ExpressionEvaluator.EvaluatePredicate(Lit(DataValue.Null), []).Should().BeFalse();
    }

    [Fact]
    public void Evaluate_IsNullAndComparisonsWithNull_ShouldFollowSqlSemantics()
    {
        var nullEqualsNull = new BoundBinaryExpression(
            Lit(DataValue.Null), BinaryOperator.Equal, Lit(DataValue.Null), DataType.Boolean);
        var intNotEqualsNull = new BoundBinaryExpression(
            Lit(5), BinaryOperator.NotEqual, Lit(DataValue.Null), DataType.Boolean);

        ExpressionEvaluator.Evaluate(nullEqualsNull).Should().Be(DataValue.Null);
        ExpressionEvaluator.Evaluate(intNotEqualsNull).Should().Be(DataValue.Null);

        var isNull = new BoundIsNullExpression(Lit(DataValue.Null), IsNegated: false);
        var isNotNull = new BoundIsNullExpression(Lit("text"), IsNegated: true);

        ExpressionEvaluator.Evaluate(isNull).Should().Be(DataValue.FromBoolean(true));
        ExpressionEvaluator.Evaluate(isNotNull).Should().Be(DataValue.FromBoolean(true));
    }

    [Fact]
    public void Evaluate_ArithmeticAndNumericPromotion_ShouldComputeExpectedResults()
    {
        // (age + 2) * 1.5 де age = 10 -> 18.0
        var row = new DataValue[] { 10, "Alice" };
        var ageCol = new BoundColumnExpression(0, "age", DataType.Int32);

        var expr = new BoundBinaryExpression(
            new BoundBinaryExpression(ageCol, BinaryOperator.Add, Lit(2), DataType.Int32),
            BinaryOperator.Multiply,
            Lit(1.5),
            DataType.Double);

        ExpressionEvaluator.Evaluate(expr, row).Should().Be(DataValue.FromDouble(18.0));

        // Змішане порівняння: 10 = 10.0 -> TRUE
        var mixedEq = new BoundBinaryExpression(ageCol, BinaryOperator.Equal, Lit(10.0), DataType.Boolean);
        ExpressionEvaluator.Evaluate(mixedEq, row).Should().Be(DataValue.FromBoolean(true));
    }

    [Fact]
    public void Evaluate_DivisionByZeroAndIntegerOverflow_ShouldThrowExecutionException()
    {
        var intDivZero = new BoundBinaryExpression(Lit(10), BinaryOperator.Divide, Lit(0), DataType.Int32);
        var doubleDivZero = new BoundBinaryExpression(Lit(10.0), BinaryOperator.Divide, Lit(0.0), DataType.Double);
        var intOverflow = new BoundBinaryExpression(Lit(int.MaxValue), BinaryOperator.Add, Lit(1), DataType.Int32);
        var minValueNegate = new BoundUnaryExpression(UnaryOperator.Negate, Lit(int.MinValue), DataType.Int32);

        Action a1 = () => ExpressionEvaluator.Evaluate(intDivZero);
        Action a2 = () => ExpressionEvaluator.Evaluate(doubleDivZero);
        Action a3 = () => ExpressionEvaluator.Evaluate(intOverflow);
        Action a4 = () => ExpressionEvaluator.Evaluate(minValueNegate);

        a1.Should().Throw<ExecutionException>().WithMessage("*Division by zero*");
        a2.Should().Throw<ExecutionException>().WithMessage("*Division by zero*");
        a3.Should().Throw<ExecutionException>().WithMessage("*overflow*");
        a4.Should().Throw<ExecutionException>().WithMessage("*overflow*");
    }

    [Fact]
    public void Evaluate_ColumnOutOfRange_ShouldThrowExecutionException()
    {
        var col = new BoundColumnExpression(3, "missing", DataType.Int32);
        Action act = () => ExpressionEvaluator.Evaluate(col, [1, 2]);

        act.Should().Throw<ExecutionException>().WithMessage("*out of range*");
    }
}
