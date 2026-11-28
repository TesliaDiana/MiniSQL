using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Tests.Fuzzing;

/// <summary>
/// IDiskManager у пам'яті: дає змогу підсунути BufferPoolManager та CatalogManager будь-які байти
/// без файлів на диску, тож фаззинг може робити тисячі ітерацій за мілісекунди.
/// </summary>
internal sealed class InMemoryDiskManager : IDiskManager
{
    private readonly List<byte[]> _pages = [];

    public uint PageCount => (uint)_pages.Count;

    public static InMemoryDiskManager FromPages(params byte[][] pages)
    {
        var disk = new InMemoryDiskManager();
        foreach (var page in pages)
        {
            if (page.Length != EngineConstants.PageSize)
            {
                throw new ArgumentException($"Each page must be exactly {EngineConstants.PageSize} bytes.", nameof(pages));
            }

            disk._pages.Add((byte[])page.Clone());
        }

        return disk;
    }

    public byte[] Snapshot(uint pageId) => (byte[])_pages[(int)pageId].Clone();

    public void ReadPage(uint pageId, Span<byte> destination)
    {
        if (pageId >= PageCount)
        {
            throw new StorageException($"Cannot read page {pageId}: only {PageCount} pages exist.");
        }

        _pages[(int)pageId].AsSpan().CopyTo(destination);
    }

    public void WritePage(uint pageId, ReadOnlySpan<byte> source)
    {
        while (_pages.Count <= pageId)
        {
            _pages.Add(new byte[EngineConstants.PageSize]);
        }

        source[..EngineConstants.PageSize].CopyTo(_pages[(int)pageId]);
    }

    public uint AllocatePage()
    {
        _pages.Add(new byte[EngineConstants.PageSize]);
        return (uint)(_pages.Count - 1);
    }

    public void Flush()
    {
    }

    public void Dispose()
    {
    }
}
