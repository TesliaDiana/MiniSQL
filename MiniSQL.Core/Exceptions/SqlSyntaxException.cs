namespace MiniSQL.Core.Exceptions;

/// <summary>
/// Помилка лексичного або синтаксичного аналізу SQL-запиту з точними координатами в тексті.
/// </summary>
public sealed class SqlSyntaxException : Exception
{
    public int Line { get; }
    public int Column { get; }

    public SqlSyntaxException(string message, int line, int column)
        : base($"{message} (at line {line}, column {column})")
    {
        Line = line;
        Column = column;
    }
}
