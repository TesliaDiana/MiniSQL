using System.Globalization;
using System.Text;
using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using MiniSQL.Tests.Properties;
using Xunit;

namespace MiniSQL.Tests.Fuzzing;

[Trait("Category", "Slow")]
public sealed class EngineFuzzTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_enginefuzz_{Guid.NewGuid():N}.db");

    private static readonly string[] TCols = ["a", "b", "price", "qty"];
    private static readonly string[] IntCols = ["a", "b", "qty"];
    private static readonly string[] JoinCols = ["t.a", "t.b", "t.price", "t.qty", "u.id", "u.a", "u.price"];
    private static readonly string[] Comparators = ["=", "<>", "<", "<=", ">", ">="];

    private sealed class Stats
    {
        public int Ok;
        public int ExecutionErrors;
        public int SyntaxErrors;
    }

    private static Tuple T(params DataValue[] values) => new(values);

    // ---------- Генератор SQL ----------

    private static string Num(Random rng, int depth, string[] cols, bool allowFloat = true)
    {
        if (depth <= 0 || rng.Next(3) == 0)
        {
            if (cols.Length > 0 && rng.Next(2) == 0)
            {
                return cols[rng.Next(cols.Length)];
            }

            return allowFloat && rng.Next(4) == 0
                ? $"{rng.Next(0, 100)}.5"
                : rng.Next(-5, 100).ToString(CultureInfo.InvariantCulture);
        }

        char op = "+-*/"[rng.Next(4)];
        return $"({Num(rng, depth - 1, cols, allowFloat)} {op} {Num(rng, depth - 1, cols, allowFloat)})";
    }

    private static string Bool(Random rng, int depth, string[] cols)
    {
        int pick = depth <= 0 ? rng.Next(3) : rng.Next(7);

        switch (pick)
        {
            case 0:
            case 1:
                return $"{Num(rng, 1, cols)} {Comparators[rng.Next(Comparators.Length)]} {Num(rng, 1, cols)}";
            case 2:
                return $"{cols[rng.Next(cols.Length)]} IS {(rng.Next(2) == 0 ? "NOT " : string.Empty)}NULL";
            case 3:
            case 4:
                return $"({Bool(rng, depth - 1, cols)} AND {Bool(rng, depth - 1, cols)})";
            case 5:
                return $"({Bool(rng, depth - 1, cols)} OR {Bool(rng, depth - 1, cols)})";
            default:
                return $"(NOT {Bool(rng, depth - 1, cols)})";
        }
    }

    private static string SelectSql(Random rng)
    {
        var sb = new StringBuilder("SELECT ");

        if (rng.Next(6) == 0)
        {
            sb.Append('*');
        }
        else
        {
            for (int i = rng.Next(1, 4); i > 0; i--)
            {
                sb.Append(rng.Next(5) == 0 ? Bool(rng, 1, TCols) : Num(rng, 2, TCols));
                sb.Append(i > 1 ? ", " : string.Empty);
            }
        }

        sb.Append(" FROM t");

        if (rng.Next(3) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 2, TCols));
        }

        if (rng.Next(3) == 0)
        {
            sb.Append(" ORDER BY ").Append(Num(rng, 1, TCols)).Append(rng.Next(2) == 0 ? " DESC" : string.Empty);
        }

        if (rng.Next(3) == 0)
        {
            sb.Append(" LIMIT ").Append(rng.Next(0, 50));
            if (rng.Next(2) == 0)
            {
                sb.Append(" OFFSET ").Append(rng.Next(0, 20));
            }
        }

        return sb.ToString();
    }

    private static string JoinSql(Random rng)
    {
        string[] conditions = ["t.a = u.a", "t.b = u.id", "t.price > u.price", "t.qty <= u.id"];

        var sb = new StringBuilder("SELECT ");
        sb.Append(Num(rng, 1, JoinCols)).Append(", u.id");
        sb.Append(" FROM t INNER JOIN u ON ").Append(conditions[rng.Next(conditions.Length)]);

        if (rng.Next(3) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 1, JoinCols));
        }

        if (rng.Next(2) == 0)
        {
            sb.Append(" ORDER BY t.a, u.id");
        }

        if (rng.Next(2) == 0)
        {
            sb.Append(" LIMIT ").Append(rng.Next(1, 60));
        }

        return sb.ToString();
    }

    private static string UpdateSql(Random rng)
    {
        var sb = new StringBuilder("UPDATE t SET a = ");
        sb.Append(Num(rng, 2, IntCols, allowFloat: false));

        if (rng.Next(3) == 0)
        {
            sb.Append(", price = ").Append(Num(rng, 1, TCols));
        }

        if (rng.Next(4) != 0)
        {
            sb.Append(" WHERE ").Append(Bool(rng, 1, TCols));
        }

        return sb.ToString();
    }

    private static string DeleteSql(Random rng) => $"DELETE FROM t WHERE {Bool(rng, 2, TCols)}";

    private static string InsertSql(Random rng)
    {
        var rows = new List<string>();

        for (int i = rng.Next(1, 5); i > 0; i--)
        {
            string b = rng.Next(5) == 0 ? "NULL" : Num(rng, 1, Array.Empty<string>(), allowFloat: false);
            string price = rng.Next(5) == 0 ? "NULL" : Num(rng, 1, Array.Empty<string>());
            string note = new string('n', rng.Next(0, 150));

            rows.Add($"({Num(rng, 1, Array.Empty<string>(), allowFloat: false)}, {b}, {price}, " +
                     $"{Num(rng, 1, Array.Empty<string>(), allowFloat: false)}, '{note}')");
        }

        return "INSERT INTO t VALUES " + string.Join(", ", rows);
    }

    // Навмисно "сміттєві" за типами та іменами вирази: очікуємо помилки Binder, але не збої
    private static string GarbageTypedSql(Random rng)
    {
        string expr = RandomSql.Render(RandomSql.RandomExpression(rng, 3));

        return rng.Next(3) switch
        {
            0 => $"SELECT {expr} FROM t",
            1 => $"SELECT * FROM t WHERE {expr}",
            _ => $"UPDATE t SET a = {expr}"
        };
    }

    private static string NextSql(Random rng)
    {
        int pick = rng.Next(20);

        if (pick < 8) return SelectSql(rng);
        if (pick < 12) return JoinSql(rng);
        if (pick < 14) return UpdateSql(rng);
        if (pick == 14) return DeleteSql(rng);
        if (pick < 18) return InsertSql(rng);
        return GarbageTypedSql(rng);
    }

    // ---------- Виконання та перевірки ----------

    private static void VerifyResult(QueryResult result, string sql)
    {
        if (!result.IsQuery)
        {
            return;
        }

        var schema = result.Schema!;

        foreach (var row in result.Rows)
        {
            if (row.Length != schema.Count)
            {
                Assert.Fail($"Row width {row.Length} differs from schema width {schema.Count}.\nSQL: {sql}");
            }

            for (int i = 0; i < schema.Count; i++)
            {
                var value = row[i];
                if (!value.IsNull && value.Type != schema[i].Type)
                {
                    Assert.Fail(
                        $"Column '{schema[i].Name}' is declared {schema[i].Type}, but a value is {value.Type}.\nSQL: {sql}");
                }
            }
        }
    }

    private static void Run(DatabaseEngine db, string sql, Stats stats)
    {
        QueryResult result;

        try
        {
            result = db.Query(sql);
        }
        catch (SqlSyntaxException)
        {
            stats.SyntaxErrors++;
            return;
        }
        catch (ExecutionException)
        {
            stats.ExecutionErrors++;
            return;
        }
        catch (Exception ex)
        {
            Assert.Fail($"Unexpected {ex.GetType().Name}: {ex.Message}\nSQL: {sql}");
            return;
        }

        stats.Ok++;
        VerifyResult(result, sql);
    }

    private static void Seed(DatabaseEngine db)
    {
        db.Query("CREATE TABLE t (a INT, b INT, price DOUBLE, qty INT, note TEXT)");
        db.Query("CREATE TABLE u (id INT NOT NULL, a INT, price DOUBLE)");

        string pad = new('p', 100);

        var tRows = Enumerable.Range(0, 400).Select(i =>
        {
            string b = i % 7 == 0 ? "NULL" : (i % 11).ToString(CultureInfo.InvariantCulture);
            string price = i % 5 == 0 ? "NULL" : i.ToString(CultureInfo.InvariantCulture) + ".5";
            return $"({i}, {b}, {price}, {i % 9}, '{pad}')";
        });

        var uRows = Enumerable.Range(0, 40).Select(i => $"({i}, {i * 10}, {i}.25)");

        db.Query("INSERT INTO t VALUES " + string.Join(", ", tRows));
        db.Query("INSERT INTO u VALUES " + string.Join(", ", uRows));
    }

    [Fact]
    public void RandomWorkload_ShouldOnlyProduceSyntaxOrExecutionErrors_KeepTypesConsistent_AndPersist()
    {
        var rng = new Random(31337);
        var stats = new Stats();
        List<Tuple> tBefore;
        List<Tuple> uBefore;

        // Пул на 4 сторінки при ~12 сторінках даних: будь-який витік пінів проявиться помилкою "pool is full"
        using (var db = DatabaseEngine.Open(_dbPath, poolSize: 4))
        {
            Seed(db);

            for (int i = 0; i < 800; i++)
            {
                Run(db, NextSql(rng), stats);
            }

            tBefore = db.Query("SELECT * FROM t").Rows.ToList();
            uBefore = db.Query("SELECT * FROM u").Rows.ToList();
        }

        stats.Ok.Should().BeGreaterThan(300, "the generator should produce mostly valid statements");
        stats.SyntaxErrors.Should().Be(0, "the generator only produces syntactically valid SQL");

        using (var db = DatabaseEngine.Open(_dbPath, poolSize: 4))
        {
            db.Query("SELECT * FROM t").Rows.Should().Equal(tBefore);
            db.Query("SELECT * FROM u").Rows.Should().Equal(uBefore);
        }
    }

    [Fact]
    public void HostileStatements_ShouldOnlyThrowMiniSqlExceptions_AndLeaveEngineUsable()
    {
        using var db = DatabaseEngine.Open(_dbPath, poolSize: 4);
        db.Query("CREATE TABLE t (id INT NOT NULL, s TEXT)");
        db.Query("INSERT INTO t VALUES (1, 'ok')");

        string[] hostile =
        [
            "CREATE TABLE " + new string('x', 70000) + " (id INT)",
            "CREATE TABLE " + new string('y', 5000) + " (id INT)",
            "CREATE TABLE wide (" + string.Join(", ", Enumerable.Range(0, 2000).Select(i => $"c{i} INT")) + ")",
            "INSERT INTO t VALUES (2, '" + new string('z', 70000) + "')",
            "INSERT INTO t VALUES (3, '" + new string('z', 5000) + "')",
            "INSERT INTO t VALUES (4, '\uD800')",
            "UPDATE t SET s = '\uD800'",
            "INSERT INTO t VALUES " + string.Join(", ", Enumerable.Range(0, 5000).Select(i => $"({i + 10}, 'bulk')")),
            "SELECT " + string.Join(", ", Enumerable.Repeat("id", 3000)) + " FROM t",
            "SELECT * FROM t LIMIT 99999999999",
            "SELECT \u0663 FROM t",
            "SELECT id FROM t WHERE s = 'a' || 'b'",
            "SELECT 2147483648 FROM t",
            "SELECT - 2147483648 FROM t",
            "SELECT 99999999999999999999 FROM t",
            "SELECT id / 0 FROM t",
            "SELECT 2147483647 + id FROM t",
            "UPDATE t SET id = 2147483647 + id",
            "DROP TABLE nothing",
            "DELETE FROM nothing",
            "SELECT * FROM t JOIN t ON id = id",
            "SELECT x.* FROM t",
            "INSERT INTO t (id, id) VALUES (1, 2)"
        ];

        foreach (string sql in hostile)
        {
            try
            {
                db.Query(sql);
            }
            catch (MiniSqlException)
            {
                // Типізована помилка рушія: це правильна реакція
            }
            catch (Exception ex)
            {
                string shown = sql.Length > 120 ? sql[..120] + "..." : sql;
                Assert.Fail($"Unexpected {ex.GetType().Name}: {ex.Message}\nSQL: {shown}");
            }
        }

        // Після всіх невдалих інструкцій таблиця ціла, а рядок id = 1 не зачеплений невдалим UPDATE
        db.Query("SELECT id, s FROM t WHERE id = 1").Rows.Should().Equal(T(1, "ok"));
    }

    [Fact]
    public void LongOperatorChainsWithinLimit_ShouldBindAndEvaluateCorrectly()
    {
        using var db = DatabaseEngine.Open(_dbPath);
        db.Query("CREATE TABLE one (x INT)");
        db.Query("INSERT INTO one VALUES (1)");

        string sum = "x" + string.Concat(Enumerable.Repeat(" + 1", 100));
        db.Query($"SELECT {sum} FROM one").Rows.Should().Equal(T(101));

        string anyOf = "x = 0" + string.Concat(Enumerable.Range(2, 60).Select(i => $" OR x = {i}"));
        db.Query($"SELECT x FROM one WHERE {anyOf}").Rows.Should().BeEmpty();
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
