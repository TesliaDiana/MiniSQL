using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;

namespace MiniSQL.Core.Execution;

/// <summary>
/// INNER JOIN методом вкладених циклів: для кожного рядка зовнішнього оператора
/// внутрішній оператор проходиться заново (Reset). Умова обчислюється над "вікном" на два рядки
/// (без створення Tuple), а об'єднаний кортеж "зовнішній + внутрішній" будується лише при збігу.
/// Якщо умови немає (null), результат є декартовим добутком.
/// </summary>
public sealed class NestedLoopJoinOperator : IPhysicalOperator
{
    private readonly IPhysicalOperator _outer;
    private readonly IPhysicalOperator _inner;
    private readonly BoundExpression? _condition;
    private readonly JoinedRow _joinedRow = new();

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

            if (_condition is null)
            {
                return Tuple.Concat(_outerTuple, innerTuple);
            }

            _joinedRow.Set(_outerTuple.Values, innerTuple.Values);
            if (ExpressionEvaluator.EvaluatePredicate(_condition, _joinedRow))
            {
                return Tuple.Concat(_outerTuple, innerTuple);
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

    /// <summary>Об'єднаний рядок "ліва частина + права частина" без копіювання значень.</summary>
    private sealed class JoinedRow : IReadOnlyList<DataValue>
    {
        private IReadOnlyList<DataValue> _left = Array.Empty<DataValue>();
        private IReadOnlyList<DataValue> _right = Array.Empty<DataValue>();

        public void Set(IReadOnlyList<DataValue> left, IReadOnlyList<DataValue> right)
        {
            _left = left;
            _right = right;
        }

        public int Count => _left.Count + _right.Count;

        public DataValue this[int index] =>
            index < _left.Count ? _left[index] : _right[index - _left.Count];

        public IEnumerator<DataValue> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
            {
                yield return this[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
