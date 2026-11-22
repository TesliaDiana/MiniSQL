using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

public sealed class DiskStorageManager : IDiskManager
{
    private readonly FileStream _fileStream;
    private bool _disposed;

    public string FilePath { get; }

    public uint PageCount
    {
        get
        {
            ThrowIfDisposed();
            return (uint)(_fileStream.Length / EngineConstants.PageSize);
        }
    }

    public DiskStorageManager(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Database file path cannot be empty.", nameof(filePath));
        }

        FilePath = filePath;

        string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _fileStream = new FileStream(
            filePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: EngineConstants.PageSize,
            options: FileOptions.RandomAccess);

        long fileLength = _fileStream.Length;
        if (fileLength % EngineConstants.PageSize != 0)
        {
            _fileStream.Dispose();
            throw new CorruptedPageException(
                $"Database file '{filePath}' size ({fileLength} bytes) is not aligned to {EngineConstants.PageSize}-byte pages.");
        }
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
        _fileStream.Seek(offset, SeekOrigin.Begin);
        _fileStream.ReadExactly(destination[..EngineConstants.PageSize]);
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
        _fileStream.Seek(offset, SeekOrigin.Begin);
        _fileStream.Write(source[..EngineConstants.PageSize]);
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
        _fileStream.Flush(flushToDisk: true);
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

        _fileStream.Flush(flushToDisk: true);
        _fileStream.Dispose();
        _disposed = true;
    }
}
