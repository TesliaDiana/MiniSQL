namespace MiniSQL.Core.Storage;

public sealed class BufferFrame
{
    public uint PageId { get; internal set; } = EngineConstants.InvalidPageId;
    public int PinCount { get; internal set; }
    public bool IsDirty { get; internal set; }
    public byte[] Data { get; } = new byte[EngineConstants.PageSize];

    internal void Reset(uint pageId)
    {
        PageId = pageId;
        PinCount = 0;
        IsDirty = false;
        Array.Clear(Data);
    }
}
