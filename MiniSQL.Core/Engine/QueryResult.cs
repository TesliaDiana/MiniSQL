using MiniSQL.Core.Common;
using System.Diagnostics.CodeAnalysis;

namespace MiniSQL.Core.Engine;

/// <summary>
/// Результат виконання однієї SQL-інструкції: для SELECT це схема й рядки,
/// для CREATE/DROP/INSERT/UPDATE/DELETE це кількість зачеплених рядків і повідомлення.
/// </summary>
public sealed class QueryResult
{
    private QueryResult(Schema? schema, IReadOnlyList<Tuple> rows, int rowsAffected, string message)
    {
        Schema = schema;
        Rows = rows;
        RowsAffected = rowsAffected;
        Message = message;
    }

    /// <summary>Схема результату. Для не-SELECT інструкцій дорівнює null.</summary>
    public Schema? Schema { get; }

    public IReadOnlyList<Tuple> Rows { get; }

    /// <summary>Кількість вставлених/оновлених/видалених рядків (0 для SELECT та DDL).</summary>
    public int RowsAffected { get; }

    public string Message { get; }

    [MemberNotNullWhen(true, nameof(Schema))]
    public bool IsQuery => Schema is not null;

    public static QueryResult ForQuery(Schema schema, IReadOnlyList<Tuple> rows)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(rows);

        return new QueryResult(schema, rows, 0, $"{rows.Count} row(s) returned.");
    }

    public static QueryResult ForCommand(int rowsAffected, string message)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowsAffected);
        return new QueryResult(null, Array.Empty<Tuple>(), rowsAffected, message);
    }
}
