using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Tests.Binding;

internal sealed class FakeCatalog : ITableCatalog
{
    private readonly Dictionary<string, TableMetadata> _tables = new(StringComparer.OrdinalIgnoreCase);
    private uint _nextPage = 1;

    public void Add(string name, Schema schema) => _tables[name] = new TableMetadata(name, _nextPage++, schema);

    public bool TableExists(string tableName) => _tables.ContainsKey(tableName);

    public TableMetadata GetTable(string tableName) =>
        _tables.TryGetValue(tableName, out var table)
            ? table
            : throw new ExecutionException($"Table '{tableName}' does not exist.");
}
