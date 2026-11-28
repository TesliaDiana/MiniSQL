using MiniSQL.Core.Execution;

namespace MiniSQL.Tests.Execution;

internal sealed class ListOperator : IPhysicalOperator
{
    private readonly IReadOnlyList<Tuple> _rows;
    private int _position;

    public ListOperator(IReadOnlyList<Tuple> rows)
    {
        _rows = rows;
    }

    public int OpenCount { get; private set; }
    public int CloseCount { get; private set; }
    public int ResetCount { get; private set; }
    public int NextCalls { get; private set; }

    public void Open()
    {
        OpenCount++;
        _position = 0;
    }

    public Tuple? Next()
    {
        NextCalls++;
        return _position < _rows.Count ? _rows[_position++] : null;
    }

    public void Close() => CloseCount++;

    public void Reset()
    {
        ResetCount++;
        _position = 0;
    }
}
