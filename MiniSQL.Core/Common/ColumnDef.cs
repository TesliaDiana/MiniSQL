namespace MiniSQL.Core.Common;

public record ColumnDef
{
    private readonly string _name = null!;

    // Імена параметрів збігаються з іменами властивостей: на них спираються виклики на кшталт IsNullable: false
    public ColumnDef(string Name, DataType Type, bool IsNullable = true)
    {
        this.Name = Name;
        this.Type = Type;
        this.IsNullable = IsNullable;
    }

    public string Name
    {
        get => _name;
        init => _name = !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw new ArgumentException("Column name cannot be empty.", nameof(Name));
    }

    public DataType Type { get; init; }

    public bool IsNullable { get; init; }

    public void Deconstruct(out string Name, out DataType Type, out bool IsNullable)
    {
        Name = this.Name;
        Type = this.Type;
        IsNullable = this.IsNullable;
    }
}
