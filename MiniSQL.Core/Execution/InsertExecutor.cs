using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

public sealed class InsertExecutor
{
    private readonly CatalogManager _catalog;

    public InsertExecutor(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    /// <returns>Кількість вставлених рядків.</returns>
    public int Execute(BoundInsertStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        var schema = statement.Table.Schema;
        var tuples = new List<Tuple>(statement.Rows.Count);

        // Фаза 1: обчислюємо й перевіряємо ВСІ рядки. Помилка в будь-якому з них не залишає часткового запису.
        foreach (var expressions in statement.Rows)
        {
            var values = new DataValue[expressions.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = ExpressionEvaluator.Evaluate(expressions[i]);
            }

            tuples.Add(RowValidator.Build(values, schema));
        }

        // Фаза 2: усі рядки йдуть через один TableHeap; підказка хвостової сторінки спільна для таблиці й живе в CatalogManager
        var heap = _catalog.OpenTableHeap(statement.Table.Name);
        foreach (var tuple in tuples)
        {
            heap.InsertTuple(tuple);
        }

        return tuples.Count;
    }
}
