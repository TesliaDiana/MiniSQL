using System.Runtime.ExceptionServices;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Execution;

/// <summary>
/// ORDER BY: при першому Next() вичитує всі рядки дитини, сортує їх стабільно
/// (NULL вважається найменшим значенням: першим у ASC, останнім у DESC, як у SQLite).
/// </summary>
public sealed class SortOperator : IPhysicalOperator
{
    private sealed record SortEntry(Tuple Row, DataValue[] Keys, int Sequence);

    private readonly IPhysicalOperator _child;
    private readonly IReadOnlyList<BoundOrderByItem> _orderBy;

    private List<Tuple>? _sorted;
    private int _position;

    public SortOperator(IPhysicalOperator child, IReadOnlyList<BoundOrderByItem> orderBy)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(orderBy);

        _child = child;
        _orderBy = orderBy;
    }

    public void Open()
    {
        _child.Open();
        _sorted = null;
        _position = 0;
    }

    public Tuple? Next()
    {
        _sorted ??= MaterializeAndSort();
        return _position < _sorted.Count ? _sorted[_position++] : null;
    }

    public void Close()
    {
        _child.Close();
        _sorted = null;
        _position = 0;
    }

    public void Reset()
    {
        _child.Reset();
        _sorted = null;
        _position = 0;
    }

    private List<Tuple> MaterializeAndSort()
    {
        var entries = new List<SortEntry>();
        int sequence = 0;

        Tuple? row;
        while ((row = _child.Next()) is not null)
        {
            var keys = new DataValue[_orderBy.Count];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = ExpressionEvaluator.Evaluate(_orderBy[i].Expression, row.Values);
            }

            entries.Add(new SortEntry(row, keys, sequence++));
        }

        try
        {
            entries.Sort(CompareEntries);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is MiniSqlException inner)
        {
            // List.Sort загортає винятки компаратора: повертаємо типізовану помилку рушія
            ExceptionDispatchInfo.Capture(inner).Throw();
        }

        return entries.Select(e => e.Row).ToList();
    }

    private int CompareEntries(SortEntry a, SortEntry b)
    {
        for (int i = 0; i < _orderBy.Count; i++)
        {
            int cmp = a.Keys[i].CompareTo(b.Keys[i]);
            if (cmp != 0)
            {
                return _orderBy[i].IsDescending ? -cmp : cmp;
            }
        }

        // List.Sort нестабільний, тому рівні ключі впорядковуємо за вихідною позицією
        return a.Sequence.CompareTo(b.Sequence);
    }
}
