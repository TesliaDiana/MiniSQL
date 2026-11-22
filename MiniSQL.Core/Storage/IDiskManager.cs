namespace MiniSQL.Core.Storage;

public interface IDiskManager : IDisposable
{
    uint PageCount { get; }
    void ReadPage(uint pageId, Span<byte> destination);
    void WritePage(uint pageId, ReadOnlySpan<byte> source);
    uint AllocatePage();
    void Flush();
}
