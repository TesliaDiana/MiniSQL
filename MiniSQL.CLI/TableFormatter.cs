using System.Globalization;
using System.Text;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;

namespace MiniSQL.CLI;

/// <summary>
/// Перетворює QueryResult на текст: для SELECT це ASCII-таблиця, для інших команд це повідомлення.
/// Числа вирівнюються вправо, решта вліво; довгі значення обрізаються з "...".
/// </summary>
public static class TableFormatter
{
    public const int DefaultMaxColumnWidth = 50;

    public static string Format(QueryResult result, int maxColumnWidth = DefaultMaxColumnWidth)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (maxColumnWidth < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(maxColumnWidth), "Maximum column width must be at least 4.");
        }

        if (!result.IsQuery)
        {
            return result.Message;
        }

        var schema = result.Schema;
        int columnCount = schema.Count;

        var headers = new string[columnCount];
        var rightAligned = new bool[columnCount];
        for (int i = 0; i < columnCount; i++)
        {
            headers[i] = Truncate(Sanitize(schema[i].Name), maxColumnWidth);
            rightAligned[i] = schema[i].Type is DataType.Int32 or DataType.Double;
        }

        var cells = new List<string[]>(result.Rows.Count);
        foreach (var row in result.Rows)
        {
            var line = new string[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                line[i] = Truncate(FormatValue(row[i]), maxColumnWidth);
            }

            cells.Add(line);
        }

        var widths = new int[columnCount];
        for (int i = 0; i < columnCount; i++)
        {
            widths[i] = headers[i].Length;
            foreach (var line in cells)
            {
                widths[i] = Math.Max(widths[i], line[i].Length);
            }
        }

        string separator = BuildSeparator(widths);
        var sb = new StringBuilder();

        sb.Append(separator).Append('\n');
        sb.Append(BuildRow(headers, widths, null)).Append('\n');
        sb.Append(separator).Append('\n');

        foreach (var line in cells)
        {
            sb.Append(BuildRow(line, widths, rightAligned)).Append('\n');
        }

        sb.Append(separator).Append('\n');
        sb.Append(cells.Count == 1 ? "(1 row)" : $"({cells.Count} rows)");

        return sb.ToString();
    }

    private static string BuildSeparator(int[] widths)
    {
        var sb = new StringBuilder("+");
        foreach (int width in widths)
        {
            sb.Append('-', width + 2).Append('+');
        }

        return sb.ToString();
    }

    private static string BuildRow(string[] values, int[] widths, bool[]? rightAligned)
    {
        var sb = new StringBuilder("|");
        for (int i = 0; i < values.Length; i++)
        {
            string padded = rightAligned is not null && rightAligned[i]
                ? values[i].PadLeft(widths[i])
                : values[i].PadRight(widths[i]);

            sb.Append(' ').Append(padded).Append(" |");
        }

        return sb.ToString();
    }

    private static string FormatValue(DataValue value)
    {
        switch (value.Type)
        {
            case null:
                return "NULL";

            case DataType.Int32:
                return value.AsInt32.ToString(CultureInfo.InvariantCulture);

            case DataType.Double:
                {
                    // 20.0 показуємо як "20.0", щоб Double не плутався з Int32
                    string text = value.AsDouble.ToString("R", CultureInfo.InvariantCulture);
                    return text.IndexOfAny(new[] { '.', 'E', 'N', 'I' }) < 0 ? text + ".0" : text;
                }

            case DataType.Boolean:
                return value.AsBoolean ? "TRUE" : "FALSE";

            case DataType.String:
                return Sanitize(value.AsString);

            default:
                return value.ToString();
        }
    }

    // Керівні символи зламали б розмітку таблиці, тому показуємо їх як \n, \r, \t
    private static string Sanitize(string text)
    {
        text = text.Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (char.IsControl(ch))
            {
                sb.Append("\\u").Append(((int)ch).ToString("X4"));
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string Truncate(string text, int maxWidth)
    {
        if (text.Length <= maxWidth)
        {
            return text;
        }

        int cut = maxWidth - 3;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--; // не розрізаємо сурогатну пару (емодзі)
        }

        return text[..cut] + "...";
    }
}
