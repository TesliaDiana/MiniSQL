using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Tests.Fuzzing;

/// <summary>
/// Диск у пам'яті з лічильниками викликів і штучними збоями: читання (FailReads), 
/// запису (FailWritesAfter) та виділення сторінки (FailAllocate).
/// </summary>
internal sealed class SpyDisk : IDiskManager
{
    private readonly InMemoryDiskManager _inner = new();

    public int FlushCalls { get; private set; }
    public int WriteCalls { get; private set; }
    public int DisposeCalls { get; private set; }
    public bool FailReads { get; set; }
    public bool IsDisposed { get; private set; }
    public bool FailWritesWithIOException { get; set; }

    public uint PageCount => _inner.PageCount;

    public void ReadPage(uint pageId, Span<byte> destination)
    {
        if (FailReads)
        {
            throw new StorageException("injected read failure");
        }

        _inner.ReadPage(pageId, destination);
    }

    public int? FailWritesAfter { get; set; }

    public void WritePage(uint pageId, ReadOnlySpan<byte> source)
    {
        if (FailWritesAfter is int limit && WriteCalls >= limit)
        {
            throw FailWritesWithIOException
                ? new IOException("injected disk I/O failure")
                : new StorageException("injected write failure");
        }

        WriteCalls++;
        _inner.WritePage(pageId, source);
    }

    public bool FailAllocate { get; set; }

    public uint AllocatePage()
    {
        if (FailAllocate)
        {
            throw new StorageException("injected allocation failure");
        }

        return _inner.AllocatePage();
    }

    public void Flush()
    {
        FlushCalls++;
        _inner.Flush();
    }

    public void Dispose()
    {
        DisposeCalls++;
        IsDisposed = true;
        _inner.Dispose();
    }
}
