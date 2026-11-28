using MiniSQL.Core.Binding;

namespace MiniSQL.Core.Execution;

/// <summary>
/// INNER JOIN методом вкладених циклів: для кожного рядка зовнішнього оператора
/// внутрішній оператор проходиться заново (Reset). Умова обчислюється над об'єднаним рядком
/// "зовнішній + внутрішній". Якщо умови немає (null), результат є декартовим добутком.
/// </summary>
public sealed class NestedLoopJoinOperator : IPhysicalOperator
{
    private readonly IPhysicalOperator _outer;
    private readonly IPhysicalOperator _inner;
    private readonly BoundExpression? _condition;

    private Tuple? _outerTuple;
    private bool _outerStarted;

    public NestedLoopJoinOperator(IPhysicalOperator outer, IPhysicalOperator inner, BoundExpression? condition)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(inner);

        _outer = outer;
        _inner = inner;
        _condition = condition;
    }

    public void Open()
    {
        _outer.Open();
        _inner.Open();
        _outerTuple = null;
        _outerStarted = false;
    }

    public Tuple? Next()
    {
        if (!_outerStarted)
        {
            _outerTuple = _outer.Next();
            _outerStarted = true;
        }

        while (_outerTuple is not null)
        {
            var innerTuple = _inner.Next();
            if (innerTuple is null)
            {
                _inner.Reset(); // Внутрішній цикл завершено: починаємо його заново для наступного зовнішнього рядка
                _outerTuple = _outer.Next();
                continue;
            }

            var merged = Tuple.Concat(_outerTuple, innerTuple);
            if (_condition is null || ExpressionEvaluator.EvaluatePredicate(_condition, merged.Values))
            {
                return merged;
            }
        }

        return null;
    }

    public void Close()
    {
        _outer.Close();
        _inner.Close();
    }

    public void Reset()
    {
        _outer.Reset();
        _inner.Reset();
        _outerTuple = null;
        _outerStarted = false;
    }
}
