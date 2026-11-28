using MiniSQL.Core.Binding;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Видаляє таблицю з каталогу. Сторінки даних не повертаються в пул вільних (free list немає),
/// тож файл не зменшується.
/// </summary>
public sealed class DropTableExecutor
{
    private readonly CatalogManager _catalog;

    public DropTableExecutor(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public void Execute(BoundDropTableStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        _catalog.DropTable(statement.TableName);
    }
}
