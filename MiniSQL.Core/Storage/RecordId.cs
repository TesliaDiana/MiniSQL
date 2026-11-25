namespace MiniSQL.Core.Storage;

/// <summary>
/// Фізична адреса рядка (RID) у файлі БД: номер сторінки та індекс слота в її каталозі.
/// </summary>
public readonly record struct RecordId(uint PageId, ushort SlotId)
{
    public override string ToString() => $"({PageId}:{SlotId})";
}
