namespace MiniSQL.Core.Common;

public record ColumnDef(string Name, DataType Type, bool IsNullable = true)
{
    public string Name { get; init; } = !string.IsNullOrWhiteSpace(Name)
        ? Name.Trim()
        : throw new ArgumentException("Column name cannot be empty.", nameof(Name));
}
