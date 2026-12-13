using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public class TupleSerializerTests
{
    private static Schema CreateSampleSchema() => new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("name", DataType.String, IsNullable: true),
        new ColumnDef("age", DataType.Int32, IsNullable: true),
        new ColumnDef("bio", DataType.String, IsNullable: true)
    ]);

    [Fact]
    public void SerializeAndDeserialize_ShouldRoundTripInt32Utf8StringsAndNulls()
    {
        var schema = CreateSampleSchema();
        var original = new Tuple([42, "Олена 🚀", DataValue.Null, ""]);

        int size = TupleSerializer.CalculateSerializedSize(original, schema);
        byte[] buffer = new byte[size];

        int written = TupleSerializer.Serialize(original, schema, buffer);
        written.Should().Be(size);

        var restored = TupleSerializer.Deserialize(buffer, schema);
        restored.Should().Be(original);
        restored[1].AsString.Should().Be("Олена 🚀");
        restored[2].IsNull.Should().BeTrue();
        restored[3].AsString.Should().BeEmpty();
    }

    [Fact]
    public void Serialize_ShouldThrowExecutionException_WhenNullGivenForNotNullColumn()
    {
        var schema = CreateSampleSchema();
        var invalidTuple = new Tuple([DataValue.Null, "Alice", 25, "Dev"]);

        Action act = () => TupleSerializer.Serialize(invalidTuple, schema, new byte[64]);
        act.Should().Throw<ExecutionException>().WithMessage("*cannot be NULL*");
    }

    [Fact]
    public void Serialize_ShouldThrowExecutionException_WhenColumnTypeMismatches()
    {
        var schema = CreateSampleSchema();
        var invalidTuple = new Tuple(["not_an_int", "Alice", 25, "Dev"]);

        Action act = () => TupleSerializer.Serialize(invalidTuple, schema, new byte[64]);
        act.Should().Throw<ExecutionException>().WithMessage("*Type mismatch*");
    }

    [Fact]
    public void Deserialize_ShouldThrowCorruptedPageException_OnTruncatedOrMalformedPayload()
    {
        var schema = CreateSampleSchema();
        var original = new Tuple([1, "Hello", 30, "World"]);
        byte[] validBytes = new byte[TupleSerializer.CalculateSerializedSize(original, schema)];
        TupleSerializer.Serialize(original, schema, validBytes);

        // Обрізаний буфер
        Action truncated = () => TupleSerializer.Deserialize(validBytes[..^2], schema);
        truncated.Should().Throw<CorruptedPageException>().WithMessage("*exceeds remaining tuple payload*");

        // Зайві байти в кінці
        byte[] withTrailing = [.. validBytes, 0x00];
        Action trailing = () => TupleSerializer.Deserialize(withTrailing, schema);
        trailing.Should().Throw<CorruptedPageException>().WithMessage("*unexpected trailing bytes*");

        // Невалідна UTF-8 послідовність у колонці "name"
        byte[] badUtf8 = (byte[])validBytes.Clone();
        // Bitmap (1) + Int32 (4) + ushort length (2) = зміщення 7 — початок байтів "Hello"
        badUtf8[7] = 0xFF;
        badUtf8[8] = 0xFE;
        Action invalidUtf8 = () => TupleSerializer.Deserialize(badUtf8, schema);
        invalidUtf8.Should().Throw<CorruptedPageException>().WithMessage("*UTF-8*");
    }

    [Fact]
    public void SerializeDeserialize_AllSupportedTypes_RoundTripsCorrectly()
    {
        var schema = new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("price", DataType.Double, IsNullable: false),
            new ColumnDef("is_active", DataType.Boolean, IsNullable: false),
            new ColumnDef("is_archived", DataType.Boolean, IsNullable: false),
            new ColumnDef("title", DataType.String, IsNullable: true)
        ]);

        var tuple = new Tuple(
        [
            DataValue.FromInt32(42),
            DataValue.FromDouble(-12345.6789),
            DataValue.FromBoolean(true),
            DataValue.FromBoolean(false),
            DataValue.FromString("MiniSQL")
        ]);

        int size = TupleSerializer.CalculateSerializedSize(tuple, schema);
        // 1 byte NullBitmap + 4 (Int32) + 8 (Double) + 1 (Bool) + 1 (Bool) + 2 + 7 (String) = 24 bytes
        Assert.Equal(24, size);

        byte[] buffer = new byte[size];
        int written = TupleSerializer.Serialize(tuple, schema, buffer);
        Assert.Equal(size, written);

        var restored = TupleSerializer.Deserialize(buffer, schema);

        Assert.Equal(42, restored[0].AsInt32);
        Assert.Equal(-12345.6789, restored[1].AsDouble);
        Assert.True(restored[2].AsBoolean);
        Assert.False(restored[3].AsBoolean);
        Assert.Equal("MiniSQL", restored[4].AsString);
    }

    [Fact]
    public void SerializeDeserialize_NullableDoubleAndBoolean_PreservesNulls()
    {
        var schema = new Schema(
        [
            new ColumnDef("score", DataType.Double, IsNullable: true),
            new ColumnDef("flag", DataType.Boolean, IsNullable: true)
        ]);

        var tuple = new Tuple([DataValue.Null, DataValue.Null]);

        int size = TupleSerializer.CalculateSerializedSize(tuple, schema);
        Assert.Equal(1, size); // лише NullBitmap

        byte[] buffer = new byte[size];
        TupleSerializer.Serialize(tuple, schema, buffer);

        var restored = TupleSerializer.Deserialize(buffer, schema);

        Assert.True(restored[0].IsNull);
        Assert.True(restored[1].IsNull);
    }

    [Fact]
    public void Deserialize_TruncatedInput_ShouldNameWhatWasBeingRead()
    {
        var intSchema = new Schema([new ColumnDef("i", DataType.Int32, IsNullable: false)]);
        var stringSchema = new Schema([new ColumnDef("s", DataType.String, IsNullable: false)]);

        Action noBitmap = () => TupleSerializer.Deserialize(Array.Empty<byte>(), intSchema);
        Action shortInt = () => TupleSerializer.Deserialize(new byte[] { 0, 1, 2 }, intSchema);
        Action shortLength = () => TupleSerializer.Deserialize(new byte[] { 0, 1 }, stringSchema);

        noBitmap.Should().Throw<CorruptedPageException>()
            .WithMessage("*expected at least 1 bytes for NullBitmap, got 0*");
        shortInt.Should().Throw<CorruptedPageException>()
            .WithMessage("*while reading Int32 column 'i'*");
        shortLength.Should().Throw<CorruptedPageException>()
            .WithMessage("*while reading String length for column 's'*");
    }

    [Fact]
    public void Deserialize_WithBitsSetBeyondTheLastColumn_ThrowsCorruptedPageException()
    {
        var one = new Schema([new ColumnDef("a", DataType.Int32, IsNullable: false)]);
        var eight = new Schema(Enumerable.Range(0, 8).Select(i => new ColumnDef($"c{i}", DataType.Int32)));

        Action padding = () => TupleSerializer.Deserialize(new byte[] { 0x02, 1, 0, 0, 0 }, one);

        padding.Should().Throw<CorruptedPageException>().WithMessage("*beyond the last column*");
        // Рівно 8 колонок: усі біти значущі, ушкодженням це не є
        TupleSerializer.Deserialize(new byte[] { 0xFF }, eight).Length.Should().Be(8);
    }

    [Fact]
    public void Deserialize_WithUnknownColumnTypeInSchema_ShouldThrowCorruptedPage()
    {
        var schema = new Schema([new ColumnDef("a", (DataType)99, IsNullable: false)]);

        Action act = () => TupleSerializer.Deserialize(new byte[] { 0 }, schema);

        act.Should().Throw<CorruptedPageException>().WithMessage("*Unsupported column type 99 in schema*");
    }

    [Fact]
    public void Deserialize_CorruptedBooleanByte_ThrowsCorruptedPageException()
    {
        var schema = new Schema([new ColumnDef("flag", DataType.Boolean, IsNullable: false)]);
        byte[] corrupted = [0x00, 0x02]; // NullBitmap = 0, Boolean byte = 2 (невалідне значення)

        var ex = Assert.Throws<CorruptedPageException>(() => TupleSerializer.Deserialize(corrupted, schema));
        Assert.Contains("invalid Boolean byte", ex.Message);
    }

    [Fact]
    public void Deserialize_TruncatedDouble_ThrowsCorruptedPageException()
    {
        var schema = new Schema([new ColumnDef("value", DataType.Double, IsNullable: false)]);
        byte[] truncated = [0x00, 0x01, 0x02, 0x03, 0x04]; // лише 4 байти замість 8

        var ex = Assert.Throws<CorruptedPageException>(() => TupleSerializer.Deserialize(truncated, schema));
        Assert.Contains("reading Double column", ex.Message);
    }

    [Fact]
    public void Deserialize_TruncatedBoolean_ThrowsCorruptedPageException()
    {
        var schema = new Schema([new ColumnDef("flag", DataType.Boolean, IsNullable: false)]);
        byte[] truncated = [0x00]; // є NullBitmap, але немає байта значення

        var ex = Assert.Throws<CorruptedPageException>(() => TupleSerializer.Deserialize(truncated, schema));
        Assert.Contains("reading Boolean column", ex.Message);
    }

    [Fact]
    public void CalculateSerializedSize_WithUnpairedSurrogate_ShouldThrowExecutionException()
    {
        var schema = new Schema([new ColumnDef("s", DataType.String, IsNullable: false)]);
        var tuple = new Tuple(new DataValue[] { "\uD800" });

        Action act = () => TupleSerializer.CalculateSerializedSize(tuple, schema);

        act.Should().Throw<ExecutionException>().WithMessage("*unpaired surrogate*");
    }

    [Fact]
    public void Serialize_Int32_ShouldWriteLittleEndianBytes()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32, IsNullable: false)]);
        byte[] buffer = new byte[5];

        TupleSerializer.Serialize(new Tuple([1]), schema, buffer);

        buffer.Should().Equal(new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00 });
    }
}
