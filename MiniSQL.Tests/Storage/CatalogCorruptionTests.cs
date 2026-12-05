using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Storage;

public class CatalogCorruptionTests
{
    // Розкладка Page 0 для таблиці "t" з однією колонкою "c" (формат див. у CatalogManager.cs):
    // [0..4) "MSQL" | [4..6) версія | [6..8) тип сторінки | [8..10) кількість таблиць | [10..12) довжина корисних даних
    // [16..18) довжина назви таблиці | [18] 't' | [19..23) FirstPageId | [23..25) кількість колонок
    // [25..27) довжина назви колонки | [27] 'c' | [28] тип | [29] прапорці
    private const int VersionOffset = 4;
    private const int PageTypeOffset = 6;
    private const int TableCountOffset = 8;
    private const int PayloadLengthOffset = 10;
    private const int TableNameLengthOffset = 16;
    private const int TableNameOffset = 18;
    private const int FirstPageIdOffset = 19;
    private const int ColumnCountOffset = 23;
    private const int ColumnNameOffset = 27;
    private const int ColumnTypeOffset = 28;
    private const int ColumnFlagsOffset = 29;

    // Для каталогу з двома однаковими за розміром блоками (друга таблиця або друга колонка) ім'я починається тут
    private const int SecondEntryNameOffset = 32;

    private static byte[] BuildPage(params (string Table, string[] Columns)[] tables)
    {
        var disk = new InMemoryDiskManager();
        using var pool = new BufferPoolManager(disk, poolSize: 8);
        var catalog = CatalogManager.CreateNew(pool);

        foreach (var (table, columns) in tables)
        {
            var schema = new Schema(columns.Select(c => new ColumnDef(c, DataType.Int32, IsNullable: false)));
            catalog.CreateTable(table, schema);
        }

        pool.FlushAllPages();
        return disk.Snapshot(CatalogManager.CatalogPageId);
    }

    private static byte[] SingleTablePage() => BuildPage(("t", new[] { "c" }));

    private static Action Load(byte[] page) => () =>
    {
        var disk = InMemoryDiskManager.FromPages(page);
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        CatalogManager.LoadExisting(pool);
    };

    [Fact]
    public void Layout_ShouldMatchDocumentedOffsets_AndValidPageShouldLoad()
    {
        byte[] page = SingleTablePage();

        System.Text.Encoding.ASCII.GetString(page, 0, 4).Should().Be(EngineConstants.MagicSignature);
        page[TableNameOffset].Should().Be((byte)'t');
        page[ColumnNameOffset].Should().Be((byte)'c');
        page[ColumnTypeOffset].Should().Be((byte)DataType.Int32);
        page[ColumnFlagsOffset].Should().Be(0);
        BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(TableCountOffset)).Should().Be(1);
        BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(PayloadLengthOffset)).Should().Be(14);
        BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(FirstPageIdOffset)).Should().Be(1);

        Load(page).Should().NotThrow();
    }

    [Theory]
    [InlineData(VersionOffset, 2, "*version*")]
    [InlineData(PageTypeOffset, 1, "*page type*")]
    [InlineData(PayloadLengthOffset, 5000, "*exceeds page boundary*")]
    [InlineData(TableNameLengthOffset, 0, "*empty table name*")]
    [InlineData(ColumnCountOffset, 0, "*zero columns*")]
    [InlineData(TableCountOffset, 0, "*trailing bytes*")]
    [InlineData(TableCountOffset, 2, "*unexpected end*")]
    public void LoadExisting_WithPatchedUInt16Field_ShouldThrowCorruptedPageException(
        int offset, int value, string expectedMessage)
    {
        byte[] page = SingleTablePage();
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(offset), (ushort)value);

        Load(page).Should().Throw<CorruptedPageException>().WithMessage(expectedMessage);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(uint.MaxValue)]
    public void LoadExisting_WithReservedFirstPageId_ShouldThrowCorruptedPageException(uint value)
    {
        byte[] page = SingleTablePage();
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(FirstPageIdOffset), value);

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*invalid FirstPageId*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(99)]
    public void LoadExisting_WithUnknownColumnType_ShouldThrowCorruptedPageException(int typeByte)
    {
        byte[] page = SingleTablePage();
        page[ColumnTypeOffset] = (byte)typeByte;

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*unknown DataType*");
    }

    [Fact]
    public void LoadExisting_WithUnknownFlagBits_ShouldThrowCorruptedPageException()
    {
        byte[] page = SingleTablePage();
        page[ColumnFlagsOffset] = 2;

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*invalid flags*");
    }

    [Fact]
    public void LoadExisting_WithNullableFlag_ShouldRestoreNullableColumn()
    {
        byte[] page = SingleTablePage();
        page[ColumnFlagsOffset] = 1;

        var disk = InMemoryDiskManager.FromPages(page);
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        var catalog = CatalogManager.LoadExisting(pool);

        catalog.GetTable("t").Schema[0].IsNullable.Should().BeTrue();
    }

    [Fact]
    public void LoadExisting_WithInvalidUtf8InTableName_ShouldThrowCorruptedPageException()
    {
        byte[] page = SingleTablePage();
        page[TableNameOffset] = 0xFF;

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*invalid UTF-8*");
    }

    [Fact]
    public void LoadExisting_WithBlankTableName_ShouldThrowCorruptedPageException()
    {
        byte[] page = SingleTablePage();
        page[TableNameOffset] = (byte)' ';

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*blank*");
    }

    [Fact]
    public void LoadExisting_WithBlankColumnName_ShouldThrowCorruptedPageException()
    {
        byte[] page = SingleTablePage();
        page[ColumnNameOffset] = (byte)' ';

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*invalid column definition*");
    }

    [Fact]
    public void LoadExisting_WithDuplicateColumnNames_ShouldThrowCorruptedPageException()
    {
        byte[] page = BuildPage(("t", new[] { "c", "d" }));
        page[SecondEntryNameOffset].Should().Be((byte)'d');
        page[SecondEntryNameOffset] = (byte)'c';

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*invalid schema definition*");
    }

    [Fact]
    public void LoadExisting_WithTwoTablesSharingFirstPageId_ShouldThrowCorruptedPageException()
    {
        byte[] page = BuildPage(("a", new[] { "c" }), ("b", new[] { "c" }));
        page.AsSpan(FirstPageIdOffset, 4).CopyTo(page.AsSpan(SecondEntryNameOffset + 1, 4));

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*duplicate FirstPageId*");
    }
    
    [Fact]
    public void LoadExisting_WithDuplicateTableEntries_ShouldThrowCorruptedPageException()
    {
        byte[] page = BuildPage(("a", new[] { "c" }), ("b", new[] { "c" }));
        page[SecondEntryNameOffset].Should().Be((byte)'b');
        page[SecondEntryNameOffset] = (byte)'a';

        Load(page).Should().Throw<CorruptedPageException>().WithMessage("*duplicate table entry*");
    }

    [Fact]
    public void CreateNew_OnNonEmptyDisk_ShouldRefuseToPlaceCatalogOutsidePageZero()
    {
        var disk = InMemoryDiskManager.FromPages(new byte[EngineConstants.PageSize]);
        using var pool = new BufferPoolManager(disk, poolSize: 2);

        Action act = () => CatalogManager.CreateNew(pool);

        act.Should().Throw<StorageException>().WithMessage("*page 0*");
    }

    [Fact]
    public void FactoryMethods_ShouldRejectNullBufferPool()
    {
        Action create = () => CatalogManager.CreateNew(null!);
        Action load = () => CatalogManager.LoadExisting(null!);

        create.Should().Throw<ArgumentNullException>();
        load.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateTable_WithBlankName_ShouldThrowExecutionException(string name)
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);
        var schema = new Schema([new ColumnDef("c", DataType.Int32)]);

        Action act = () => catalog.CreateTable(name, schema);

        act.Should().Throw<ExecutionException>().WithMessage("*cannot be empty*");
    }

    [Fact]
    public void CreateTable_WithNullOrEmptySchema_ShouldThrow()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);

        Action nullSchema = () => catalog.CreateTable("t", null!);
        Action emptySchema = () => catalog.CreateTable("t", new Schema(Array.Empty<ColumnDef>()));

        nullSchema.Should().Throw<ArgumentNullException>();
        emptySchema.Should().Throw<ExecutionException>().WithMessage("*at least one column*");
        catalog.TableExists("t").Should().BeFalse();
    }

    [Fact]
    public void LookupMethods_ShouldHandleBlankAndMissingNamesWithoutSideEffects()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);
        catalog.CreateTable("t", new Schema([new ColumnDef("c", DataType.Int32)]));

        catalog.TableExists("").Should().BeFalse();
        catalog.TableExists("   ").Should().BeFalse();
        catalog.TryGetTable("", out var blank).Should().BeFalse();
        blank.Should().BeNull();
        catalog.TryGetTable("missing", out var missing).Should().BeFalse();
        missing.Should().BeNull();
        catalog.TryGetTable("T", out var found).Should().BeTrue();
        found!.Name.Should().Be("t");

        Action getMissing = () => catalog.GetTable("missing");
        Action dropBlank = () => catalog.DropTable("  ");
        Action openMissing = () => catalog.OpenTableHeap("missing");

        getMissing.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
        dropBlank.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
        openMissing.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
        catalog.GetAllTables().Should().HaveCount(1);
    }
}
