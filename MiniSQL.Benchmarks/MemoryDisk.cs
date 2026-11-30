using MiniSQL.Core;
using MiniSQL.Core.Storage;

namespace MiniSQL.Benchmarks;

internal sealed class MemoryDisk : IDiskManager
{
    private readonly List<byte[]> _pages = new();

    public uint PageCount => (uint)_pages.Count;

    public void ReadPage(uint pageId, Span<byte> destination) =>
        _pages[(int)pageId].AsSpan().CopyTo(destination);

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
