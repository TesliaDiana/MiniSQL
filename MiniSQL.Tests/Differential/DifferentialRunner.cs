using System.Text;

namespace MiniSQL.Tests.Differential;

internal static class DifferentialRunner
{
    /// <returns>null, якщо розбіжностей немає; інакше опис першої з них.</returns>
    public static string? RunScript(IReadOnlyList<Stmt> script, out int failedIndex)
    {
        using var harness = new DifferentialHarness();

        for (int i = 0; i < script.Count; i++)
        {
            string? problem = harness.Execute(script[i]);
            if (problem is not null)
            {
                failedIndex = i;
                return $"Statement #{i + 1}: {script[i].Sql}\n{problem}";
            }
        }

        failedIndex = -1;
        return null;
    }

    /// <summary>
    /// Мінімізація: послідовно прибирає по одній інструкції, поки скрипт іще розходиться.
    /// Лишається короткий скрипт, який відтворює розбіжність.
    /// </summary>
    public static List<Stmt> Minimize(List<Stmt> script)
    {
        var current = new List<Stmt>(script);
        bool changed = true;

        while (changed)
        {
            changed = false;

            for (int i = 0; i < current.Count; i++)
            {
                var candidate = new List<Stmt>(current);
                candidate.RemoveAt(i);

                if (RunScript(candidate, out _) is not null)
                {
                    current = candidate;
                    changed = true;
                    i--; // той самий індекс тепер указує на наступну інструкцію
                }
            }
        }

        return current;
    }

    public static string BuildReport(int seed, IReadOnlyList<Stmt> script, string problem)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"MiniSQL differs from SQLite (scenario seed {seed}).");
        sb.AppendLine();
        sb.AppendLine("Setup in MiniSQL:");
        foreach (string ddl in DifferentialHarness.MiniSqlDdl)
        {
            sb.AppendLine("  " + ddl + ";");
        }

        sb.AppendLine("Setup in SQLite:");
        foreach (string ddl in DifferentialHarness.SqliteDdl)
        {
            sb.AppendLine("  " + ddl + ";");
        }

        sb.AppendLine();
        sb.AppendLine($"Minimal script ({script.Count} statements):");
        foreach (var stmt in script)
        {
            sb.AppendLine("  " + stmt.Sql + ";" + (stmt.IsTotallyOrdered ? "   -- compared in order" : string.Empty));
        }

        sb.AppendLine();
        sb.AppendLine("Problem:");
        sb.AppendLine(problem);
        return sb.ToString();
    }
}
