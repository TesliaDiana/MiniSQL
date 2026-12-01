namespace MiniSQL.Core.Storage;

/// <summary>
/// Остання сторінка таблиці, на яку вдало вставляли рядок. Живе в каталозі й спільна для всіх
/// екземплярів TableHeap однієї таблиці, тож наступна інструкція не починає з першої сторінки.
/// </summary>
public sealed class TailHint
{
    public uint PageId { get; set; } = EngineConstants.InvalidPageId;
}
