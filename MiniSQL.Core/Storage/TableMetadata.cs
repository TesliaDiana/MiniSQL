using MiniSQL.Core.Common;

namespace MiniSQL.Core.Storage;

public sealed record TableMetadata(string Name, uint FirstPageId, Schema Schema);
