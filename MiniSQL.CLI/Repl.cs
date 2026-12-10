using System.Text;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Storage;

namespace MiniSQL.CLI;

/// <summary>
/// Інтерактивний цикл: читає рядки, збирає SQL-інструкцію до ';', виконує її через DatabaseEngine
/// і друкує результат. Рядки на '.' на початку інструкції це службові команди (.tables, .schema, .help, .exit).
/// </summary>
public sealed class Repl
{
    public const string Prompt = "minisql> ";
    public const string ContinuationPrompt = "     ...> ";

    private readonly DatabaseEngine _db;
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly bool _interactive;

    public Repl(DatabaseEngine db, TextReader input, TextWriter output, bool interactive)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        _db = db;
        _input = input;
        _output = output;
        _interactive = interactive;
    }

    public void Run()
    {
        if (_interactive)
        {
            _output.WriteLine("MiniSQL REPL. Statements end with ';'. Type .help for commands, .exit to quit.");
        }

        var buffer = new StringBuilder();

        while (true)
        {
            if (_interactive)
            {
                _output.Write(buffer.Length == 0 ? Prompt : ContinuationPrompt);
            }

            string? line = _input.ReadLine();
            if (line is null)
            {
                if (_interactive)
                {
                    _output.WriteLine();
                }

                break;
            }

            if (buffer.Length == 0)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                string bare = trimmed.TrimEnd(';').Trim();
                if (bare.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
                    bare.Equals("quit", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (trimmed[0] == '.')
                {
                    if (!HandleDotCommand(trimmed))
                    {
                        return;
                    }

                    continue;
                }
            }

            if (buffer.Length > 0)
            {
                buffer.Append('\n');
            }

            buffer.Append(line);

            // Рядки лише з пробілів і коментарів не починають інструкцію: інакше .tables / exit після них стають частиною SQL
            if (IsOnlyCommentsOrWhitespace(buffer.ToString()))
            {
                buffer.Clear();
                continue;
            }

            if (IsStatementComplete(buffer.ToString()))
            {
                ExecuteInput(buffer.ToString());
                buffer.Clear();
            }
        }

        // Кінець вводу без ';' в останній інструкції (наприклад, при передачі через pipe): виконуємо те, що є
        if (buffer.ToString().Trim().Length > 0)
        {
            ExecuteInput(buffer.ToString());
        }
    }

    /// <summary>
    /// true, якщо останній значущий символ це ';' поза рядковим літералом та коментарями.
    /// </summary>
    public static bool IsStatementComplete(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        bool inString = false;
        bool inBlockComment = false;
        bool inLineComment = false;
        char last = '\0';

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (inLineComment)
            {
                if (ch == '\n' || ch == '\r')
                {
                    inLineComment = false;
                }

                continue;
            }

            if (inBlockComment)
            {
                if (ch == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }

                continue;
            }

            if (inString)
            {
                // Екранована лапка '' закриває й одразу відкриває рядок, тож підсумок залишається правильним
                if (ch == '\'')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '-' && next == '-')
            {
                inLineComment = true;
                i++;
                continue;
            }

            if (ch == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }

            if (ch == '\'')
            {
                inString = true;
                last = ch;
                continue;
            }

            if (!char.IsWhiteSpace(ch))
            {
                last = ch;
            }
        }

        return !inString && !inBlockComment && last == ';';
    }

    private static bool IsOnlyCommentsOrWhitespace(string text)
    {
        try
        {
            return new Lexer(text).Tokenize().Count == 1; // лише EndOfFile
        }
        catch (SqlSyntaxException)
        {
            return false; // незакритий коментар чи рядок: користувач ще вводить
        }
    }

    private void ExecuteInput(string sql)
    {
        bool flushPending = false;

        try
        {
            _db.ExecuteScript(sql, result =>
            {
                // Design doc 2.5: Flush після кожної інструкції, що змінила дані, до виконання наступної
                if (!result.IsQuery)
                {
                    TryFlush();
                }

                _output.WriteLine(TableFormatter.Format(result));
            });
        }
        catch (MiniSqlException ex)
        {
            flushPending = true; // інструкція, що впала, могла встигнути частково записати сторінки
            _output.WriteLine($"Error: {ex.Message}");
        }
        catch (Exception ex)
        {
            flushPending = true;
            _output.WriteLine($"Internal error ({ex.GetType().Name}): {ex.Message}");
        }

        if (flushPending)
        {
            TryFlush();
        }
    }

    private void TryFlush()
    {
        try
        {
            _db.Flush(); // зміни не губляться, навіть якщо процес буде перервано
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Error: could not flush changes to disk: {ex.Message}");
        }
    }

    /// <returns>false, якщо REPL має завершитися.</returns>
    private bool HandleDotCommand(string command)
    {
        string[] parts = command.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string name = parts[0].ToLowerInvariant();
        string? argument = parts.Length > 1 ? parts[1] : null;

        switch (name)
        {
            case ".exit":
            case ".quit":
                return false;

            case ".help":
                PrintHelp();
                return true;

            case ".tables":
                PrintTables();
                return true;

            case ".schema":
                PrintSchema(argument);
                return true;

            default:
                _output.WriteLine($"Unknown command '{parts[0]}'. Type .help for a list of commands.");
                return true;
        }
    }

    private void PrintHelp()
    {
        _output.WriteLine("Commands:");
        _output.WriteLine("  .tables          List all tables");
        _output.WriteLine("  .schema [table]  Show CREATE TABLE statements");
        _output.WriteLine("  .help            Show this help");
        _output.WriteLine("  .exit, .quit     Close the database and exit");
        _output.WriteLine("SQL statements may span several lines and must end with ';'.");
    }

    private void PrintTables()
    {
        var names = _db.GetTables()
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (names.Count == 0)
        {
            _output.WriteLine("(no tables)");
            return;
        }

        foreach (string name in names)
        {
            _output.WriteLine(name);
        }
    }

    private void PrintSchema(string? tableName)
    {
        var tables = _db.GetTables()
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tableName is not null)
        {
            var match = tables.FirstOrDefault(t =>
                string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                _output.WriteLine($"Table '{tableName}' does not exist.");
                return;
            }

            tables = [match];
        }

        if (tables.Count == 0)
        {
            _output.WriteLine("(no tables)");
            return;
        }

        foreach (var table in tables)
        {
            _output.WriteLine(BuildCreateStatement(table));
        }
    }

    private static string BuildCreateStatement(TableMetadata table)
    {
        var columns = new List<string>(table.Schema.Count);
        for (int i = 0; i < table.Schema.Count; i++)
        {
            var col = table.Schema[i];
            columns.Add($"{col.Name} {TypeName(col.Type)}{(col.IsNullable ? string.Empty : " NOT NULL")}");
        }

        return $"CREATE TABLE {table.Name} ({string.Join(", ", columns)});";
    }

    private static string TypeName(DataType type) => type switch
    {
        DataType.Int32 => "INT",
        DataType.String => "TEXT",
        DataType.Boolean => "BOOL",
        DataType.Double => "DOUBLE",
        _ => type.ToString().ToUpperInvariant()
    };
}
