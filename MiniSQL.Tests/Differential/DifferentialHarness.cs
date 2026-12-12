using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Tests.Differential;

/// <summary>
/// Один крок сценарію. IsTotallyOrdered = true означає, що SELECT має повний порядок (ORDER BY з унікальним id)
/// і результати порівнюються рядок за рядком; інакше вони порівнюються як мультимножини.
/// </summary>
internal sealed record Stmt(string Sql, bool IsTotallyOrdered = false)
{
    public const string ReopenSql = "-- reopen engine";

    public bool IsQuery => Sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Службова інструкція: закрити й заново відкрити файл MiniSQL (SQLite лишається як є).</summary>
    public bool IsReopen => Sql == ReopenSql;

    public const string RecreateUSql = "-- drop and recreate u";

    public bool IsRecreateU => Sql == RecreateUSql;
}

/// <summary>Результат виконання інструкції одним рушієм, приведений до спільного вигляду.</summary>
internal sealed class Outcome
{
    public string? Error { get; init; }
    public bool Crashed { get; init; }
    public List<object?[]>? Rows { get; init; }
    public int Affected { get; init; }
    public bool Failed => Error is not null;
}

/// <summary>
/// Виконує ті самі SQL-інструкції в MiniSQL та в SQLite (in-memory) і порівнює результати.
/// Значення приводяться до спільних типів: long, double, string, null (Boolean це 0/1, як у SQLite).
/// </summary>
internal sealed class DifferentialHarness : IDisposable
{
    /// <summary>Розмір файлу MiniSQL у сторінках (після Flush).</summary>
    public int MiniSqlPageCount
    {
        get
        {
            _mini.Flush();
            return (int)(new FileInfo(_dbPath).Length / EngineConstants.PageSize);
        }
    }

    public static readonly string[] MiniSqlDdl =
    [
        "CREATE TABLE t (id INT NOT NULL, a INT, b INT, price DOUBLE, flag BOOL, name TEXT)",
        "CREATE TABLE u (id INT NOT NULL, a INT, price DOUBLE, tag TEXT)"
    ];

    public static readonly string[] SqliteDdl =
    [
        "CREATE TABLE t (id INTEGER NOT NULL, a INTEGER, b INTEGER, price REAL, flag INTEGER, name TEXT)",
        "CREATE TABLE u (id INTEGER NOT NULL, a INTEGER, price REAL, tag TEXT)"
    ];

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_diff_{Guid.NewGuid():N}.db");

    private const int PoolSize = 4; // малий пул: часті витіснення сторінок і переходи між сторінками в UPDATE

    private DatabaseEngine _mini;
    private readonly SqliteConnection _sqlite;

    public DifferentialHarness()
    {
        _mini = DatabaseEngine.Open(_dbPath, PoolSize);
        _sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        _sqlite.Open();

        foreach (string ddl in MiniSqlDdl)
        {
            _mini.Query(ddl);
        }

        foreach (string ddl in SqliteDdl)
        {
            using var command = _sqlite.CreateCommand();
            command.CommandText = ddl;
            command.ExecuteNonQuery();
        }
    }

    /// <returns>null, якщо рушії поводяться однаково; інакше опис розбіжності.</returns>
    public string? Execute(Stmt stmt)
    {
        if (stmt.IsReopen)
        {
            _mini.Dispose();
            _mini = DatabaseEngine.Open(_dbPath, PoolSize);
            return CompareTables();
        }

        if (stmt.IsRecreateU)
        {
            return RecreateU();
        }

        string? problem = Compare(stmt, RunMini(stmt), RunSqlite(stmt));
        if (problem is not null)
        {
            return problem;
        }

        // Після кожної зміни порівнюємо повний вміст обох таблиць
        return stmt.IsQuery ? null : CompareTables();
    }

    private string? CompareTables()
    {
        foreach (string table in new[] { "t", "u" })
        {
            var check = new Stmt($"SELECT * FROM {table}");
            var mini = RunMini(check);
            var sqlite = RunSqlite(check);

            if (mini.Failed && sqlite.Failed)
            {
                continue; // інструкція вище відхилена обома: таблиці не змінювалися
            }

            string? problem = Compare(check, mini, sqlite);
            if (problem is not null)
            {
                return $"Table '{table}' differs after the statement.\n{problem}";
            }
        }

        return null;
    }

    public static string? Compare(Stmt stmt, Outcome mini, Outcome sqlite)
    {
        if (mini.Crashed)
        {
            return $"MiniSQL crashed: {mini.Error}";
        }

        if (mini.Failed != sqlite.Failed)
        {
            return "Only one engine rejected the statement.\n" +
                   $"  MiniSQL: {mini.Error ?? "OK"}\n" +
                   $"  SQLite:  {sqlite.Error ?? "OK"}";
        }

        if (mini.Failed)
        {
            return null; // обидва відхилили інструкцію
        }

        if (!stmt.IsQuery)
        {
            return mini.Affected == sqlite.Affected
                ? null
                : $"Affected rows differ: MiniSQL {mini.Affected}, SQLite {sqlite.Affected}.";
        }

        var left = mini.Rows!;
        var right = sqlite.Rows!;

        if (!stmt.IsTotallyOrdered)
        {
            left = Sorted(left);
            right = Sorted(right);
        }

        if (left.Count != right.Count)
        {
            return $"Row counts differ: MiniSQL {left.Count}, SQLite {right.Count}.\n{Describe(left, right)}";
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!RowEquals(left[i], right[i]))
            {
                return $"Row {i} differs.\n  MiniSQL: {FormatRow(left[i])}\n  SQLite:  {FormatRow(right[i])}\n" +
                       Describe(left, right);
            }
        }

        return null;
    }

    private Outcome RunMini(Stmt stmt)
    {
        try
        {
            var result = _mini.Query(stmt.Sql);
            if (!result.IsQuery)
            {
                return new Outcome { Affected = result.RowsAffected };
            }

            var rows = result.Rows
                .Select(row => Enumerable.Range(0, row.Length).Select(i => NormalizeMini(row[i])).ToArray())
                .ToList();

            return new Outcome { Rows = rows };
        }
        catch (MiniSqlException ex)
        {
            return new Outcome { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
        catch (Exception ex)
        {
            return new Outcome { Error = $"{ex.GetType().Name}: {ex.Message}", Crashed = true };
        }
    }

    private Outcome RunSqlite(Stmt stmt)
    {
        try
        {
            using var command = _sqlite.CreateCommand();
            command.CommandText = stmt.Sql;

            if (!stmt.IsQuery)
            {
                return new Outcome { Affected = command.ExecuteNonQuery() };
            }

            var rows = new List<object?[]>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = new object?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(row);
            }

            return new Outcome { Rows = rows };
        }
        catch (SqliteException ex)
        {
            return new Outcome { Error = $"SqliteException: {ex.Message}" };
        }
    }

    private static object? NormalizeMini(DataValue value) => value.Type switch
    {
        null => null,
        DataType.Int32 => (long)value.AsInt32,
        DataType.Double => value.AsDouble,
        DataType.Boolean => value.AsBoolean ? 1L : 0L,
        DataType.String => value.AsString,
        _ => throw new InvalidOperationException($"Unexpected data type {value.Type}.")
    };

    private static bool RowEquals(object?[] left, object?[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!ValueEquals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Типи мають збігатися строго: long проти double це розбіжність у типізації виразу
    private static bool ValueEquals(object? a, object? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (a is long la && b is long lb)
        {
            return la == lb;
        }

        if (a is double da && b is double db)
        {
            return Math.Abs(da - db) <= 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(da), Math.Abs(db)));
        }

        if (a is string sa && b is string sb)
        {
            return string.Equals(sa, sb, StringComparison.Ordinal);
        }

        return false;
    }

    private static List<object?[]> Sorted(List<object?[]> rows) =>
        rows.OrderBy(SortKey, StringComparer.Ordinal).ToList();

    private static string SortKey(object?[] row) => string.Join("\u0001", row.Select(value => value switch
    {
        null => "N",
        long l => "L" + l.ToString(CultureInfo.InvariantCulture),
        // -0.0 і 0.0 числово рівні, а SQLite не зберігає від'ємний нуль, тож ключ сортування їх не розрізняє
        double d => "D" + (d == 0.0 ? 0.0 : d).ToString("G9", CultureInfo.InvariantCulture),
        string s => "S" + s,
        _ => "?"
    }));

    private static string FormatRow(object?[] row) => "[" + string.Join(", ", row.Select(FormatValue)) + "]";

    private static string FormatValue(object? value) => value switch
    {
        null => "NULL",
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture) + "d",
        string s => "'" + s + "'",
        _ => value.ToString() ?? "?"
    };

    private static string Describe(List<object?[]> mini, List<object?[]> sqlite)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"  MiniSQL rows ({mini.Count}):");
        foreach (var row in mini.Take(6))
        {
            sb.AppendLine("    " + FormatRow(row));
        }

        sb.AppendLine($"  SQLite rows ({sqlite.Count}):");
        foreach (var row in sqlite.Take(6))
        {
            sb.AppendLine("    " + FormatRow(row));
        }

        return sb.ToString();
    }

    private string? RecreateU()
    {
        (string Mini, string Sqlite)[] steps =
        [
            ("DROP TABLE u", "DROP TABLE u"),
            (MiniSqlDdl[1], SqliteDdl[1])
        ];

        foreach (var (miniSql, sqliteSql) in steps)
        {
            var mini = RunMini(new Stmt(miniSql));
            var sqlite = RunSqlite(new Stmt(sqliteSql));

            if (mini.Failed || sqlite.Failed)
            {
                return $"{miniSql} failed.\n  MiniSQL: {mini.Error ?? "OK"}\n  SQLite:  {sqlite.Error ?? "OK"}";
            }
        }

        return CompareTables();
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        _mini.Dispose();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
