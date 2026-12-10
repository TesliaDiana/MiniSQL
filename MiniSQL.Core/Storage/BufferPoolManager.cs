using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

public sealed class BufferPoolManager : IDisposable
{
    private readonly IDiskManager _diskManager;
    private readonly int _poolSize;
    private readonly Dictionary<uint, BufferFrame> _pageTable;
    private readonly LruReplacer _replacer = new();
    private bool _disposed;

    public int PoolSize => _poolSize;
    public int CachedPageCount => _pageTable.Count;

    // Метрики для бенчмарку ефективності кешу (Section 7.6)
    public long CacheHits { get; private set; }
    public long CacheMisses { get; private set; }
    public double CacheHitRatio => (CacheHits + CacheMisses) == 0
        ? 0.0
        : (double)CacheHits / (CacheHits + CacheMisses);

    public BufferPoolManager(IDiskManager diskManager, int poolSize = 10)
    {
        ArgumentNullException.ThrowIfNull(diskManager);

        if (poolSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(poolSize), "Buffer pool size must be greater than zero.");
        }

        _diskManager = diskManager;
        _poolSize = poolSize;
        _pageTable = new Dictionary<uint, BufferFrame>(poolSize);
    }

    public BufferFrame FetchPage(uint pageId)
    {
        ThrowIfDisposed();

        if (_pageTable.TryGetValue(pageId, out var existingFrame))
        {
            CacheHits++;
            existingFrame.PinCount++;
            _replacer.Pin(pageId);
            return existingFrame;
        }

        CacheMisses++;

        var frame = ObtainFreeFrame();
        frame.Reset(pageId);

        _diskManager.ReadPage(pageId, frame.Data);

        frame.PinCount = 1;
        _pageTable[pageId] = frame;
        return frame;
    }

    public BufferFrame NewPage()
    {
        ThrowIfDisposed();

        // Спершу переконуємося, що є вільний або доступний для витіснення фрейм,
        // і лише потім виділяємо нову сторінку на диску
        var frame = ObtainFreeFrame();

        uint newPageId = _diskManager.AllocatePage();
        frame.Reset(newPageId);
        frame.PinCount = 1;
        frame.IsDirty = true;

        _pageTable[newPageId] = frame;
        return frame;
    }

    public void UnpinPage(uint pageId, bool isDirty)
    {
        ThrowIfDisposed();

        if (!_pageTable.TryGetValue(pageId, out var frame))
        {
            throw new StorageException($"Page {pageId} is not present in the buffer pool.");
        }

        if (frame.PinCount <= 0)
        {
            throw new StorageException($"Page {pageId} cannot be unpinned because its PinCount is already 0.");
        }

        if (isDirty)
        {
            frame.IsDirty = true;
        }

        frame.PinCount--;

        if (frame.PinCount == 0)
        {
            _replacer.Unpin(pageId);
        }
    }

    internal void FlushPage(uint pageId)
    {
        ThrowIfDisposed();

        if (_pageTable.TryGetValue(pageId, out var frame) && frame.IsDirty)
        {
            _diskManager.WritePage(pageId, frame.Data);
            frame.IsDirty = false;
        }
    }

    public void FlushAllPages()
    {
        ThrowIfDisposed();

        foreach (var frame in _pageTable.Values)
        {
            if (frame.IsDirty)
            {
                _diskManager.WritePage(frame.PageId, frame.Data);
                frame.IsDirty = false;
            }
        }

        _diskManager.Flush();
    }

    public void ResetStatistics()
    {
        CacheHits = 0;
        CacheMisses = 0;
    }

    private BufferFrame ObtainFreeFrame()
    {
        if (_pageTable.Count < _poolSize)
        {
            return new BufferFrame();
        }

        if (!_replacer.TryEvict(out uint victimPageId))
        {
            throw new StorageException(
                $"Buffer pool is full ({_poolSize} pages) and all pages are currently pinned.");
        }

        var victimFrame = _pageTable[victimPageId];

        if (victimFrame.IsDirty)
        {
            try
            {
                _diskManager.WritePage(victimFrame.PageId, victimFrame.Data);
            }
            catch
            {
                // Запис не вдався: сторінка лишається брудною й знову доступна для витіснення
                _replacer.Unpin(victimPageId);
                throw;
            }
        }

        _pageTable.Remove(victimPageId);
        return victimFrame;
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

        FlushAllPages();
        _disposed = true;
    }
}
