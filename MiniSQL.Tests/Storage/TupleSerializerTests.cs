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
        truncated.Should().Throw<CorruptedPageException>();

        // Зайві байти в кінці
        byte[] withTrailing = [.. validBytes, 0x00];
        Action trailing = () => TupleSerializer.Deserialize(withTrailing, schema);
        trailing.Should().Throw<CorruptedPageException>();

        // Невалідна UTF-8 послідовність у колонці "name"
        byte[] badUtf8 = (byte[])validBytes.Clone();
        // Bitmap (1) + Int32 (4) + ushort length (2) = зміщення 7 — початок байтів "Hello"
        badUtf8[7] = 0xFF;
        badUtf8[8] = 0xFE;
        Action invalidUtf8 = () => TupleSerializer.Deserialize(badUtf8, schema);
        invalidUtf8.Should().Throw<CorruptedPageException>().WithMessage("*UTF-8*");
    }
}
