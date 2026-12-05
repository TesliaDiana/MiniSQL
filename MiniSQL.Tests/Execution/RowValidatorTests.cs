using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Execution;

public class RowValidatorTests
{
    private static readonly Schema TwoColumns = new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("s", DataType.String, IsNullable: true)
    ]);

    [Fact]
    public void Build_WithValidValues_ShouldReturnEqualTuple()
    {
        var tuple = RowValidator.Build(new DataValue[] { 1, "x" }, TwoColumns);

        tuple.Should().Be(new Tuple(new DataValue[] { 1, "x" }));
    }

    [Fact]
    public void Build_ShouldRejectNullInNotNullColumnAndTypeMismatch()
    {
        Action nullValue = () => RowValidator.Build(new DataValue[] { DataValue.Null, "x" }, TwoColumns);
        Action mismatch = () => RowValidator.Build(new DataValue[] { "text", "x" }, TwoColumns);

        nullValue.Should().Throw<ExecutionException>().WithMessage("*cannot be NULL*");
        mismatch.Should().Throw<ExecutionException>().WithMessage("*Type mismatch*");
    }

    [Fact]
    public void Build_ShouldAcceptRowOfExactlyMaxSizeAndRejectOneByteMore()
    {
        // Запис: 1 байт bitmap + 4 байти Int32 + 2 байти довжини + текст
        int maxText = SlottedPage.MaxTupleSize - 7;

        Action maximum = () => RowValidator.Build(new DataValue[] { 1, new string('x', maxText) }, TwoColumns);
        Action tooLarge = () => RowValidator.Build(new DataValue[] { 1, new string('x', maxText + 1) }, TwoColumns);

        maximum.Should().NotThrow();
        tooLarge.Should().Throw<ExecutionException>().WithMessage("*too large*");
    }

    [Fact]
    public void Build_WithStringBeyondTwoByteLengthLimit_ShouldThrowExecutionExceptionNotStorageException()
    {
        Action act = () => RowValidator.Build(
            new DataValue[] { 1, new string('x', ushort.MaxValue + 1) }, TwoColumns);

        act.Should().ThrowExactly<ExecutionException>().WithMessage("*too large*");
    }
}
