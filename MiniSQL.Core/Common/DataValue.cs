using System.Globalization;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Common;

public readonly struct DataValue : IEquatable<DataValue>, IComparable<DataValue>
{
    private readonly int _intValue;
    private readonly double _doubleValue;
    private readonly bool _boolValue;
    private readonly string? _stringValue;

    public DataType? Type { get; }
    public bool IsNull => Type is null;

    private DataValue(DataType type, int intValue, double doubleValue, bool boolValue, string? stringValue)
    {
        Type = type;
        _intValue = intValue;
        _doubleValue = doubleValue;
        _boolValue = boolValue;
        _stringValue = stringValue;
    }

    public static DataValue Null => default;

    public static DataValue FromInt32(int value) => new(DataType.Int32, value, 0d, false, null);

    public static DataValue FromString(string? value) =>
        value is null ? Null : new(DataType.String, 0, 0d, false, value);

    public static DataValue FromBoolean(bool value) => new(DataType.Boolean, 0, 0d, value, null);

    public static DataValue FromDouble(double value) => new(DataType.Double, 0, value, false, null);

    public static implicit operator DataValue(int value) => FromInt32(value);
    public static implicit operator DataValue(string? value) => FromString(value);
    public static implicit operator DataValue(bool value) => FromBoolean(value);
    public static implicit operator DataValue(double value) => FromDouble(value);

    public int AsInt32 => Type == DataType.Int32
        ? _intValue
        : throw new ExecutionException($"Expected Int32 value, but got {Type?.ToString() ?? "NULL"}.");

    public string AsString => Type == DataType.String
        ? _stringValue!
        : throw new ExecutionException($"Expected String value, but got {Type?.ToString() ?? "NULL"}.");

    public bool AsBoolean => Type == DataType.Boolean
        ? _boolValue
        : throw new ExecutionException($"Expected Boolean value, but got {Type?.ToString() ?? "NULL"}.");

    public double AsDouble => Type == DataType.Double
        ? _doubleValue
        : throw new ExecutionException($"Expected Double value, but got {Type?.ToString() ?? "NULL"}.");

    /// <summary>
    /// Рівність за типом і значенням: тексти порівнюються порядково (Ordinal), NaN дорівнює NaN.
    /// Узгоджена з <see cref="CompareTo"/>: рівні значення дають 0.
    /// </summary>
    public bool Equals(DataValue other)
    {
        if (Type != other.Type)
        {
            return false;
        }

        if (Type is not { } type)
        {
            return true; // обидва NULL
        }

        return type switch
        {
            DataType.Int32 => _intValue == other._intValue,
            DataType.String => string.Equals(_stringValue, other._stringValue, StringComparison.Ordinal),
            DataType.Boolean => _boolValue == other._boolValue,
            DataType.Double => _doubleValue.Equals(other._doubleValue)
        };
    }

    public override bool Equals(object? obj) => obj is DataValue other && Equals(other);

    public override int GetHashCode()
    {
        if (Type is not { } type)
        {
            return 0;
        }

        return type switch
        {
            DataType.Int32 => HashCode.Combine(DataType.Int32, _intValue),
            DataType.String => HashCode.Combine(DataType.String, _stringValue),
            DataType.Boolean => HashCode.Combine(DataType.Boolean, _boolValue),
            DataType.Double => HashCode.Combine(DataType.Double, _doubleValue)
        };
    }
    
    /// <summary>
    /// Порядок значень: NULL найменший (перший при ASC); числа числово; тексти за кодовими точками Unicode,
    /// а не за одиницями UTF-16 (як у SQLite). Значення різних типів порівнювати не можна.
    /// </summary>
    public int CompareTo(DataValue other)
    {
        if (Type is not { } type)
        {
            return other.IsNull ? 0 : -1; // NULLS FIRST (узгоджено зі стандартною поведінкою SQLite)
        }

        if (other.IsNull) return 1;

        if (type != other.Type)
        {
            throw new ExecutionException($"Cannot compare values of types {Type} and {other.Type}.");
        }

        return type switch
        {
            DataType.Int32 => _intValue.CompareTo(other._intValue),
            DataType.String => CompareCodePoints(_stringValue!, other._stringValue!),
            DataType.Boolean => _boolValue.CompareTo(other._boolValue),
            DataType.Double => _doubleValue.CompareTo(other._doubleValue)
        };
    }

    // Порядок кодових точок Unicode (як у SQLite для UTF-8). UTF-16 дає інший порядок для символів
    // вище U+FFFF відносно U+E000..U+FFFF: сурогат завжди більший за будь-який небесурогатний символ.
    private static int CompareCodePoints(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            char x = a[i];
            char y = b[i];
            if (x == y)
            {
                continue;
            }

            bool xIsSurrogate = char.IsSurrogate(x);
            bool yIsSurrogate = char.IsSurrogate(y);
            if (xIsSurrogate != yIsSurrogate)
            {
                return xIsSurrogate ? 1 : -1;
            }

            return x.CompareTo(y);
        }

        return a.Length.CompareTo(b.Length);
    }

    public static bool operator ==(DataValue left, DataValue right) => left.Equals(right);
    public static bool operator !=(DataValue left, DataValue right) => !left.Equals(right);
  
    public override string ToString()
    {
        if (Type is not { } type)
        {
            return "NULL";
        }

        return type switch
        {
            DataType.Int32 => _intValue.ToString(CultureInfo.InvariantCulture),
            DataType.String => $"'{_stringValue}'",
            DataType.Boolean => _boolValue ? "TRUE" : "FALSE",
            DataType.Double => _doubleValue.ToString(CultureInfo.InvariantCulture)
        };
    }
}
