using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Tests.Execution;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public class OperatorAndValueMutationTests
{
    private static Tuple T(params DataValue[] values) => new(values);

    private static ListOperator Rows(params Tuple[] rows) => new(rows);

    // ---------- Оператори ----------

    [Fact]
    public void Join_ShouldCloseBothChildren_AndResetBothChildrenOnReset()
    {
        var outer = Rows(T(1));
        var inner = Rows(T(2));
        new NestedLoopJoinOperator(outer, inner, null).ReadAll();

        outer.CloseCount.Should().Be(1);
        inner.CloseCount.Should().Be(1);

        var freshOuter = Rows(T(1));
        var freshInner = Rows(T(2));
        new NestedLoopJoinOperator(freshOuter, freshInner, null).Reset();

        freshOuter.ResetCount.Should().Be(1);
        freshInner.ResetCount.Should().Be(1);
    }

    [Fact]
    public void Join_ConditionMayReferenceFirstAndLastColumnOfInnerSide()
    {
        // Об'єднаний рядок: [outer.0, outer.1, inner.0, inner.1]; перша колонка правої частини має індекс 2
        var firstInnerColumn = new BoundBinaryExpression(
            new BoundColumnExpression(0, "o", DataType.Int32),
            BinaryOperator.Equal,
            new BoundColumnExpression(2, "i", DataType.Int32),
            DataType.Boolean);

        var lastInnerColumn = new BoundBinaryExpression(
            new BoundColumnExpression(3, "w", DataType.Int32),
            BinaryOperator.Equal,
            new BoundLiteralExpression(20),
            DataType.Boolean);

        var byFirst = new NestedLoopJoinOperator(
            Rows(T(1, "x"), T(2, "y")), Rows(T(2, 20), T(1, 10)), firstInnerColumn).ReadAll();
        var byLast = new NestedLoopJoinOperator(
            Rows(T(1, "x"), T(2, "y")), Rows(T(2, 20), T(1, 10)), lastInnerColumn).ReadAll();

        byFirst.Should().Equal(T(1, "x", 1, 10), T(2, "y", 2, 20));
        byLast.Should().Equal(T(1, "x", 2, 20), T(2, "y", 2, 20));
    }

    [Fact]
    public void Sort_ShouldCloseItsChild()
    {
        var child = Rows(T(2), T(1));

        new SortOperator(child, [new BoundOrderByItem(new BoundColumnExpression(0, "c", DataType.Int32), false)])
            .ReadAll();

        child.CloseCount.Should().Be(1);
    }

    [Fact]
    public void Limit_WhenOffsetExceedsData_ShouldStopAtFirstExhaustionOfChild()
    {
        var child = Rows(T(1), T(2), T(3), T(4), T(5));

        new LimitOperator(child, limit: null, offset: 10).ReadAll().Should().BeEmpty();

        child.NextCalls.Should().Be(6); // 5 рядків і перший null
    }

    [Fact]
    public void Limit_AfterChildIsExhausted_ShouldKeepAskingChildUntilLimitIsReached()
    {
        var child = Rows(T(1));
        var limit = new LimitOperator(child, limit: 2, offset: null);
        limit.Open();

        limit.Next().Should().NotBeNull();
        limit.Next().Should().BeNull();
        limit.Next().Should().BeNull();

        child.NextCalls.Should().Be(3);
    }

    // ---------- Значення ----------

    [Fact]
    public void Schema_HashCode_ShouldDependOnNameTypeAndNullability()
    {
        var baseline = new Schema([new ColumnDef("a", DataType.Int32, true)]);

        baseline.GetHashCode().Should().NotBe(new Schema([new ColumnDef("b", DataType.Int32, true)]).GetHashCode());
        baseline.GetHashCode().Should().NotBe(new Schema([new ColumnDef("a", DataType.Double, true)]).GetHashCode());
        baseline.GetHashCode().Should().NotBe(new Schema([new ColumnDef("a", DataType.Int32, false)]).GetHashCode());
    }

    [Fact]
    public void Tuple_HashCode_ShouldDependOnValues()
    {
        T(1, "a").GetHashCode().Should().NotBe(T(2, "a").GetHashCode());
        T(1, "a").GetHashCode().Should().NotBe(T(1, "b").GetHashCode());
    }

    [Fact]
    public void DataValue_AccessorErrors_ShouldNameTheActualType()
    {
        Action intAsBool = () => _ = DataValue.FromInt32(1).AsBoolean;
        Action doubleAsInt = () => _ = DataValue.FromDouble(1).AsInt32;
        Action boolAsString = () => _ = DataValue.FromBoolean(true).AsString;
        Action stringAsDouble = () => _ = DataValue.FromString("x").AsDouble;
        Action nullAsInt = () => _ = DataValue.Null.AsInt32;

        intAsBool.Should().Throw<ExecutionException>().WithMessage("*but got Int32*");
        doubleAsInt.Should().Throw<ExecutionException>().WithMessage("*but got Double*");
        boolAsString.Should().Throw<ExecutionException>().WithMessage("*but got Boolean*");
        stringAsDouble.Should().Throw<ExecutionException>().WithMessage("*but got String*");
        nullAsInt.Should().Throw<ExecutionException>().WithMessage("*but got NULL*");
    }

    // ---------- ExpressionEvaluator: залишки ----------

    [Fact]
    public void Evaluate_ColumnIndexEqualToRowWidth_ShouldThrowOutOfRange()
    {
        var column = new BoundColumnExpression(2, "c", DataType.Int32);

        Action act = () => ExpressionEvaluator.Evaluate(column, new DataValue[] { 1, 2 });

        act.Should().Throw<ExecutionException>().WithMessage("*out of range*");
    }

    [Fact]
    public void Evaluate_DoubleAdditionOfZero_ShouldNotBeTreatedAsDivisionByZero()
    {
        var sum = new BoundBinaryExpression(
            new BoundLiteralExpression(1.5), BinaryOperator.Add, new BoundLiteralExpression(0.0), DataType.Double);

        ExpressionEvaluator.Evaluate(sum).Should().Be(DataValue.FromDouble(1.5));
    }

    [Fact]
    public void Sort_WhenKeysAreIncomparable_ShouldThrowExecutionExceptionNotInvalidOperation()
    {
        var sort = new SortOperator(
            Rows(T(1), T("a")),
            [new BoundOrderByItem(new BoundColumnExpression(0, "c", DataType.Int32), false)]);

        Action act = () => sort.ReadAll();

        act.Should().Throw<ExecutionException>().WithMessage("*Cannot compare*");
    }
}
