namespace MiniSQL.Core.Common;

public sealed class Tuple : IEquatable<Tuple>
{
    private readonly DataValue[] _values;

    public IReadOnlyList<DataValue> Values => _values;
    public int Length => _values.Length;
    public DataValue this[int index] => _values[index];
    internal byte[] NullBitmap { get; }

    public Tuple(IEnumerable<DataValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = values.ToArray();
        NullBitmap = Common.NullBitmap.FromValues(_values);
    }

    public Tuple(DataValue[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = (DataValue[])values.Clone();
        NullBitmap = Common.NullBitmap.FromValues(_values);
    }

    public bool IsNull(int index) => _values[index].IsNull;

    internal Tuple Project(IReadOnlyList<int> columnIndices)
    {
        var projected = new DataValue[columnIndices.Count];
        for (int i = 0; i < columnIndices.Count; i++)
        {
            projected[i] = _values[columnIndices[i]];
        }

        return new Tuple(projected);
    }

    public static Tuple Concat(Tuple left, Tuple right)
    {
        var combined = new DataValue[left._values.Length + right._values.Length];
        Array.Copy(left._values, 0, combined, 0, left._values.Length);
        Array.Copy(right._values, 0, combined, left._values.Length, right._values.Length);
        return new Tuple(combined);
    }

    public bool Equals(Tuple? other)
    {
        if (other is null || _values.Length != other._values.Length)
        {
            return false;
        }

        return _values.AsSpan().SequenceEqual(other._values);
    }

    public override bool Equals(object? obj) => obj is Tuple other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var val in _values)
        {
            hash.Add(val);
        }
        return hash.ToHashCode();
    }

    public override string ToString() => $"({string.Join(", ", _values)})";
}
