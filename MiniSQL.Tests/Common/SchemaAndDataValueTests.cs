using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using Xunit;

namespace MiniSQL.Tests.Common;

public class SchemaAndDataValueTests
{
    [Fact]
    public void DataValue_ShouldHandleInt32StringAndNull()
    {
        DataValue intVal = 42;
        DataValue strVal = "MiniSQL";
        DataValue nullVal = DataValue.Null;

        intVal.IsNull.Should().BeFalse();
        intVal.Type.Should().Be(DataType.Int32);
        intVal.AsInt32.Should().Be(42);

        strVal.IsNull.Should().BeFalse();
        strVal.Type.Should().Be(DataType.String);
        strVal.AsString.Should().Be("MiniSQL");

        nullVal.IsNull.Should().BeTrue();
        nullVal.Type.Should().BeNull();
    }

    [Fact]
    public void DataValue_CompareTo_ShouldOrderNullsFirstAndCompareSameTypes()
    {
        DataValue.Null.CompareTo(DataValue.FromInt32(-100)).Should().BeLessThan(0);
        DataValue.Null.CompareTo(DataValue.Null).Should().Be(0);
        DataValue.FromInt32(10).CompareTo(DataValue.FromInt32(20)).Should().BeLessThan(0);
        DataValue.FromString("apple").CompareTo(DataValue.FromString("banana")).Should().BeLessThan(0);
    }

    [Fact]
    public void DataValue_CompareTo_ShouldThrowOnMismatchedTypes()
    {
        Action act = () => DataValue.FromInt32(1).CompareTo(DataValue.FromString("1"));
        act.Should().Throw<ExecutionException>().WithMessage("*Cannot compare values of types Int32 and String*");
    }

    [Fact]
    public void Schema_ShouldResolveColumnsCaseInsensitivelyAndAfterJoin()
    {
        var users = new Schema([
            new ColumnDef("id", DataType.Int32, false),
            new ColumnDef("name", DataType.String)
        ]);

        users.GetColumnIndex("ID").Should().Be(0);
        users.GetColumnIndex("Name").Should().Be(1);

        var orders = new Schema([
            new ColumnDef("id", DataType.Int32, false),
            new ColumnDef("user_id", DataType.Int32, false)
        ]);

        var joined = users.WithTablePrefix("users").Combine(orders.WithTablePrefix("orders"));

        joined.GetColumnIndex("users.id").Should().Be(0);
        joined.GetColumnIndex("orders.id").Should().Be(2);
        joined.GetColumnIndex("user_id").Should().Be(3);

        Action ambiguous = () => joined.GetColumnIndex("id");
        ambiguous.Should().Throw<ExecutionException>().WithMessage("*Ambiguous*");
    }

    [Fact]
    public void Schema_ShouldRejectDuplicateColumnNames()
    {
        Action act = () => _ = new Schema([
            new ColumnDef("id", DataType.Int32),
            new ColumnDef("ID", DataType.String)
        ]);

        act.Should().Throw<ExecutionException>().WithMessage("*Duplicate column name*");
    }

    [Fact]
    public void ColumnDef_WithExpression_ShouldValidateAndTrimTheName()
    {
        var column = new ColumnDef("a", DataType.Int32);

        Action blank = () => _ = column with { Name = "  " };

        blank.Should().Throw<ArgumentException>().WithMessage("*Column name cannot be empty*");
        (column with { Name = " b " }).Name.Should().Be("b");
    }

    [Fact]
    public void ColumnDef_Deconstruct_ShouldReturnNameTypeAndNullability()
    {
        var (name, type, isNullable) = new ColumnDef(" id ", DataType.Int32, IsNullable: false);

        name.Should().Be("id");
        type.Should().Be(DataType.Int32);
        isNullable.Should().BeFalse();
    }

    [Fact]
    public void Schema_NullColumns_ShouldBeRejectedByItsOwnGuard()
    {
        Action act = () => _ = new Schema(null!);

        act.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "columns");
    }
}
