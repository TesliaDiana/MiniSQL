using MiniSQL.Core.Binding;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

public sealed class CreateTableExecutor
{
    private readonly CatalogManager _catalog;

    public CreateTableExecutor(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public void Execute(BoundCreateTableStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        _catalog.CreateTable(statement.TableName, statement.Schema);
    }
}
