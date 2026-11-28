using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Послідовно читає всі живі рядки таблиці. TableHeap.Scan() відпінює сторінку до кожного yield,
/// тому оператор не блокує буферний пул, навіть коли відкрито кілька сканів одночасно (JOIN).
/// </summary>
public sealed class SeqScanOperator : IPhysicalOperator
{
    private readonly TableHeap _heap;
    private IEnumerator<(RecordId Rid, Tuple Tuple)>? _enumerator;

    public SeqScanOperator(TableHeap heap)
    {
        ArgumentNullException.ThrowIfNull(heap);
        _heap = heap;
    }

    public void Open()
    {
        _enumerator?.Dispose();
        _enumerator = _heap.Scan().GetEnumerator();
    }

    public Tuple? Next()
    {
        if (_enumerator is null)
        {
            throw new ExecutionException("SeqScanOperator is not open. Call Open() first.");
        }

        return _enumerator.MoveNext() ? _enumerator.Current.Tuple : null;
    }

    public void Close()
    {
        _enumerator?.Dispose();
        _enumerator = null;
    }

    public void Reset()
    {
        Close();
        Open();
    }
}
