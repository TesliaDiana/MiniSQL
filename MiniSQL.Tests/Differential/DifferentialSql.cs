using System.Globalization;
using System.Text;

namespace MiniSQL.Tests.Differential;

/// <summary>
/// Генератор сценаріїв, коректних в обох рушіях. Числа малі, ділення лише на ненульові літерали,
/// множення лише на літерал, а кожен ORDER BY має унікальний id наприкінці
/// (див. список відомих розбіжностей у README).
/// </summary>
internal static class DifferentialSql
{
    private sealed record Cols(string[] Ints, string[] Doubles, string[] Texts, string[] Bools)
    {
        public string[] All => [.. Ints, .. Doubles, .. Texts, .. Bools];
    }

    private sealed class Ids
    {
        public int T;
        public int U;
    }

    private static readonly Cols TCols = new(["a", "b"], ["price"], ["name"], ["flag"]);
    private static readonly Cols UCols = new(["a"], ["price"], ["tag"], []);
    private static readonly Cols JoinCols = new(["t.a", "t.b", "u.a"], ["t.price", "u.price"], ["t.name", "u.tag"], ["t.flag"]);
    private static readonly Cols NoCols = new([], [], [], []);

    private static readonly string[] Comparators = ["=", "<>", "<", "<=", ">", ">="];

    public static List<Stmt> GenerateScenario(Random rng, int operations = 45)
    {
        var ids = new Ids();
        var script = new List<Stmt>
        {
            new(InsertT(rng, ids, rng.Next(8, 26))),
            new(InsertU(rng, ids, rng.Next(4, 13)))
        };

        for (int i = 0; i < operations; i++)
        {
            script.Add(NextOperation(rng, ids));
        }

        return script;
    }

    private static Stmt NextOperation(Random rng, Ids ids)
    {
        int pick = rng.Next(20);

        if (pick < 7) return SelectSingle(rng);
        if (pick < 11) return SelectJoin(rng);
        if (pick < 14) return InsertOp(rng, ids);
        if (pick < 17) return UpdateOp(rng);
        if (pick < 18) return DeleteOp(rng, ids);
        if (pick == 18) return new Stmt(Stmt.ReopenSql);
        return SelectSingle(rng);
    }

    // ---------- Допоміжне ----------

    private static string Cmp(Random rng) => Comparators[rng.Next(Comparators.Length)];

    private static string RandomOf(Random rng, string[] items) => items[rng.Next(items.Length)];

    private static readonly string[] TextAlphabet =
        ["a", "b", "c", "A", "B", "C", "1", "2", " ", "''", "Ж", "я", "\uFF71", "\uFFFD", "\U0001F600"];

    private static string RandomText(Random rng)
    {
        var sb = new StringBuilder();

        for (int i = rng.Next(0, 7); i > 0; i--)
        {
            sb.Append(TextAlphabet[rng.Next(TextAlphabet.Length)]);
        }

        return sb.ToString();
    }

    // ---------- Вирази ----------

    private static string NumLeaf(Random rng, Cols cols, bool allowDouble)
    {
        int pick = rng.Next(12);
        if (pick == 0)
        {
            return "NULL";
        }

        string[] columns = allowDouble ? [.. cols.Ints, .. cols.Doubles] : cols.Ints;
        if (pick <= 6 && columns.Length > 0)
        {
            return columns[rng.Next(columns.Length)];
        }

        if (allowDouble && pick >= 10)
        {
            return $"{rng.Next(0, 50)}.{rng.Next(0, 100):D2}";
        }

        return rng.Next(-10, 31).ToString(CultureInfo.InvariantCulture);
    }

    private static string Num(Random rng, int depth, Cols cols, bool allowDouble)
    {
        if (depth <= 0 || rng.Next(3) == 0)
        {
            return NumLeaf(rng, cols, allowDouble);
        }

        switch (rng.Next(6))
        {
            case 0:
                return $"({Num(rng, depth - 1, cols, allowDouble)} + {Num(rng, depth - 1, cols, allowDouble)})";
            case 1:
                return $"({Num(rng, depth - 1, cols, allowDouble)} - {Num(rng, depth - 1, cols, allowDouble)})";
            case 2:
                return $"({Num(rng, depth - 1, cols, allowDouble)} * {rng.Next(0, 10)})";
            case 3:
                return $"({rng.Next(0, 10)} * {Num(rng, depth - 1, cols, allowDouble)})";
            case 4:
                return $"({Num(rng, depth - 1, cols, allowDouble)} / {rng.Next(1, 10)})";
            default:
                return $"(- {Num(rng, depth - 1, cols, allowDouble)})"; // пробіл потрібен: "--" це коментар
        }
    }

    private static string TextPredicate(Random rng, Cols cols)
    {
        if (cols.Texts.Length == 0)
        {
            return $"({Num(rng, 1, cols, true)} {Cmp(rng)} {Num(rng, 1, cols, true)})";
        }

        string left = RandomOf(rng, cols.Texts);
        string right = cols.Texts.Length > 1 && rng.Next(3) == 0
            ? RandomOf(rng, cols.Texts)
            : "'" + RandomText(rng) + "'";

        return $"({left} {Cmp(rng)} {right})";
    }

    private static readonly string[] RelationalOps = ["<", "<=", ">", ">="];

    private static string FlagPredicate(Random rng, string flagColumn, Cols cols) => rng.Next(5) switch
    {
        0 => flagColumn,
        1 => $"(NOT {flagColumn})",
        2 => $"({flagColumn} = TRUE)",
        3 => $"({flagColumn} <> FALSE)",
        // Без дужок навколо порівняння: перевіряє, що = / <> зв'язують слабше за < <= > >= (як у SQLite)
        _ => $"({flagColumn} {(rng.Next(2) == 0 ? "=" : "<>")} {Num(rng, 1, cols, true)} " +
             $"{RelationalOps[rng.Next(RelationalOps.Length)]} {Num(rng, 1, cols, true)})"
    };

    private static string Bool(Random rng, int depth, Cols cols)
    {
        int pick = depth <= 0 ? rng.Next(5) : rng.Next(9);

        switch (pick)
        {
            case 0:
            case 1:
                return $"({Num(rng, 1, cols, true)} {Cmp(rng)} {Num(rng, 1, cols, true)})";
            case 2:
                return $"({RandomOf(rng, cols.All)} IS {(rng.Next(2) == 0 ? "NOT " : string.Empty)}NULL)";
            case 3:
                return TextPredicate(rng, cols);
            case 4:
                return cols.Bools.Length > 0
                    ? FlagPredicate(rng, RandomOf(rng, cols.Bools), cols)
                    : $"({Num(rng, 1, cols, true)} {Cmp(rng)} {Num(rng, 1, cols, true)})";
            case 5:
            case 6:
                return $"({Bool(rng, depth - 1, cols)} AND {Bool(rng, depth - 1, cols)})";
            case 7:
                return $"({Bool(rng, depth - 1, cols)} OR {Bool(rng, depth - 1, cols)})";
            default:
                return $"(NOT {Bool(rng, depth - 1, cols)})";
        }
    }

    // ---------- SELECT ----------

    private static string SelectItems(Random rng, Cols cols, string idColumn)
    {
        if (rng.Next(8) == 0)
        {
            return "*";
        }

        var items = new List<string>();
        for (int i = rng.Next(1, 4); i > 0; i--)
        {
            items.Add(rng.Next(10) switch
            {
                < 6 => Num(rng, 2, cols, true),
                < 8 => Bool(rng, 1, cols),
                < 9 => RandomOf(rng, cols.Texts),
                _ => idColumn
            });
        }

        return string.Join(", ", items);
    }

    // Ключ завжди містить колонку: голе ціле число в ORDER BY SQLite трактує як номер колонки результату
    private static string OrderKey(Random rng, Cols cols)
    {
        if (cols.Texts.Length > 0 && rng.Next(4) == 0)
        {
            return RandomOf(rng, cols.Texts);
        }

        string column = RandomOf(rng, [.. cols.Ints, .. cols.Doubles]);
        return $"({column} {(rng.Next(2) == 0 ? "+" : "-")} {Num(rng, 1, cols, true)})";
    }

    private static void AppendLimit(StringBuilder sb, Random rng)
    {
        sb.Append(" LIMIT ").Append(rng.Next(0, 31));

        if (rng.Next(2) == 0)
        {
            sb.Append(" OFFSET ").Append(rng.Next(0, 16));
        }
    }

    private static Stmt SelectSingle(Random rng)
    {
        bool useT = rng.Next(3) != 0;
        string table = useT ? "t" : "u";
        var cols = useT ? TCols : UCols;

        bool ordered = rng.Next(2) == 0;
        bool useAlias = ordered && rng.Next(6) == 0;
        bool byPosition = ordered && !useAlias && rng.Next(6) == 0;
        int starWidth = useT ? 6 : 4; // t: id, a, b, price, flag, name; u: id, a, price, tag

        var sb = new StringBuilder("SELECT ");
        if (useAlias)
        {
            sb.Append(Num(rng, 2, cols, true)).Append(" AS s1, id");
        }
        else if (byPosition)
        {
            sb.Append('*');
        }
        else
        {
            sb.Append(SelectItems(rng, cols, "id"));
        }

        sb.Append(" FROM ").Append(table);

        if (rng.Next(3) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 2, cols));
        }

        if (ordered)
        {
            string key = useAlias ? "s1"
                : byPosition ? rng.Next(1, starWidth + 1).ToString(CultureInfo.InvariantCulture)
                : OrderKey(rng, cols);
            sb.Append(" ORDER BY ").Append(key).Append(rng.Next(2) == 0 ? " DESC" : string.Empty).Append(", id");

            if (rng.Next(3) == 0)
            {
                AppendLimit(sb, rng);
            }
        }

        return new Stmt(sb.ToString(), ordered);
    }

    private static Stmt SelectJoin(Random rng)
    {
        string[] conditions =
        [
            "t.id = u.id", "t.a = u.a", "t.price > u.price", "t.name = u.tag", "t.b <= u.a", "(t.a = u.a AND t.flag)"
        ];

        var sb = new StringBuilder("SELECT ");
        sb.Append(SelectItems(rng, JoinCols, "t.id"));
        sb.Append(" FROM t INNER JOIN u ON ").Append(conditions[rng.Next(conditions.Length)]);

        if (rng.Next(3) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 1, JoinCols));
        }

        bool ordered = rng.Next(5) < 3;
        if (ordered)
        {
            sb.Append(" ORDER BY ").Append(OrderKey(rng, JoinCols))
              .Append(rng.Next(2) == 0 ? " DESC" : string.Empty)
              .Append(", t.id, u.id");

            if (rng.Next(3) == 0)
            {
                AppendLimit(sb, rng);
            }
        }

        return new Stmt(sb.ToString(), ordered);
    }

    // ---------- INSERT ----------

    private static string NullableInt(Random rng) => rng.Next(10) switch
    {
        0 => "NULL",
        1 => Num(rng, 1, NoCols, allowDouble: false),
        _ => rng.Next(-10, 51).ToString(CultureInfo.InvariantCulture)
    };

    private static string NullableDouble(Random rng) => rng.Next(10) switch
    {
        0 => "NULL",
        1 => rng.Next(-5, 40).ToString(CultureInfo.InvariantCulture),
        2 => $"-{rng.Next(0, 30)}.{rng.Next(1, 100):D2}",
        _ => $"{rng.Next(0, 80)}.{rng.Next(0, 100):D2}"
    };

    private static string NullableBool(Random rng) => rng.Next(6) switch
    {
        0 => "NULL",
        < 4 => "TRUE",
        _ => "FALSE"
    };

    // Довгий рядок лише з ASCII: MiniSQL обмежує рядок 4076 байтами,
    // а багатобайтові символи в довгих рядках дали б хибну розбіжність
    private static string LongText(Random rng) =>
        new string((char)('a' + rng.Next(3)), rng.Next(600, 1600));

    private static string NullableText(Random rng) =>
        rng.Next(8) == 0 ? "NULL"
        : rng.Next(6) == 0 ? "'" + LongText(rng) + "'"
        : "'" + RandomText(rng) + "'";

    // Для u половина рядків довга: таблиця займає багато сторінок, пул на 4 сторінки витісняє їх постійно
    private static string NullableLongText(Random rng) =>
        rng.Next(8) == 0 ? "NULL"
        : rng.Next(2) == 0 ? "'" + LongText(rng) + "'"
        : "'" + RandomText(rng) + "'";

    private static string InsertT(Random rng, Ids ids, int rows)
    {
        var tuples = new List<string>();
        for (int i = 0; i < rows; i++)
        {
            tuples.Add($"({++ids.T}, {NullableInt(rng)}, {NullableInt(rng)}, {NullableDouble(rng)}, " +
                       $"{NullableBool(rng)}, {NullableText(rng)})");
        }

        return "INSERT INTO t VALUES " + string.Join(", ", tuples);
    }

    private static string InsertU(Random rng, Ids ids, int rows)
    {
        var tuples = new List<string>();
        for (int i = 0; i < rows; i++)
        {
            tuples.Add($"({++ids.U}, {NullableInt(rng)}, {NullableDouble(rng)}, {NullableLongText(rng)})");
        }

        return "INSERT INTO u VALUES " + string.Join(", ", tuples);
    }

    private static Stmt InsertOp(Random rng, Ids ids) =>
        rng.Next(3) == 0
            ? new Stmt(InsertU(rng, ids, rng.Next(1, 4)))
            : new Stmt(InsertT(rng, ids, rng.Next(1, 4)));

    // ---------- UPDATE / DELETE ----------

    private static string AssignedValue(Random rng, string column, Cols cols)
    {
        switch (column)
        {
            case "a":
            case "b":
                return rng.Next(5) switch
                {
                    0 => rng.Next(0, 31).ToString(CultureInfo.InvariantCulture),
                    1 => RandomOf(rng, cols.Ints),
                    2 => $"({column} + {rng.Next(1, 6)})",
                    3 => "NULL",
                    _ => $"({RandomOf(rng, cols.Ints)} - {rng.Next(0, 4)})"
                };

            case "price":
                return rng.Next(5) switch
                {
                    0 => $"{rng.Next(0, 80)}.{rng.Next(0, 100):D2}",
                    1 => "(price + 0.5)",
                    2 => RandomOf(rng, cols.Ints),
                    3 => "NULL",
                    _ => $"(price * {rng.Next(0, 3)})"
                };

            case "flag":
                return rng.Next(4) switch
                {
                    0 => "(NOT flag)",
                    1 => $"({RandomOf(rng, cols.Ints)} > {rng.Next(0, 30)})",
                    2 => rng.Next(2) == 0 ? "TRUE" : "FALSE",
                    _ => "NULL"
                };

            default: // name, tag
                return rng.Next(5) == 0 ? "NULL"
                    : rng.Next(6) == 0 ? "'" + LongText(rng) + "'"
                    : "'" + RandomText(rng) + "'";
        }
    }

    private static Stmt UpdateOp(Random rng)
    {
        bool forT = rng.Next(3) != 0;
        var cols = forT ? TCols : UCols;
        var candidates = forT
            ? new List<string> { "a", "b", "price", "flag", "name" }
            : new List<string> { "a", "price", "tag" };

        var assignments = new List<string>();
        for (int count = rng.Next(1, 3); count > 0; count--)
        {
            int index = rng.Next(candidates.Count);
            string column = candidates[index];
            candidates.RemoveAt(index);
            assignments.Add($"{column} = {AssignedValue(rng, column, cols)}");
        }

        var sb = new StringBuilder("UPDATE ").Append(forT ? "t" : "u").Append(" SET ").Append(string.Join(", ", assignments));

        if (rng.Next(5) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 1, cols));
        }

        return new Stmt(sb.ToString());
    }

    private static Stmt DeleteOp(Random rng, Ids ids)
    {
        if (rng.Next(2) == 0)
        {
            return new Stmt($"DELETE FROM t WHERE id = {rng.Next(1, Math.Max(2, ids.T + 1))}");
        }

        bool forT = rng.Next(3) != 0;
        return new Stmt($"DELETE FROM {(forT ? "t" : "u")} WHERE {Bool(rng, 1, forT ? TCols : UCols)}");
    }
}
