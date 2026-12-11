using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;
using System.Buffers.Binary;

namespace MiniSQL.Tests.Storage;

/// <summary>Потік, що віддає не більше maxChunk байтів за один Read, як це роблять мережеві й деякі файлові потоки.</summary>
internal sealed class TrickleStream : Stream
{
    private readonly MemoryStream _inner = new();
    private readonly int _maxChunk;
    private readonly long? _reportedLength;

    public TrickleStream(byte[] data, int maxChunk, long? reportedLength = null)
    {
        _inner.Write(data, 0, data.Length);
        _inner.Position = 0;
        _maxChunk = maxChunk;
        _reportedLength = reportedLength;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => _reportedLength ?? _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public int FlushCalls { get; private set; }

    public override void Flush()
    {
        FlushCalls++;
        _inner.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        _inner.Read(buffer, offset, Math.Min(count, _maxChunk));

    public override int Read(Span<byte> buffer) =>
        _inner.Read(buffer[..Math.Min(buffer.Length, _maxChunk)]);

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

    public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
}

public class DiskStreamSeamTests
{
    private static byte[] Pages(int count)
    {
        byte[] data = new byte[count * EngineConstants.PageSize];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        return data;
    }

    [Fact]
    public void ReadPage_FromStreamThatReturnsShortReads_ShouldStillFillWholePage()
    {
        byte[] data = Pages(2);
        using var disk = new DiskStorageManager(new TrickleStream(data, maxChunk: 7), "trickle");

        byte[] page = new byte[EngineConstants.PageSize];
        disk.ReadPage(1, page);

        page.Should().Equal(data[EngineConstants.PageSize..]);
    }

    [Fact]
    public void WriteAndRead_OverNonFileStream_ShouldRoundTripAndFlushWithoutError()
    {
        using var disk = new DiskStorageManager(new TrickleStream([], maxChunk: 100), "trickle");

        uint id = disk.AllocatePage();
        byte[] written = Pages(1);
        disk.WritePage(id, written);
        disk.Flush();

        byte[] read = new byte[EngineConstants.PageSize];
        disk.ReadPage(id, read);

        read.Should().Equal(written);
        disk.PageCount.Should().Be(1);
    }

    [Fact]
    public void WritePage_WithBufferLargerThanOnePage_ShouldWriteExactlyOnePage()
    {
        using var disk = new DiskStorageManager(new TrickleStream([], maxChunk: 100), "x");
        disk.AllocatePage();

        disk.WritePage(0, new byte[EngineConstants.PageSize * 2]);

        disk.PageCount.Should().Be(1);
    }

    [Fact]
    public void ReadPage_WhenStreamEndsEarlierThanItsLength_ShouldThrowStorageException()
    {
        // Потік обіцяє одну сторінку, але даних у ньому немає
        using var disk = new DiskStorageManager(
            new TrickleStream([], maxChunk: 10, reportedLength: EngineConstants.PageSize), "liar");

        Action act = () => disk.ReadPage(0, new byte[EngineConstants.PageSize]);

        act.Should().Throw<StorageException>().WithMessage("*end of file*");
    }

    [Fact]
    public void Constructor_WithMisalignedStream_ShouldThrowCorruptedPage()
    {
        Action act = () => _ = new DiskStorageManager(new TrickleStream(new byte[100], maxChunk: 10), "bad");

        act.Should().Throw<CorruptedPageException>().WithMessage("*size (100 bytes) is not aligned*");
    }

    [Fact]
    public void ReadPage_AtPageCount_ShouldThrowStorageExceptionWithoutTouchingStream()
    {
        using var disk = new DiskStorageManager(new TrickleStream(Pages(2), maxChunk: 100), "two");

        Action act = () => disk.ReadPage(2, new byte[EngineConstants.PageSize]);

        act.Should().Throw<StorageException>().WithMessage("*file contains only 2 pages*");
    }

    [Fact]
    public void ReadPage_AfterDispose_ShouldReportDisposedBeforeCheckingTheBuffer()
    {
        var disk = new DiskStorageManager(new TrickleStream(Pages(1), maxChunk: 100), "x");
        disk.Dispose();

        Action act = () => disk.ReadPage(0, new byte[10]);

        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Constructors_ShouldRejectBlankPathAndNullStream()
    {
        Action blank = () => _ = new DiskStorageManager("   ");
        Action nullStream = () => _ = new DiskStorageManager(null!, "x");

        blank.Should().Throw<ArgumentException>().WithMessage("*cannot be empty*");
        nullStream.Should().Throw<ArgumentNullException>();
    }

        [Fact]
    public void Flush_AndDispose_ShouldFlushTheUnderlyingStream()
    {
        var stream = new TrickleStream(Pages(1), maxChunk: 100);
        var disk = new DiskStorageManager(stream, "x");

        disk.Flush();
        stream.FlushCalls.Should().Be(1);

        disk.Dispose();
        stream.FlushCalls.Should().Be(2);
    }

    [Fact]
    public void AfterDispose_OperationsShouldThrowEvenWhenTheUnderlyingStreamStillWorks()
    {
        var disk = new DiskStorageManager(new TrickleStream(Pages(1), maxChunk: 100), "x");
        disk.Dispose();

        Action count = () => _ = disk.PageCount;
        Action write = () => disk.WritePage(0, new byte[EngineConstants.PageSize]);
        Action flush = () => disk.Flush();

        count.Should().Throw<ObjectDisposedException>();
        write.Should().Throw<ObjectDisposedException>();
        flush.Should().Throw<ObjectDisposedException>();
    }

        [Fact]
    public void Constructor_WithTrailingPartialPageAfterSeveralPages_ShouldThrowCorruptedPage()
    {
        Action act = () => _ = new DiskStorageManager(
            new TrickleStream(new byte[EngineConstants.PageSize * 2 + 100], maxChunk: 100), "torn");

        act.Should().Throw<CorruptedPageException>().WithMessage("*not aligned*");
    }
}
