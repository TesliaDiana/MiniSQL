using FluentAssertions;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public sealed class BufferPoolManagerTests : IDisposable
{
    private readonly string _tempDbPath;

    public BufferPoolManagerTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"minisql_bpm_{Guid.NewGuid():N}.db");
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            File.Delete(_tempDbPath);
        }
    }

    [Fact]
    public void FetchPage_ShouldCachePagesAndTrackHitRatio()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 3);

        var p0 = pool.NewPage();
        p0.Data[0] = 0x42;
        pool.UnpinPage(p0.PageId, isDirty: true);

        pool.ResetStatistics();

        // Перше читання має потрапити в кеш (Cache Hit)
        var fetched1 = pool.FetchPage(p0.PageId);
        fetched1.Data[0].Should().Be(0x42);
        fetched1.PinCount.Should().Be(1);
        pool.UnpinPage(p0.PageId, isDirty: false);

        pool.CacheHits.Should().Be(1);
        pool.CacheMisses.Should().Be(0);
        pool.CacheHitRatio.Should().Be(1.0);
    }

    [Fact]
    public void Eviction_ShouldEvictLeastRecentlyUsedPageAndFlushDirtyDataToDisk()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 2);

        // Створюємо сторінки 0 та 1 і заповнюємо пул на 2 слоти
        var p0 = pool.NewPage();
        p0.Data[10] = 0x11;
        pool.UnpinPage(p0.PageId, isDirty: true);

        var p1 = pool.NewPage();
        uint page1Id = p1.PageId;
        p1.Data[10] = 0x22;
        pool.UnpinPage(page1Id, isDirty: true);

        // Звертаємося до сторінки 0 знову -> тепер сторінка 1 стає найдавніше використаною (LRU)
        var touchedP0 = pool.FetchPage(p0.PageId);
        pool.UnpinPage(touchedP0.PageId, isDirty: false);

        // Створюємо сторінку 2 -> має витіснитися сторінка 1 (а не 0!), а її зміни записатися на диск
        var p2 = pool.NewPage();
        p2.Data[10] = 0x33;
        pool.UnpinPage(p2.PageId, isDirty: true);

        // Завантажуємо сторінку 1 назад із диска (витісниться сторінка 0) -> дані 0x22 повинні зберегтися
        var reloadedP1 = pool.FetchPage(page1Id);
        reloadedP1.Data[10].Should().Be(0x22);
        reloadedP1.IsDirty.Should().BeFalse();
        pool.UnpinPage(reloadedP1.PageId, isDirty: false);
    }

    [Fact]
    public void Eviction_ShouldNeverEvictPinnedPages_AndThrowWhenAllPinned()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 2);

        // Закріплюємо сторінку 0 і НЕ викликаємо UnpinPage
        var pinnedP0 = pool.NewPage();
        pinnedP0.Data[0] = 0x99;

        // Сторінка 1 створюється і одразу відпускається (PinCount == 0)
        var unpinnedP1 = pool.NewPage();
        pool.UnpinPage(unpinnedP1.PageId, isDirty: false);

        // Створення сторінки 2 має витіснити саме сторінку 1, залишивши закріплену сторінку 0 в RAM
        var pinnedP2 = pool.NewPage();

        pinnedP0.PinCount.Should().Be(1);
        pinnedP2.PinCount.Should().Be(1);

        // Тепер обидві сторінки в пулі (0 і 2) закріплені -> спроба створити ще одну має кинути виняток
        Action overflow = () => pool.NewPage();
        overflow.Should().Throw<StorageException>().WithMessage("*pinned*");

        pool.UnpinPage(pinnedP0.PageId, isDirty: true);
        pool.UnpinPage(pinnedP2.PageId, isDirty: false);
    }

    [Fact]
    public void FlushAllPages_ShouldPersistChangesAcrossDatabaseReopen()
    {
        using (var disk = new DiskStorageManager(_tempDbPath))
        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            var page = pool.NewPage();
            page.Data[500] = 0x7F;
            pool.UnpinPage(page.PageId, isDirty: true);
            pool.FlushAllPages();
        }

        using (var disk = new DiskStorageManager(_tempDbPath))
        using (var pool = new BufferPoolManager(disk, poolSize: 4))
        {
            var loaded = pool.FetchPage(0);
            loaded.Data[500].Should().Be(0x7F);
            pool.UnpinPage(0, isDirty: false);
        }
    }
}
