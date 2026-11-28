using MiniSQL.Core.Binding;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Пропускає лише рядки, для яких предикат дорівнює TRUE (FALSE і NULL відкидаються).
/// </summary>
public sealed class FilterOperator : IPhysicalOperator
{
    private readonly IPhysicalOperator _child;
    private readonly BoundExpression _predicate;

    public FilterOperator(IPhysicalOperator child, BoundExpression predicate)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(predicate);

        _child = child;
        _predicate = predicate;
    }

    public void Open() => _child.Open();

    public Tuple? Next()
    {
        Tuple? row;
        while ((row = _child.Next()) is not null)
        {
            if (ExpressionEvaluator.EvaluatePredicate(_predicate, row.Values))
            {
                return row;
            }
        }

        return null;
    }

    public void Close() => _child.Close();

    public void Reset() => _child.Reset();
}
