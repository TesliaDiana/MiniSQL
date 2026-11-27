using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Common;

public sealed class Schema : IEquatable<Schema>
{
    private readonly ColumnDef[] _columns;
    private readonly Dictionary<string, int> _nameToIndex;

    public IReadOnlyList<ColumnDef> Columns => _columns;
    public int Count => _columns.Length;
    public ColumnDef this[int index] => _columns[index];

    public Schema(IEnumerable<ColumnDef> columns)
        : this(columns, allowDuplicateNames: false)
    {
    }

    private Schema(IEnumerable<ColumnDef> columns, bool allowDuplicateNames)
    {
        ArgumentNullException.ThrowIfNull(columns);

        _columns = columns.ToArray();
        _nameToIndex = new Dictionary<string, int>(_columns.Length, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < _columns.Length; i++)
        {
            if (!_nameToIndex.TryAdd(_columns[i].Name, i) && !allowDuplicateNames)
            {
                throw new ExecutionException($"Duplicate column name '{_columns[i].Name}' in schema.");
            }
        }
    }

    public static Schema CreateResultSchema(IEnumerable<ColumnDef> columns) =>
        new(columns, allowDuplicateNames: true);

    public bool TryGetColumnIndex(string columnName, out int index)
    {
        if (_nameToIndex.TryGetValue(columnName, out index))
        {
            return true;
        }

        // Якщо ім'я не кваліфіковане (наприклад, "id"), шукаємо "table.id" після JOIN
        if (!columnName.Contains('.'))
        {
            string suffix = "." + columnName;
            int foundIndex = -1;

            for (int i = 0; i < _columns.Length; i++)
            {
                if (_columns[i].Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    if (foundIndex != -1)
                    {
                        throw new ExecutionException($"Ambiguous column reference '{columnName}'.");
                    }

                    foundIndex = i;
                }
            }

            if (foundIndex != -1)
            {
                index = foundIndex;
                return true;
            }
        }

        index = -1;
        return false;
    }

    public int GetColumnIndex(string columnName)
    {
        if (TryGetColumnIndex(columnName, out int index))
        {
            return index;
        }

        throw new ExecutionException($"Column '{columnName}' does not exist in schema.");
    }

    public Schema WithTablePrefix(string tableName)
    {
        var prefixed = _columns.Select(c =>
            c.Name.Contains('.') ? c : c with { Name = $"{tableName}.{c.Name}" });

        return new Schema(prefixed);
    }

    public Schema Combine(Schema other)
    {
        return new Schema(_columns.Concat(other._columns));
    }

    public bool Equals(Schema? other)
    {
        if (other is null || _columns.Length != other._columns.Length)
        {
            return false;
        }

        for (int i = 0; i < _columns.Length; i++)
        {
            if (!string.Equals(_columns[i].Name, other._columns[i].Name, StringComparison.OrdinalIgnoreCase) ||
                _columns[i].Type != other._columns[i].Type ||
                _columns[i].IsNullable != other._columns[i].IsNullable)
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is Schema other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var col in _columns)
        {
            hash.Add(col.Name, StringComparer.OrdinalIgnoreCase);
            hash.Add(col.Type);
            hash.Add(col.IsNullable);
        }
        return hash.ToHashCode();
    }
}
