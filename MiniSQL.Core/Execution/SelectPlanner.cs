using MiniSQL.Core.Binding;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Перетворює типізований SELECT (BoundSelectStatement) на дерево Volcano-операторів:
/// SeqScan -> NestedLoopJoin (лівобічне дерево) -> Filter -> Sort -> Limit -> Projection.
/// Сортування та WHERE працюють над повним об'єднаним рядком (індекси колонок задає Binder),
/// а проєкція виконується останньою й формує вихідні колонки.
/// </summary>
public sealed class SelectPlanner
{
    private readonly CatalogManager _catalog;

    public SelectPlanner(CatalogManager catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public IPhysicalOperator Build(BoundSelectStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        IPhysicalOperator plan = new SeqScanOperator(_catalog.OpenTableHeap(statement.Table.Name));

        // A JOIN B JOIN C  =>  (A ⋈ B) ⋈ C
        foreach (var join in statement.Joins)
        {
            var inner = new SeqScanOperator(_catalog.OpenTableHeap(join.Table.Name));
            plan = new NestedLoopJoinOperator(plan, inner, join.Condition);
        }

        if (statement.WhereClause is not null)
        {
            plan = new FilterOperator(plan, statement.WhereClause);
        }

        if (statement.OrderBy.Count > 0)
        {
            plan = new SortOperator(plan, statement.OrderBy);
        }

        if (statement.Limit.HasValue || statement.Offset.HasValue)
        {
            plan = new LimitOperator(plan, statement.Limit, statement.Offset);
        }

        var outputExpressions = statement.Columns.Select(c => c.Expression).ToList();
        return new ProjectionOperator(plan, outputExpressions);
    }
}
