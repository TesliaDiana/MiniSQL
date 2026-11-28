using MiniSQL.Core.Binding;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

public sealed class DeleteExecutor
{
    private readonly CatalogManager _catalog;

    public DeleteExecutor(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    /// <returns>Кількість видалених рядків.</returns>
    public int Execute(BoundDeleteStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        var heap = _catalog.OpenTableHeap(statement.Table.Name);

        // Спочатку збираємо RID, потім видаляємо: скан не змінюється під час проходу
        var toDelete = new List<RecordId>();
        foreach (var (rid, tuple) in heap.Scan())
        {
            if (statement.WhereClause is null ||
                ExpressionEvaluator.EvaluatePredicate(statement.WhereClause, tuple.Values))
            {
                toDelete.Add(rid);
            }
        }

        int deleted = 0;
        foreach (var rid in toDelete)
        {
            if (heap.DeleteTuple(rid))
            {
                deleted++;
            }
        }

        return deleted;
    }
}
