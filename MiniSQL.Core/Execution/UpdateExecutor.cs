using MiniSQL.Core.Binding;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

public sealed class UpdateExecutor
{
    private readonly CatalogManager _catalog;

    public UpdateExecutor(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    /// <returns>Кількість оновлених рядків.</returns>
    public int Execute(BoundUpdateStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        var schema = statement.Table.Schema;
        var heap = _catalog.OpenTableHeap(statement.Table.Name);

        // Фаза 1 (Halloween problem): збираємо всі зміни ДО першого запису. Інакше рядок, перенесений
        // на нову сторінку в хвості, потрапив би під скан удруге й оновився б двічі.
        var pending = new List<(RecordId Rid, Tuple NewTuple)>();

        foreach (var (rid, tuple) in heap.Scan())
        {
            if (statement.WhereClause is not null &&
                !ExpressionEvaluator.EvaluatePredicate(statement.WhereClause, tuple.Values))
            {
                continue;
            }

            // Усі присвоєння обчислюються за СТАРИМИ значеннями рядка: SET a = b, b = a міняє їх місцями
            var values = tuple.Values.ToArray();
            foreach (var assignment in statement.Assignments)
            {
                values[assignment.ColumnIndex] = ExpressionEvaluator.Evaluate(assignment.Value, tuple.Values);
            }

            pending.Add((rid, RowValidator.Build(values, schema)));
        }

        // Фаза 2: застосовуємо зміни
        foreach (var (rid, newTuple) in pending)
        {
            heap.UpdateTuple(rid, newTuple);
        }

        return pending.Count;
    }
}
