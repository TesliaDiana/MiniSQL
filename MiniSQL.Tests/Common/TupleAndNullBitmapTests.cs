using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using Xunit;

namespace MiniSQL.Tests.Common;

public class TupleAndNullBitmapTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(8, 1)]
    [InlineData(9, 2)]
    [InlineData(16, 2)]
    [InlineData(17, 3)]
    public void NullBitmap_GetByteLength_ShouldPack8ColumnsPerByte(int columns, int expectedBytes)
    {
        NullBitmap.GetByteLength(columns).Should().Be(expectedBytes);
    }

    [Fact]
    public void NullBitmap_ShouldSetReadAndClearBitsAccurately()
    {
        Span<byte> bitmap = stackalloc byte[2]; // 16 колонок

        NullBitmap.SetNull(bitmap, 0, true);
        NullBitmap.SetNull(bitmap, 7, true);
        NullBitmap.SetNull(bitmap, 10, true);

        NullBitmap.IsNull(bitmap, 0).Should().BeTrue();
        NullBitmap.IsNull(bitmap, 1).Should().BeFalse();
        NullBitmap.IsNull(bitmap, 7).Should().BeTrue();
        NullBitmap.IsNull(bitmap, 10).Should().BeTrue();

        NullBitmap.SetNull(bitmap, 7, false);
        NullBitmap.IsNull(bitmap, 7).Should().BeFalse();
    }

    [Fact]
    public void NullBitmap_ShouldThrowCorruptedPageException_WhenBufferTooSmall()
    {
        Action act = () =>
        {
            ReadOnlySpan<byte> tinyBuffer = [0x00];
            NullBitmap.IsNull(tinyBuffer, 8);
        };

        act.Should().Throw<CorruptedPageException>().WithMessage("*Column index 8 is out of range*");
    }

    [Fact]
    public void Tuple_ShouldBuildNullBitmapAndSupportProjectAndConcat()
    {
        var t1 = new Tuple([1, DataValue.Null, "Alice"]);
        var t2 = new Tuple([100, "Order #1"]);

        t1.NullBitmap.Should().HaveCount(1);
        t1.NullBitmap[0].Should().Be(0b0000_0010); // 2-га колонка (індекс 1) є NULL
        t1.IsNull(1).Should().BeTrue();

        var projected = t1.Project([2, 0]);
        projected.Should().Be(new Tuple(["Alice", 1]));

        var joined = Tuple.Concat(t1, t2);
        joined.Length.Should().Be(5);
        joined[3].AsInt32.Should().Be(100);
        joined[4].AsString.Should().Be("Order #1");
    }
}
