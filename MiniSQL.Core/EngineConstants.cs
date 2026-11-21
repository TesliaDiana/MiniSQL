namespace MiniSQL.Core;

public static class EngineConstants
{
    public const string MagicSignature = "MSQL";
    public const int PageSize = 4096;
    public const uint InvalidPageId = uint.MaxValue; // 0xFFFFFFFF
}
