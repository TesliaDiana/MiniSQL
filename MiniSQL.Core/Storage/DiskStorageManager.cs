using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

public sealed class DiskStorageManager : IDiskManager
{
    private readonly Stream _stream;
    private bool _disposed;

    public string FilePath { get; }

    public uint PageCount
    {
        get
        {
            ThrowIfDisposed();
            return (uint)(_stream.Length / EngineConstants.PageSize);
        }
    }

    public DiskStorageManager(string filePath) : this(OpenFile(filePath), filePath)
    {
    }

    /// <summary>Шов для тестів: будь-який потік, що вміє читати, писати та переміщуватись.</summary>
    internal DiskStorageManager(Stream stream, string description)
    {
        ArgumentNullException.ThrowIfNull(stream);

        _stream = stream;
        FilePath = description;

        long length = _stream.Length;
        if (length % EngineConstants.PageSize != 0)
        {
            _stream.Dispose();
            throw new CorruptedPageException(
                $"Database file '{description}' size ({length} bytes) is not aligned to {EngineConstants.PageSize}-byte pages.");
        }
    }

    private static FileStream OpenFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Database file path cannot be empty.", nameof(filePath));
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new FileStream(
            filePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 0,
            options: FileOptions.RandomAccess);
    }

    public void ReadPage(uint pageId, Span<byte> destination)
    {
        ThrowIfDisposed();

        if (destination.Length < EngineConstants.PageSize)
        {
            throw new ArgumentException(
                $"Destination buffer must be at least {EngineConstants.PageSize} bytes.",
                nameof(destination));
        }

        if (pageId >= PageCount)
        {
            throw new StorageException($"Cannot read page {pageId}: file contains only {PageCount} pages.");
        }

        long offset = (long)pageId * EngineConstants.PageSize;
        _stream.Seek(offset, SeekOrigin.Begin);

        try
        {
            _stream.ReadExactly(destination[..EngineConstants.PageSize]);
        }
        catch (EndOfStreamException)
        {
            throw new StorageException($"Unexpected end of file while reading page {pageId}.");
        }
    }

    public void WritePage(uint pageId, ReadOnlySpan<byte> source)
    {
        ThrowIfDisposed();

        if (source.Length < EngineConstants.PageSize)
        {
            throw new ArgumentException(
                $"Source buffer must be at least {EngineConstants.PageSize} bytes.",
                nameof(source));
        }

        long offset = (long)pageId * EngineConstants.PageSize;
        _stream.Seek(offset, SeekOrigin.Begin);
        _stream.Write(source[..EngineConstants.PageSize]);
    }

    public uint AllocatePage()
    {
        ThrowIfDisposed();

        uint newPageId = PageCount;
        Span<byte> zeroedPage = stackalloc byte[EngineConstants.PageSize];
        WritePage(newPageId, zeroedPage);
        return newPageId;
    }

    public void Flush()
    {
        ThrowIfDisposed();
        FlushStream();
    }

    private void FlushStream()
    {
        if (_stream is FileStream file)
        {
            file.Flush(flushToDisk: true);
        }
        else
        {
            _stream.Flush();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            FlushStream();
        }
        finally
        {
            _stream.Dispose();
        }
    }
}
