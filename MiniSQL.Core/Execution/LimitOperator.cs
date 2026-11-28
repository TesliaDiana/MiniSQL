namespace MiniSQL.Core.Execution;

/// <summary>
/// OFFSET (спочатку пропускає рядки) та LIMIT (потім обмежує кількість).
/// Після досягнення ліміту дитину більше не опитує.
/// </summary>
public sealed class LimitOperator : IPhysicalOperator
{
    private readonly IPhysicalOperator _child;
    private readonly int? _limit;
    private readonly int _offset;

    private int _skipped;
    private int _returned;

    public LimitOperator(IPhysicalOperator child, int? limit, int? offset)
    {
        ArgumentNullException.ThrowIfNull(child);

        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "LIMIT cannot be negative.");
        }

        if (offset is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "OFFSET cannot be negative.");
        }

        _child = child;
        _limit = limit;
        _offset = offset ?? 0;
    }

    public void Open()
    {
        _child.Open();
        _skipped = 0;
        _returned = 0;
    }

    public Tuple? Next()
    {
        if (_limit.HasValue && _returned >= _limit.Value)
        {
            return null;
        }

        while (_skipped < _offset)
        {
            if (_child.Next() is null)
            {
                return null;
            }

            _skipped++;
        }

        var row = _child.Next();
        if (row is null)
        {
            return null;
        }

        _returned++;
        return row;
    }

    public void Close() => _child.Close();

    public void Reset()
    {
        _child.Reset();
        _skipped = 0;
        _returned = 0;
    }
}
