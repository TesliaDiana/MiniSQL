using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public class StorageMutationTests
{
    private static readonly Schema OneColumn = new([new ColumnDef("c", DataType.Int32, IsNullable: false)]);
    private static readonly Schema StringSchema = new([new ColumnDef("s", DataType.String, IsNullable: false)]);

    private static Tuple Text(string value) => new(new DataValue[] { value });

    /// <summary>Сторінка в пулі має бути відпущена (PinCount рівно 1 після нашого FetchPage) і мати очікуваний прапорець.</summary>
    private static void AssertFrame(BufferPoolManager pool, uint pageId, bool expectDirty)
    {
        var frame = pool.FetchPage(pageId);
        try
        {
            frame.PinCount.Should().Be(1, $"page {pageId} must not stay pinned");
            frame.IsDirty.Should().Be(expectDirty, $"dirty flag of page {pageId}");
        }
        finally
        {
            pool.UnpinPage(pageId, isDirty: false);
        }
    }

    // ---------- BufferPoolManager / BufferFrame ----------

    [Fact]
    public void BufferPool_CacheHit_ShouldRemovePageFromEvictionCandidates()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 2);

        var first = pool.NewPage();
        first.Data[0] = 0x11;
        pool.UnpinPage(first.PageId, isDirty: true);

        var hit = pool.FetchPage(0);       // влучання: сторінка знову закріплена й не може бути жертвою
        var second = pool.NewPage();
        pool.UnpinPage(second.PageId, isDirty: true);

        var third = pool.NewPage();        // пул повний: має витіснитися сторінка 1, а не закріплена 0

        hit.PageId.Should().Be(0);
        hit.PinCount.Should().Be(1);
        hit.Data[0].Should().Be(0x11);
        third.PageId.Should().Be(2);

        pool.UnpinPage(0, isDirty: false);
        pool.UnpinPage(2, isDirty: false);
    }

    [Fact]
    public void BufferPool_NewPage_ShouldBeDirty_AndFlushAllPagesShouldCleanItAndFlushDisk()
    {
        var disk = new SpyDisk();
        using var pool = new BufferPoolManager(disk, poolSize: 3);

        var frame = pool.NewPage();
        frame.IsDirty.Should().BeTrue();
        pool.UnpinPage(frame.PageId, isDirty: true);

        int flushesBefore = disk.FlushCalls;
        pool.FlushAllPages();

        frame.IsDirty.Should().BeFalse();
        disk.FlushCalls.Should().BeGreaterThan(flushesBefore);

        int writesBefore = disk.WriteCalls;
        pool.FlushAllPages(); // нічого брудного: сторінки більше не пишуться
        disk.WriteCalls.Should().Be(writesBefore);
    }

    [Fact]
    public void BufferPool_NewPageReusingEvictedFrame_ShouldReturnZeroedPage()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 1);

        var first = pool.NewPage();
        first.Data[5] = 0x77;
        pool.UnpinPage(first.PageId, isDirty: true);

        var second = pool.NewPage(); // той самий BufferFrame, але вже для нової сторінки

        second.Data.Should().OnlyContain(b => b == 0);
    }

    // ---------- CatalogManager: прапорці, піни, відкат ----------

    [Fact]
    public void Catalog_CreateNew_ShouldWriteHeaderAndReleasePage()
    {
        var disk = new SpyDisk();

        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            CatalogManager.CreateNew(pool);
            AssertFrame(pool, CatalogManager.CatalogPageId, expectDirty: true);
        }

        using var reopened = new BufferPoolManager(disk, poolSize: 4);
        var loaded = CatalogManager.LoadExisting(reopened); // кидає CorruptedPageException, якщо заголовок не записано

        loaded.GetAllTables().Should().BeEmpty();
        AssertFrame(reopened, CatalogManager.CatalogPageId, expectDirty: false);
    }

    [Fact]
    public void Catalog_CreateAndDropTable_ShouldMarkPageZeroDirtySoChangesSurviveReopen()
    {
        var disk = new SpyDisk();

        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            var catalog = CatalogManager.CreateNew(pool);
            pool.FlushAllPages(); // Page 0 чиста: далі її збереже лише правильний isDirty

            catalog.CreateTable("kept", OneColumn);
            catalog.CreateTable("dropped", OneColumn);
            pool.FlushAllPages();

            catalog.DropTable("dropped");
            AssertFrame(pool, CatalogManager.CatalogPageId, expectDirty: true);
        }

        using var reopened = new BufferPoolManager(disk, poolSize: 4);
        CatalogManager.LoadExisting(reopened).GetAllTables().Select(t => t.Name).Should().Equal("kept");
    }

    [Fact]
    public void Catalog_WithSingleFramePool_ShouldNeverLeakPins()
    {
        var disk = new SpyDisk();

        using (var pool = new BufferPoolManager(disk, poolSize: 1))
        {
            var catalog = CatalogManager.CreateNew(pool);
            catalog.CreateTable("a", OneColumn);
            catalog.CreateTable("b", OneColumn);
            catalog.DropTable("a");
        }

        using var reopened = new BufferPoolManager(disk, poolSize: 1);
        var loaded = CatalogManager.LoadExisting(reopened);

        loaded.OpenTableHeap("b").Scan().Should().BeEmpty();
    }

    [Fact]
    public void Catalog_FailedCreateTable_ShouldNotAllocatePagesOrKeepTable()
    {
        var disk = new SpyDisk();
        using var pool = new BufferPoolManager(disk, poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);
        uint pagesBefore = disk.PageCount;
        string name = new('x', 4075);

        Action act = () => catalog.CreateTable(name, OneColumn);

        act.Should().Throw<StorageException>().WithMessage("*Page 0 capacity*");
        disk.PageCount.Should().Be(pagesBefore);
        catalog.TableExists(name).Should().BeFalse();
        catalog.GetAllTables().Should().BeEmpty();
    }

    [Fact]
    public void Catalog_WhenPersistingFails_ShouldRollBackTableAndRethrow()
    {
        var disk = new SpyDisk();
        using var pool = new BufferPoolManager(disk, poolSize: 1);
        var catalog = CatalogManager.CreateNew(pool);
        disk.FailReads = true;

        Action act = () => catalog.CreateTable("t", OneColumn);

        act.Should().Throw<StorageException>().WithMessage("*injected*");
        catalog.TableExists("t").Should().BeFalse();
    }

    private static Schema ColumnOfLength(int nameLength) =>
        new([new ColumnDef(new string('c', nameLength), DataType.Int32, IsNullable: false)]);

    [Fact]
    public void Catalog_ShouldReportCapacityErrorsInsteadOfIndexErrorsAtTheLastBytesOfPageZero()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);

        // Назва таблиці лишає 3 байти з потрібних 6 для FirstPageId та кількості колонок
        Action tableName = () => catalog.CreateTable(new string('x', 4075), OneColumn);
        // Назва колонки лишає 1 байт із потрібних 2 для типу й прапорців
        Action columnName = () => catalog.CreateTable("t", ColumnOfLength(4068));

        tableName.Should().Throw<StorageException>().WithMessage("*Page 0 capacity*");
        columnName.Should().Throw<StorageException>().WithMessage("*Page 0 capacity*");
    }

    [Fact]
    public void Catalog_ExactlyFullPageZero_ShouldBeAcceptedAndSurviveReopen()
    {
        var disk = new SpyDisk();

        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            var catalog = CatalogManager.CreateNew(pool);
            catalog.CreateTable("t", ColumnOfLength(4067)).Schema[0].Name.Length.Should().Be(4067); // рівно 4096 байт
        }

        using var reopened = new BufferPoolManager(disk, poolSize: 4);
        CatalogManager.LoadExisting(reopened).GetTable("t").Schema[0].Name.Length.Should().Be(4067);
    }

    [Theory]
    [InlineData(65535, "*Page 0 capacity*")]
    [InlineData(65536, "*Invalid catalog identifier length*")]
    public void Catalog_VeryLongIdentifiers_ShouldFailWithMatchingMessage(int length, string message)
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);

        Action act = () => catalog.CreateTable(new string('x', length), OneColumn);

        act.Should().Throw<StorageException>().WithMessage(message);
    }

    [Theory]
    [InlineData(65535, "*Page 0 capacity*")]
    [InlineData(65536, "*too many columns*")]
    public void Catalog_ColumnCountAtUInt16Limit_ShouldFailWithMatchingMessage(int columns, string message)
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);
        var schema = new Schema(Enumerable.Range(0, columns).Select(i => new ColumnDef($"c{i}", DataType.Int32)));

        Action act = () => catalog.CreateTable("t", schema);

        act.Should().Throw<StorageException>().WithMessage(message);
        catalog.TableExists("t").Should().BeFalse();
    }

    // ---------- TableHeap ----------

    [Fact]
    public void Heap_ReadOperations_ShouldNeitherDirtyNorPinPages()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        var rid = heap.InsertTuple(Text("x"));
        pool.FlushAllPages();

        heap.GetTuple(rid);
        heap.TryGetTuple(rid, out _);
        heap.Scan().ToList();

        AssertFrame(pool, rid.PageId, expectDirty: false);
    }

    [Fact]
    public void Heap_Delete_ShouldMarkPageDirtyWithoutLeakingPin()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        var rid = heap.InsertTuple(Text("x"));
        pool.FlushAllPages();

        heap.DeleteTuple(rid).Should().BeTrue();
        AssertFrame(pool, rid.PageId, expectDirty: true);

        pool.FlushAllPages();
        heap.DeleteTuple(rid).Should().BeFalse(); // вже видалено: сторінка лишається чистою
        AssertFrame(pool, rid.PageId, expectDirty: false);
    }

    [Fact]
    public void Heap_DeleteAndUpdateOnCorruptedPage_ShouldThrowWithoutMarkingPageDirty()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        var rid = heap.InsertTuple(Text("x"));
        pool.FlushAllPages();

        var frame = pool.FetchPage(rid.PageId);
        frame.Data[12] = 0; // PageType = 0 -> сторінка некоректна
        frame.Data[13] = 0;
        pool.UnpinPage(rid.PageId, isDirty: false);

        Action delete = () => heap.DeleteTuple(rid);
        Action update = () => heap.UpdateTuple(rid, Text("y"));

        delete.Should().Throw<CorruptedPageException>().WithMessage("*Invalid page type*");
        update.Should().Throw<CorruptedPageException>().WithMessage("*Invalid page type*");
        AssertFrame(pool, rid.PageId, expectDirty: false);
    }

    [Fact]
    public void Heap_Insert_OnCircularPageChain_ShouldThrowCorruptedPage()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);

        // По 1503 байти: два рядки на сторінку, тож чотири рядки заповнюють дві сторінки
        string big = new('x', 1500);
        var rids = Enumerable.Range(0, 4).Select(_ => heap.InsertTuple(Text(big))).ToList();
        uint second = rids[3].PageId;
        second.Should().NotBe(heap.FirstPageId);

        var frame = pool.FetchPage(second);
        var page = SlottedPage.Load(frame.Data);
        page.NextPageId = heap.FirstPageId; // замикаємо ланцюжок: друга сторінка веде на першу
        pool.UnpinPage(second, isDirty: true);

        // Новий екземпляр не знає про хвіст і починає з першої сторінки
        var fresh = new TableHeap(pool, heap.FirstPageId, StringSchema);
        Action act = () => fresh.InsertTuple(Text(big));

        act.Should().Throw<CorruptedPageException>().WithMessage("*Circular page chain detected during insert*");
    }

    [Fact]
    public void Heap_UpdateInPlace_ShouldMarkPageDirty()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        var rid = heap.InsertTuple(Text("aaaa"));
        pool.FlushAllPages();

        heap.UpdateTuple(rid, Text("bbbb")).Should().Be(rid);

        AssertFrame(pool, rid.PageId, expectDirty: true);
    }

    [Fact]
    public void Heap_UpdateThatRelocates_ShouldMarkTheOldPageDirtyEvenWhenItIsNotTheTail()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);

        // По 1503 байти: два рядки на сторінку, тож рядки 0-1 на першій сторінці, 2-3 на другій (хвіст)
        string big = new('x', 1500);
        var rids = Enumerable.Range(0, 4).Select(_ => heap.InsertTuple(Text(big))).ToList();
        rids[0].PageId.Should().Be(rids[1].PageId);
        rids[2].PageId.Should().NotBe(rids[0].PageId);
        pool.FlushAllPages();

        var moved = heap.UpdateTuple(rids[0], Text(new string('y', 3000)));

        moved.PageId.Should().NotBe(rids[0].PageId);
        AssertFrame(pool, rids[0].PageId, expectDirty: true); // її бруднить лише видалення старого рядка
        heap.Scan().Should().HaveCount(4);
    }

    [Fact]
    public void Heap_UpdateToExactlyMaximumTupleSize_ShouldSucceed()
    {
        using var pool = new BufferPoolManager(new SpyDisk(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        var rid = heap.InsertTuple(Text("x"));
        var maximum = Text(new string('x', SlottedPage.MaxTupleSize - 3));

        var updated = heap.UpdateTuple(rid, maximum);

        heap.GetTuple(updated).Should().Be(maximum);
    }

    [Fact]
    public void Heap_InsertRightAfterANewPageWasAllocated_ShouldStartFromThatPage()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 8);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), StringSchema);
        string big = new('x', 1500); // два рядки на сторінку

        for (int i = 0; i < 19; i++)
        {
            heap.InsertTuple(Text(big)); // 19-й рядок виділяє десяту сторінку
        }

        pool.ResetStatistics();
        heap.InsertTuple(Text(big));

        (pool.CacheHits + pool.CacheMisses).Should().Be(1);
    }

    // ---------- DiskStorageManager ----------

    [Fact]
    public void Disk_ShouldAcceptBuffersLargerThanOnePage_AndRejectSmallOnesWithPlainArgumentException()
    {
        string path = Path.Combine(Path.GetTempPath(), $"minisql_mut_{Guid.NewGuid():N}.db");

        try
        {
            using var disk = new DiskStorageManager(path);
            disk.AllocatePage();

            Action readLarge = () => disk.ReadPage(0, new byte[EngineConstants.PageSize * 2]);
            Action writeLarge = () => disk.WritePage(0, new byte[EngineConstants.PageSize * 2]);
            Action readSmall = () => disk.ReadPage(0, new byte[10]);
            Action writeSmall = () => disk.WritePage(0, new byte[10]);

            readLarge.Should().NotThrow();
            writeLarge.Should().NotThrow();
            readSmall.Should().ThrowExactly<ArgumentException>().WithMessage("*Destination buffer must be at least*");
            writeSmall.Should().ThrowExactly<ArgumentException>().WithMessage("*Source buffer must be at least*");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    // ---------- TupleSerializer / NullBitmap ----------

    [Fact]
    public void Serializer_ShouldNotDependOnPreviousBufferContents()
    {
        var schema = new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("name", DataType.String, IsNullable: true),
            new ColumnDef("age", DataType.Int32, IsNullable: true)
        ]);
        var tuple = new Tuple(new DataValue[] { 1, "ab", 5 });
        int size = TupleSerializer.CalculateSerializedSize(tuple, schema);
        byte[] buffer = Enumerable.Repeat((byte)0xFF, size).ToArray();

        TupleSerializer.Serialize(tuple, schema, buffer);

        TupleSerializer.Deserialize(buffer, schema).Should().Be(tuple);
    }

    [Fact]
    public void Deserializer_ErrorMessages_ShouldReportExactByteCounts()
    {
        var stringSchema = new Schema([new ColumnDef("s", DataType.String, IsNullable: false)]);
        var intSchema = new Schema([new ColumnDef("i", DataType.Int32, IsNullable: false)]);

        Action tooLong = () => TupleSerializer.Deserialize(new byte[] { 0, 10, 0, 1, 2, 3 }, stringSchema);
        Action trailing = () => TupleSerializer.Deserialize(new byte[] { 0, 1, 0, 0, 0, 7, 7 }, intSchema);

        tooLong.Should().Throw<CorruptedPageException>()
            .WithMessage("*String length (10 bytes) exceeds remaining tuple payload (3 bytes)*");
        trailing.Should().Throw<CorruptedPageException>().WithMessage("*contains 2 unexpected trailing bytes*");
    }

    [Fact]
    public void NullBitmap_SettingTheSameBitTwice_ShouldKeepItSet()
    {
        byte[] bitmap = new byte[1];

        NullBitmap.SetNull(bitmap, 3, true);
        NullBitmap.SetNull(bitmap, 3, true);

        NullBitmap.IsNull(bitmap, 3).Should().BeTrue();
    }

    [Fact]
    public void Catalog_OpenTableHeap_ShouldKeepTailHintBetweenStatements()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 8);
        var catalog = CatalogManager.CreateNew(pool);
        catalog.CreateTable("t", StringSchema);

        // По ~1500 байт: два рядки на сторінку, тож 20 рядків займають ~10 сторінок
        for (int i = 0; i < 20; i++)
        {
            catalog.OpenTableHeap("t").InsertTuple(Text(new string('x', 1500)));
        }

        pool.ResetStatistics();
        catalog.OpenTableHeap("t").InsertTuple(Text(new string('x', 1500)));

        (pool.CacheHits + pool.CacheMisses).Should().BeLessThanOrEqualTo(3);
    }

    [Fact]
    public void Catalog_AfterReopen_FirstInsertShouldRememberItsPageForLaterInserts()
    {
        var disk = new InMemoryDiskManager();
        using (var pool = new BufferPoolManager(disk, poolSize: 8))
        {
            var catalog = CatalogManager.CreateNew(pool);
            catalog.CreateTable("t", StringSchema);

            // 19 рядків по ~1500 байт: 9 повних сторінок і десята з одним рядком (на ній лишається місце)
            for (int i = 0; i < 19; i++)
            {
                catalog.OpenTableHeap("t").InsertTuple(Text(new string('x', 1500)));
            }
        }

        using var reopened = new BufferPoolManager(disk, poolSize: 8);
        var loaded = CatalogManager.LoadExisting(reopened);
        loaded.OpenTableHeap("t").InsertTuple(Text(new string('x', 1500))); // проходить ланцюжок з початку
        reopened.ResetStatistics();

        loaded.OpenTableHeap("t").InsertTuple(Text(new string('x', 1500)));

        (reopened.CacheHits + reopened.CacheMisses).Should().BeLessThanOrEqualTo(3);
    }
}
