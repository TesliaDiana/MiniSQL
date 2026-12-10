namespace MiniSQL.Core.Storage;

public sealed class BufferFrame
{
    internal uint PageId { get; set; } = EngineConstants.InvalidPageId;
    internal int PinCount { get; set; }
    internal bool IsDirty { get; set; }
    public byte[] Data { get; } = new byte[EngineConstants.PageSize];

    internal void Reset(uint pageId)
    {
        PageId = pageId;
        PinCount = 0;
        IsDirty = false;
        Array.Clear(Data);
    }
}
