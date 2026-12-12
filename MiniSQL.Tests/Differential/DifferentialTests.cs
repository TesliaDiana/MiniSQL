using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;
using Xunit.Abstractions;

namespace MiniSQL.Tests.Differential;

public class DifferentialTests
{
    // MINISQL_DIFF_SEEDS=2000 dotnet test --filter "FullyQualifiedName~Differential" проганяє більше сценаріїв
    private static readonly int ScenarioCount =
        int.TryParse(Environment.GetEnvironmentVariable("MINISQL_DIFF_SEEDS"), out int n) && n > 0 ? n : 150;

    private static object?[] Row(params object?[] values) => values;

    private static Outcome Result(params object?[][] rows) => new() { Rows = rows.ToList() };

    // ---------- Головний тест ----------

    [Fact]
    [Trait("Category", "Slow")]
    public void RandomScenarios_ShouldProduceSameResultsAsSqlite()
    {
        for (int seed = FirstSeed; seed < FirstSeed + ScenarioCount; seed++)
        {
            var script = DifferentialSql.GenerateScenario(new Random(seed));
            string? problem = DifferentialRunner.RunScript(script, out int failedIndex);

            if (problem is null)
            {
                continue;
            }

            // Скорочуємо до мінімального скрипта, який усе ще розходиться
            var minimal = DifferentialRunner.Minimize(script.Take(failedIndex + 1).ToList());
            string minimalProblem = DifferentialRunner.RunScript(minimal, out _) ?? problem;

            Assert.Fail(DifferentialRunner.BuildReport(seed, minimal, minimalProblem));
        }
    }

    private static readonly int FirstSeed =
        int.TryParse(Environment.GetEnvironmentVariable("MINISQL_DIFF_FIRST_SEED"), out int first) && first > 0 ? first : 1;

    // ---------- Перевірка самої обв'язки ----------

    [Fact]
    public void Harness_SimpleHandWrittenScript_ShouldMatchSqlite()
    {
        var script = new List<Stmt>
        {
            new("INSERT INTO t VALUES (1, 5, NULL, 2.5, TRUE, 'x'), (2, NULL, 3, NULL, FALSE, NULL), (3, -4, 7, 10, NULL, 'Жя')"),
            new("INSERT INTO u VALUES (1, 5, 2.5, 'x'), (2, 9, NULL, NULL)"),
            new("SELECT * FROM t"),
            new("SELECT (a + 1), name, (a / 2), (price * 2), flag FROM t ORDER BY id", true),
            new("SELECT t.id, u.id FROM t INNER JOIN u ON t.a = u.a ORDER BY t.id, u.id", true),
            new("SELECT id FROM t WHERE (a IS NULL OR (price > 3)) ORDER BY (a + 0), id LIMIT 2 OFFSET 1", true),
            new("UPDATE t SET a = b, b = a WHERE id = 3"),
            new("DELETE FROM t WHERE flag"),
            new("SELECT * FROM t"),
            new("SELECT name FROM t ORDER BY name DESC, id", true)
        };

        DifferentialRunner.RunScript(script, out _).Should().BeNull();
    }

    [Fact]
    public void Harness_DropAndRecreateTable_ShouldMatchSqlite()
    {
        var script = new List<Stmt>
        {
            new("INSERT INTO u VALUES (1, 5, 2.5, 'x'), (2, 9, NULL, NULL)"),
            new(Stmt.RecreateUSql),
            new("SELECT * FROM u"),
            new("INSERT INTO u VALUES (3, 1, 1.5, 'y')"),
            new("SELECT id, tag FROM u ORDER BY id", true)
        };

        DifferentialRunner.RunScript(script, out _).Should().BeNull();
    }

    [Fact]
    public void Compare_IdenticalRows_ShouldReportNoDifference()
    {
        var stmt = new Stmt("SELECT * FROM t");

        var problem = DifferentialHarness.Compare(
            stmt,
            Result(Row(1L, "x", null), Row(2L, "y", 2.5)),
            Result(Row(1L, "x", null), Row(2L, "y", 2.5)));

        problem.Should().BeNull();
    }

    [Fact]
    public void Compare_RowOrder_ShouldMatterOnlyForTotallyOrderedStatements()
    {
        var unordered = new Stmt("SELECT * FROM t");
        var ordered = new Stmt("SELECT * FROM t ORDER BY id", true);

        var mini = Result(Row(1L, "a"), Row(2L, "b"));
        var sqlite = Result(Row(2L, "b"), Row(1L, "a"));

        DifferentialHarness.Compare(unordered, mini, sqlite).Should().BeNull();
        DifferentialHarness.Compare(ordered, mini, sqlite).Should().NotBeNull();
    }

    [Fact]
    public void Compare_ShouldFlagTypeValueAndRowCountDifferences()
    {
        var stmt = new Stmt("SELECT * FROM t", true);

        // long проти double
        DifferentialHarness.Compare(stmt, Result(Row(1L, "x")), Result(Row(1.0, "x"))).Should().NotBeNull();

        // інше значення
        DifferentialHarness.Compare(stmt, Result(Row(1L, "x")), Result(Row(1L, "y"))).Should().NotBeNull();

        // NULL проти значення
        DifferentialHarness.Compare(stmt, Result(Row(1L, null)), Result(Row(1L, "y"))).Should().NotBeNull();

        // різна кількість рядків
        DifferentialHarness.Compare(stmt, Result(Row(1L, "x")), Result(Row(1L, "x"), Row(2L, "y"))).Should().NotBeNull();
    }

    [Fact]
    public void Compare_Doubles_ShouldToleratePlatformRoundingNoise()
    {
        var stmt = new Stmt("SELECT * FROM t", true);

        DifferentialHarness.Compare(stmt, Result(Row(0.1 + 0.2, "x")), Result(Row(0.3, "x"))).Should().BeNull();
        DifferentialHarness.Compare(stmt, Result(Row(0.3, "x")), Result(Row(0.31, "x"))).Should().NotBeNull();
    }

    [Fact]
    public void Compare_NegativeZero_ShouldEqualPositiveZeroEvenWhenRowsAreReordered()
    {
        // MiniSQL зберігає -0.0, SQLite повертає 0.0: це відома відмінність, а не помилка
        var stmt = new Stmt("SELECT * FROM t");

        var mini = Result(Row(-0.0, 13L), Row(-1.82, 21L), Row(0.0, 11L));
        var sqlite = Result(Row(0.0, 13L), Row(-1.82, 21L), Row(0.0, 11L));

        DifferentialHarness.Compare(stmt, mini, sqlite).Should().BeNull();
    }

    [Fact]
    public void Compare_ErrorsAndAffectedRows_ShouldBeHandledPerSpecification()
    {
        var query = new Stmt("SELECT * FROM t");
        var delete = new Stmt("DELETE FROM t WHERE id = 1");

        var rejected = new Outcome { Error = "boom" };
        var accepted = Result(Row(1L, "x"));

        // Відхилив лише один рушій
        DifferentialHarness.Compare(query, rejected, accepted).Should().NotBeNull();
        DifferentialHarness.Compare(query, accepted, rejected).Should().NotBeNull();

        // Відхилили обидва
        DifferentialHarness.Compare(query, rejected, new Outcome { Error = "also boom" }).Should().BeNull();

        // Аварія MiniSQL це завжди розбіжність, навіть якщо SQLite теж відмовив
        DifferentialHarness.Compare(query, new Outcome { Error = "x", Crashed = true }, rejected).Should().NotBeNull();

        // Кількість зачеплених рядків
        DifferentialHarness.Compare(delete, new Outcome { Affected = 2 }, new Outcome { Affected = 2 }).Should().BeNull();
        DifferentialHarness.Compare(delete, new Outcome { Affected = 2 }, new Outcome { Affected = 3 }).Should().NotBeNull();
    }

    [Fact]
    public void Generator_ShouldDrawReopensAndOrderByPositions()
    {
        var statements = Enumerable.Range(1, 150)
            .SelectMany(seed => DifferentialSql.GenerateScenario(new Random(seed)))
            .Select(s => s.Sql)
            .ToList();

        statements.Count(s => s == Stmt.ReopenSql).Should().BeGreaterThan(50, "reopen must be common");
        statements.Count(s => Regex.IsMatch(s, @"ORDER BY \d+")).Should().BeGreaterThan(50, "positions must be common");
        statements.Count(s => s == Stmt.RecreateUSql).Should().BeGreaterThan(20, "DROP/CREATE must be drawn");
    }

    // ---------- Документація свідомих відмінностей ----------

    [Fact]
    public void KnownDifferences_DivisionByZeroAndIntegerWidth_AreIntentional()
    {
        using (var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False"))
        {
            sqlite.Open();

            using var divide = sqlite.CreateCommand();
            divide.CommandText = "SELECT 1 / 0";
            Convert.IsDBNull(divide.ExecuteScalar()).Should().BeTrue(); // SQLite: ділення на нуль це NULL

            using var wide = sqlite.CreateCommand();
            wide.CommandText = "SELECT 2147483647 + 1";
            Convert.ToInt64(wide.ExecuteScalar()).Should().Be(2147483648L); // SQLite: 64-бітні цілі
        }

        string path = Path.Combine(Path.GetTempPath(), $"minisql_known_{Guid.NewGuid():N}.db");
        try
        {
            using var db = DatabaseEngine.Open(path);
            db.Query("CREATE TABLE one (x INT)");
            db.Query("INSERT INTO one VALUES (1)");

            Action divideByZero = () => db.Query("SELECT 1 / 0 FROM one");
            Action overflow = () => db.Query("SELECT 2147483647 + x FROM one");

            divideByZero.Should().Throw<ExecutionException>().WithMessage("*Division by zero*");
            overflow.Should().Throw<ExecutionException>().WithMessage("*overflow*");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private readonly ITestOutputHelper _output;

    public DifferentialTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Slow")]
    public void Scenarios_ShouldGrowTheDatabaseToManyPages()
    {
        const int seeds = 60;
        const int minPages = 6; // Page 0 + щонайменше 5 сторінок даних
        var pages = new List<int>();

        for (int seed = 1; seed <= seeds; seed++)
        {
            using var harness = new DifferentialHarness();

            foreach (var stmt in DifferentialSql.GenerateScenario(new Random(seed)))
            {
                harness.Execute(stmt); // розбіжності перевіряє головний тест, тут важить лише розмір файлу
            }

            pages.Add(harness.MiniSqlPageCount);
        }

        _output.WriteLine("Pages per scenario: " + string.Join(", ", pages.OrderBy(p => p)));

        pages.Count(p => p >= minPages).Should().BeGreaterThan(
            seeds / 2, "most scenarios must spread over several pages so that the buffer pool of 4 pages is under pressure");
    }
}
