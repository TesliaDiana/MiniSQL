using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Storage;

public sealed class BufferAndDiskEdgeTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"minisql_edge_{Guid.NewGuid():N}.db");

    // ---------- BufferPoolManager ----------

    [Fact]
    public void BufferPool_Constructor_ShouldRejectNullDiskAndNonPositiveSize()
    {
        Action nullDisk = () => new BufferPoolManager(null!, 1);
        Action zero = () => new BufferPoolManager(new InMemoryDiskManager(), 0);
        Action negative = () => new BufferPoolManager(new InMemoryDiskManager(), -5);

        nullDisk.Should().Throw<ArgumentNullException>();
        zero.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*greater than zero*");
        negative.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*greater than zero*");
    }

    [Fact]
    public void BufferPool_PoolSizeAndCachedPageCount_ShouldReflectUsage()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 3);

        pool.PoolSize.Should().Be(3);
        pool.CachedPageCount.Should().Be(0);

        var frame = pool.NewPage();
        pool.CachedPageCount.Should().Be(1);

        pool.UnpinPage(frame.PageId, isDirty: false);
        pool.CachedPageCount.Should().Be(1);
    }

    [Fact]
    public void BufferPool_Unpin_ShouldRejectAbsentPagesAndDoubleUnpin_AndMarkDirtyOnRequest()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 3);

        Action absent = () => pool.UnpinPage(42, isDirty: false);
        absent.Should().Throw<StorageException>().WithMessage("*not present*");

        var frame = pool.NewPage();
        pool.UnpinPage(frame.PageId, isDirty: true);

        Action twice = () => pool.UnpinPage(frame.PageId, isDirty: false);
        twice.Should().Throw<StorageException>().WithMessage("*PinCount*");

        pool.FlushPage(frame.PageId);
        frame.IsDirty.Should().BeFalse();

        var again = pool.FetchPage(frame.PageId);
        pool.UnpinPage(again.PageId, isDirty: false);
        again.IsDirty.Should().BeFalse();

        var third = pool.FetchPage(frame.PageId);
        pool.UnpinPage(third.PageId, isDirty: true);
        third.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void BufferPool_FlushPage_ShouldWriteOnlyThatPageAndIgnoreUncachedPages()
    {
        var disk = new InMemoryDiskManager();
        using var pool = new BufferPoolManager(disk, poolSize: 3);

        var frame = pool.NewPage();
        frame.Data[7] = 0x5A;
        pool.UnpinPage(frame.PageId, isDirty: true);

        disk.Snapshot(frame.PageId)[7].Should().Be(0); // до FlushPage на диску ще нулі
        pool.FlushPage(frame.PageId);

        disk.Snapshot(frame.PageId)[7].Should().Be(0x5A);
        frame.IsDirty.Should().BeFalse();

        Action uncached = () => pool.FlushPage(999);
        uncached.Should().NotThrow();
    }

    [Fact]
    public void BufferPool_Statistics_ShouldCountHitsMissesAndResetCleanly()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 1);

        pool.CacheHitRatio.Should().Be(0.0);

        var first = pool.NewPage();
        pool.UnpinPage(first.PageId, isDirty: true);
        var second = pool.NewPage(); // витісняє сторінку 0
        pool.UnpinPage(second.PageId, isDirty: true);

        pool.ResetStatistics();
        pool.CacheHits.Should().Be(0);
        pool.CacheMisses.Should().Be(0);

        pool.FetchPage(0);  // промах: сторінки 0 немає в кеші
        pool.FetchPage(0);  // влучання: вона вже закріплена в пулі

        pool.CacheMisses.Should().Be(1);
        pool.CacheHits.Should().Be(1);
        pool.CacheHitRatio.Should().Be(0.5);

        pool.UnpinPage(0, isDirty: false);
        pool.UnpinPage(0, isDirty: false);
    }

    [Fact]
    public void BufferPool_Eviction_ShouldFollowLeastRecentlyUsedOrder()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 3);

        for (int i = 0; i < 3; i++)
        {
            var frame = pool.NewPage();
            if (i == 1)
            {
                frame.Data[0] = 0x11;
            }

            pool.UnpinPage(frame.PageId, isDirty: true);
        }

        // Порядок витіснення: 0, 1, 2. Торкаємося 0 -> стає 1, 2, 0
        pool.FetchPage(0);
        pool.UnpinPage(0, isDirty: false);

        // Нова сторінка витісняє найдавнішу, тобто 1. Порядок: 2, 0, 3
        var added = pool.NewPage();
        pool.UnpinPage(added.PageId, isDirty: false);

        pool.ResetStatistics();
        foreach (uint pageId in new uint[] { 0, 2, 3 })
        {
            pool.FetchPage(pageId);
            pool.UnpinPage(pageId, isDirty: false);
        }

        pool.CacheHits.Should().Be(3);
        pool.CacheMisses.Should().Be(0);

        var reloaded = pool.FetchPage(1); // витіснена сторінка читається з диска разом зі своїми змінами
        reloaded.Data[0].Should().Be(0x11);
        pool.CacheMisses.Should().Be(1);
        pool.UnpinPage(1, isDirty: false);
    }

    [Fact]
    public void BufferPool_FetchOfMissingPage_ShouldThrowAndNotCacheAnything()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 2);

        Action act = () => pool.FetchPage(5);

        act.Should().Throw<StorageException>().WithMessage("*Cannot read page*");
        pool.CachedPageCount.Should().Be(0);
    }

    [Fact]
    public void BufferPool_AfterDispose_ShouldRejectEveryOperationAndAllowRepeatedDispose()
    {
        var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 2);
        pool.Dispose();
        pool.Dispose();

        Action fetch = () => pool.FetchPage(0);
        Action create = () => pool.NewPage();
        Action unpin = () => pool.UnpinPage(0, false);
        Action flush = () => pool.FlushPage(0);
        Action flushAll = () => pool.FlushAllPages();

        fetch.Should().Throw<ObjectDisposedException>();
        create.Should().Throw<ObjectDisposedException>();
        unpin.Should().Throw<ObjectDisposedException>();
        flush.Should().Throw<ObjectDisposedException>();
        flushAll.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void BufferPool_PageUnpinnedFewerTimesThanPinned_ShouldStayPinnedAndNotBeEvicted()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 1);
        var frame = pool.NewPage();                    // пін 1
        pool.FetchPage(frame.PageId);                  // пін 2
        pool.UnpinPage(frame.PageId, isDirty: false);  // пін 1

        Action act = () => pool.NewPage();

        act.Should().Throw<StorageException>().WithMessage("*pinned*");
        frame.PinCount.Should().Be(1);
        pool.UnpinPage(frame.PageId, isDirty: false);
    }

    [Fact]
    public void BufferPool_WhenEvictionWriteFails_VictimShouldStayEvictableAfterTheDiskRecovers()
    {
        var disk = new SpyDisk();
        using var pool = new BufferPoolManager(disk, poolSize: 1);
        var first = pool.NewPage();
        first.Data[0] = 7;
        pool.UnpinPage(first.PageId, isDirty: true);
        disk.FailWritesAfter = disk.WriteCalls; // наступний запис сторінки впаде

        Action fail = () => pool.NewPage();

        fail.Should().Throw<StorageException>().WithMessage("*injected write failure*");
        disk.FailWritesAfter = null;
        var second = pool.NewPage(); // витіснення тієї самої сторінки тепер має вдатися
        second.PageId.Should().Be(1);
        pool.UnpinPage(second.PageId, isDirty: false);
    }

    // ---------- DiskStorageManager ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Disk_Constructor_ShouldRejectBlankPath(string path)
    {
        Action act = () => new DiskStorageManager(path);

        act.Should().Throw<ArgumentException>().WithMessage("*cannot be empty*");
    }

    [Fact]
    public void Disk_Constructor_ShouldCreateMissingDirectoriesAndExposeFilePath()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"minisql_dir_{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "nested", "x.db");

        try
        {
            using (var disk = new DiskStorageManager(path))
            {
                disk.FilePath.Should().Be(path);
                disk.PageCount.Should().Be(0);
            }

            File.Exists(path).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Disk_ReadAndWrite_ShouldRejectBuffersSmallerThanOnePage()
    {
        using var disk = new DiskStorageManager(_path);
        disk.AllocatePage();

        Action read = () => disk.ReadPage(0, new byte[100]);
        Action write = () => disk.WritePage(0, new byte[100]);

        read.Should().Throw<ArgumentException>().WithMessage("*Destination buffer must be at least 4096*");
        write.Should().Throw<ArgumentException>().WithMessage("*Source buffer must be at least 4096*");
    }

    [Fact]
    public void Disk_WritePageBeyondEnd_ShouldExtendFileWithZeroFilledGap()
    {
        using var disk = new DiskStorageManager(_path);

        byte[] data = new byte[EngineConstants.PageSize];
        data[10] = 0x7E;
        disk.WritePage(3, data);

        disk.PageCount.Should().Be(4);

        byte[] read = new byte[EngineConstants.PageSize];
        disk.ReadPage(3, read);
        read[10].Should().Be(0x7E);

        disk.ReadPage(1, read);
        read.Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Disk_AfterDispose_ShouldRejectEveryOperationAndAllowRepeatedDispose()
    {
        var disk = new DiskStorageManager(_path);
        disk.Flush();
        disk.Dispose();
        disk.Dispose();

        Action count = () => _ = disk.PageCount;
        Action allocate = () => disk.AllocatePage();
        Action flush = () => disk.Flush();
        Action read = () => disk.ReadPage(0, new byte[EngineConstants.PageSize]);
        Action write = () => disk.WritePage(0, new byte[EngineConstants.PageSize]);

        count.Should().Throw<ObjectDisposedException>();
        allocate.Should().Throw<ObjectDisposedException>();
        flush.Should().Throw<ObjectDisposedException>();
        read.Should().Throw<ObjectDisposedException>();
        write.Should().Throw<ObjectDisposedException>();
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
