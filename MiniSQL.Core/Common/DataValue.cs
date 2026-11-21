using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Common;

public readonly struct DataValue : IEquatable<DataValue>, IComparable<DataValue>
{
    private readonly int _intValue;
    private readonly string? _stringValue;

    public DataType? Type { get; }
    public bool IsNull => Type is null;

    private DataValue(DataType type, int intValue, string? stringValue)
    {
        Type = type;
        _intValue = intValue;
        _stringValue = stringValue;
    }

    public static DataValue Null => default;

    public static DataValue FromInt32(int value) => new(DataType.Int32, value, null);

    public static DataValue FromString(string? value) =>
        value is null ? Null : new(DataType.String, 0, value);

    public static implicit operator DataValue(int value) => FromInt32(value);
    public static implicit operator DataValue(string? value) => FromString(value);

    public int AsInt32 => Type == DataType.Int32
        ? _intValue
        : throw new ExecutionException($"Expected Int32 value, but got {Type?.ToString() ?? "NULL"}.");

    public string AsString => Type == DataType.String
        ? _stringValue!
        : throw new ExecutionException($"Expected String value, but got {Type?.ToString() ?? "NULL"}.");

    public bool Equals(DataValue other)
    {
        if (Type != other.Type)
        {
            return false;
        }

        return Type switch
        {
            null => true,
            DataType.Int32 => _intValue == other._intValue,
            DataType.String => string.Equals(_stringValue, other._stringValue, StringComparison.Ordinal),
            _ => false
        };
    }

    public override bool Equals(object? obj) => obj is DataValue other && Equals(other);

    public override int GetHashCode() => Type switch
    {
        null => 0,
        DataType.Int32 => HashCode.Combine(DataType.Int32, _intValue),
        DataType.String => HashCode.Combine(DataType.String, _stringValue),
        _ => 0
    };

    public int CompareTo(DataValue other)
    {
        if (IsNull && other.IsNull) return 0;
        if (IsNull) return -1; // NULLS FIRST (узгоджено зі стандартною поведінкою SQLite)
        if (other.IsNull) return 1;

        if (Type != other.Type)
        {
            throw new ExecutionException($"Cannot compare values of types {Type} and {other.Type}.");
        }

        return Type switch
        {
            DataType.Int32 => _intValue.CompareTo(other._intValue),
            DataType.String => string.CompareOrdinal(_stringValue, other._stringValue),
            _ => throw new ExecutionException($"Unsupported data type: {Type}.")
        };
    }

    public static bool operator ==(DataValue left, DataValue right) => left.Equals(right);
    public static bool operator !=(DataValue left, DataValue right) => !left.Equals(right);

    public override string ToString() => Type switch
    {
        null => "NULL",
        DataType.Int32 => _intValue.ToString(),
        DataType.String => $"'{_stringValue}'",
        _ => "UNKNOWN"
    };
}
