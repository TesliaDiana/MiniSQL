using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Storage;

/// <summary>
/// Закріплює бінарний формат із design doc 5: усі числа little-endian, Boolean це 0/1, порядок полів заголовка.
/// Раундтрип сам цього не перевіряє: однакова помилка в записі й читанні лишилась би непоміченою.
/// </summary>
public class FormatLayoutTests
{
    [Fact]
    public void TupleSerializer_Double_ShouldBeWrittenLittleEndian()
    {
        var schema = new Schema([new ColumnDef("d", DataType.Double, IsNullable: false)]);
        byte[] buffer = new byte[9];

        TupleSerializer.Serialize(new Tuple(new DataValue[] { 1.0 }), schema, buffer);

        // bitmap, потім 1.0 = 0x3FF0000000000000 у порядку little-endian
        buffer.Should().Equal(new byte[] { 0x00, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F });
        TupleSerializer.Deserialize(buffer, schema)[0].AsDouble.Should().Be(1.0);
    }

    [Fact]
    public void TupleSerializer_Boolean_ShouldStoreTrueAsOneAndFalseAsZero()
    {
        var schema = new Schema([
            new ColumnDef("a", DataType.Boolean, IsNullable: false),
            new ColumnDef("b", DataType.Boolean, IsNullable: false)
        ]);
        byte[] buffer = new byte[3];

        TupleSerializer.Serialize(new Tuple(new DataValue[] { true, false }), schema, buffer);

        buffer.Should().Equal(new byte[] { 0x00, 0x01, 0x00 });
        var restored = TupleSerializer.Deserialize(new byte[] { 0x00, 0x01, 0x00 }, schema);
        restored[0].AsBoolean.Should().BeTrue();
        restored[1].AsBoolean.Should().BeFalse();
    }

    [Fact]
    public void TupleSerializer_String_ShouldHaveLittleEndianLengthPrefixCountedInUtf8Bytes()
    {
        var schema = new Schema([new ColumnDef("s", DataType.String, IsNullable: false)]);

        byte[] ascii = new byte[1 + 2 + 3];
        TupleSerializer.Serialize(new Tuple(new DataValue[] { "abc" }), schema, ascii);
        ascii.Should().Equal(new byte[] { 0x00, 0x03, 0x00, (byte)'a', (byte)'b', (byte)'c' });

        byte[] cyrillic = new byte[1 + 2 + 2]; // «Ж» це 1 символ, але 2 байти UTF-8
        TupleSerializer.Serialize(new Tuple(new DataValue[] { "Ж" }), schema, cyrillic);
        cyrillic.Should().Equal(new byte[] { 0x00, 0x02, 0x00, 0xD0, 0x96 });

        byte[] longer = new byte[1 + 2 + 300];
        TupleSerializer.Serialize(new Tuple(new DataValue[] { new string('x', 300) }), schema, longer);
        longer[1].Should().Be(0x2C); // 300 = 0x012C
        longer[2].Should().Be(0x01);
    }

    [Fact]
    public void SlottedPage_Header_ShouldFollowTheDocumentedLittleEndianLayout()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 0x01020304);
        page.NextPageId = 0x0A0B0C0D;
        page.TryInsertTuple(new byte[] { 9, 9, 9 }, out _).Should().BeTrue();

        BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0)).Should().Be(0x01020304u);   // PageId
        BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4)).Should().Be(0x0A0B0C0Du);   // NextPageId
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(8)).Should().Be(1);             // SlotCount
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(10)).Should().Be((ushort)(EngineConstants.PageSize - 3)); // FreeSpacePointer
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(12)).Should().Be(1);            // PageType
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(16)).Should().Be((ushort)(EngineConstants.PageSize - 3)); // слот 0: Offset
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(18)).Should().Be(3);            // слот 0: Length
    }

    [Fact]
    public void CatalogPage_LengthPrefixesAndColumnCount_ShouldBeLittleEndian()
    {
        var disk = new InMemoryDiskManager();
        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            var catalog = CatalogManager.CreateNew(pool);
            catalog.CreateTable("t", new Schema([new ColumnDef("c", DataType.Int32, IsNullable: false)]));
            pool.FlushAllPages();
        }

        byte[] page = disk.Snapshot(CatalogManager.CatalogPageId);

        page[16].Should().Be(1); page[17].Should().Be(0); // довжина назви таблиці "t"
        page[23].Should().Be(1); page[24].Should().Be(0); // кількість колонок
        page[25].Should().Be(1); page[26].Should().Be(0); // довжина назви колонки "c"
    }
}
