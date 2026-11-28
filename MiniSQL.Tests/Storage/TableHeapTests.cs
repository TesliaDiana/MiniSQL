using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public sealed class TableHeapTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_heap_test_{Guid.NewGuid():N}.db");

    private static Schema CreateUsersSchema() => new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("name", DataType.String, IsNullable: false),
        new ColumnDef("bio", DataType.String, IsNullable: true)
    ]);

    [Fact]
    public void InsertGetAndDelete_ShouldManageSingleAndMultipleTuples()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 4);
        var schema = CreateUsersSchema();

        uint firstPageId = TableHeap.CreateFirstPage(pool);
        var heap = new TableHeap(pool, firstPageId, schema);

        var t1 = new Tuple([1, "Alice", "Engineer"]);
        var t2 = new Tuple([2, "Bob", DataValue.Null]);

        var rid1 = heap.InsertTuple(t1);
        var rid2 = heap.InsertTuple(t2);

        heap.GetTuple(rid1).Should().Be(t1);
        heap.GetTuple(rid2).Should().Be(t2);

        heap.DeleteTuple(rid1).Should().BeTrue();
        heap.DeleteTuple(rid1).Should().BeFalse();
        heap.TryGetTuple(rid1, out _).Should().BeFalse();

        heap.Scan().Select(x => x.Tuple).Should().ContainSingle().Which.Should().Be(t2);
    }

    [Fact]
    public void InsertManyTuples_ShouldAllocateAndChainMultiplePagesEvenWithTinyBufferPool()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        // Навмисно беремо poolSize: 1, щоб перевірити відсутність витоків і подвійних пінів
        using var pool = new BufferPoolManager(disk, poolSize: 1);
        var schema = CreateUsersSchema();

        uint firstPageId = TableHeap.CreateFirstPage(pool);
        var heap = new TableHeap(pool, firstPageId, schema);

        string padding = new('x', 300);
        var insertedRids = new List<RecordId>();

        // 40 кортежів * ~315 байт > 12 KB => гарантовано створиться 4+ сторінки
        for (int i = 0; i < 40; i++)
        {
            var rid = heap.InsertTuple(new Tuple([i, $"User_{i}", padding]));
            insertedRids.Add(rid);
        }

        insertedRids.Select(r => r.PageId).Distinct().Count().Should().BeGreaterThanOrEqualTo(4);

        var scanned = heap.Scan().ToList();
        scanned.Should().HaveCount(40);
        scanned.Select(x => x.Tuple[0].AsInt32).Should().Equal(Enumerable.Range(0, 40));

        // Перевіряємо ранній вихід із Scan() (імітація LIMIT 5) — піни не повинні текти
        var firstFive = heap.Scan().Take(5).ToList();
        firstFive.Should().HaveCount(5);

        // Після Take(5) пул на 1 слот має залишитись повністю працездатним
        var extraRid = heap.InsertTuple(new Tuple([999, "AfterLimit", DataValue.Null]));
        heap.GetTuple(extraRid)[0].AsInt32.Should().Be(999);
    }

    [Fact]
    public void UpdateTuple_ShouldUpdateInPlaceAndRelocateToNewPageWhenGrown()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        var schema = CreateUsersSchema();

        uint firstPageId = TableHeap.CreateFirstPage(pool);
        var heap = new TableHeap(pool, firstPageId, schema);

        // Заповнюємо майже всю першу сторінку двома великими рядками
        var rid1 = heap.InsertTuple(new Tuple([1, "A", new string('a', 1900)]));
        var rid2 = heap.InsertTuple(new Tuple([2, "B", new string('b', 1900)]));
        rid1.PageId.Should().Be(rid2.PageId);

        // Зменшення розміру -> оновлення на тій самій сторінці, RID зберігається
        var updatedSmallRid = heap.UpdateTuple(rid1, new Tuple([1, "A", "short"]));
        updatedSmallRid.Should().Be(rid1);
        heap.GetTuple(updatedSmallRid)[2].AsString.Should().Be("short");

        // Різке збільшення (3000 байт не влізе поруч із rid2 на 1900 байт) -> перенесення на нову сторінку
        string hugeBio = new('z', 3000);
        var relocatedRid = heap.UpdateTuple(updatedSmallRid, new Tuple([1, "A_Big", hugeBio]));

        relocatedRid.PageId.Should().NotBe(rid1.PageId);
        heap.TryGetTuple(rid1, out _).Should().BeFalse(); // Старий слот видалено
        heap.GetTuple(relocatedRid)[2].AsString.Should().Be(hugeBio);

        // Другий рядок залишився на місці, сумарно в таблиці 2 рядки
        heap.Scan().Should().HaveCount(2);
    }

    [Fact]
    public void InsertTuple_ShouldNotRewalkWholePageChain_WhenTailPageIsKnown()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 4);
        var schema = CreateUsersSchema();

        uint firstPageId = TableHeap.CreateFirstPage(pool);
        var heap = new TableHeap(pool, firstPageId, schema);

        // Кортеж ~1010 байт: 4 на сторінку, тож 40 рядків займуть 10 заповнених сторінок
        string padding = new('x', 1000);
        for (int i = 0; i < 40; i++)
        {
            heap.InsertTuple(new Tuple([i, "u", padding]));
        }

        pool.ResetStatistics();

        // Цей рядок (~110 байт) не влазить у жодну з 10 сторінок: стара реалізація зробила б 10+ звернень до пулу
        heap.InsertTuple(new Tuple([999, "u", new string('y', 100)]));

        (pool.CacheHits + pool.CacheMisses).Should().BeLessThanOrEqualTo(3);
        heap.Scan().Should().HaveCount(41);
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            File.Delete(_tempDbPath);
        }
    }
}
