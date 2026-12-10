namespace MiniSQL.Core.Storage;

/// <summary>
/// Те, що Binder знає про каталог. GetTable має кидати ExecutionException для невідомої таблиці:
/// Binder розраховує саме на це.
/// </summary>
public interface ITableCatalog
{
    bool TableExists(string tableName);
    TableMetadata GetTable(string tableName);
}
