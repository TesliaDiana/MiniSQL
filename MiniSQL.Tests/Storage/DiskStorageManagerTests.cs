using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public sealed class DiskStorageManagerTests : IDisposable
{
    private readonly string _tempDbPath;

    public DiskStorageManagerTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"minisql_disk_{Guid.NewGuid():N}.db");
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            File.Delete(_tempDbPath);
        }
    }

    [Fact]
    public void AllocateWriteAndReadPage_ShouldPersist4KbBlocksAccurately()
    {
        using (var disk = new DiskStorageManager(_tempDbPath))
        {
            disk.PageCount.Should().Be(0);

            uint p0 = disk.AllocatePage();
            uint p1 = disk.AllocatePage();

            p0.Should().Be(0);
            p1.Should().Be(1);
            disk.PageCount.Should().Be(2);

            byte[] writeBuf = new byte[EngineConstants.PageSize];
            writeBuf[0] = 0xAA;
            writeBuf[2048] = 0xBB;
            writeBuf[4095] = 0xCC;

            disk.WritePage(p1, writeBuf);
        }

        // Відкриваємо файл повторно, щоб перевірити реальне збереження на диску
        using (var reopenedDisk = new DiskStorageManager(_tempDbPath))
        {
            reopenedDisk.PageCount.Should().Be(2);

            byte[] readBuf = new byte[EngineConstants.PageSize];
            reopenedDisk.ReadPage(1, readBuf);

            readBuf[0].Should().Be(0xAA);
            readBuf[2048].Should().Be(0xBB);
            readBuf[4095].Should().Be(0xCC);
        }
    }

    [Fact]
    public void ReadPage_ShouldThrowStorageException_WhenPageIdOutOfRange()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        disk.AllocatePage();

        Action act = () =>
        {
            byte[] buf = new byte[EngineConstants.PageSize];
            disk.ReadPage(1, buf);
        };

        act.Should().Throw<StorageException>().WithMessage("*Cannot read page 1*");
    }

    [Fact]
    public void WritePage_ShouldPlaceThePageAtPageIdTimesPageSizeInTheFile()
    {
        using (var disk = new DiskStorageManager(_tempDbPath))
        {
            disk.AllocatePage();
            disk.AllocatePage();
            byte[] page = new byte[EngineConstants.PageSize];
            page[0] = 0xAB;
            page[EngineConstants.PageSize - 1] = 0xCD;
            disk.WritePage(1, page);
        }

        byte[] file = File.ReadAllBytes(_tempDbPath);

        file.Length.Should().Be(2 * EngineConstants.PageSize);
        file[0].Should().Be(0);
        file[EngineConstants.PageSize].Should().Be(0xAB);
        file[2 * EngineConstants.PageSize - 1].Should().Be(0xCD);
    }

    [Fact]
    public void Constructor_ShouldThrowCorruptedPageException_WhenFileSizeNotMultipleOf4096()
    {
        File.WriteAllBytes(_tempDbPath, new byte[100]);

        Action act = () => _ = new DiskStorageManager(_tempDbPath);

        act.Should().Throw<CorruptedPageException>().WithMessage("*size (100 bytes) is not aligned*");
    }
}
