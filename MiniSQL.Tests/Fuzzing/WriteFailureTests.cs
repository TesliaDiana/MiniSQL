using FluentAssertions;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;
using Xunit.Sdk;

namespace MiniSQL.Tests.Fuzzing;

public class WriteFailureTests
{
    private static void Seed(DatabaseEngine db)
    {
        db.Query("CREATE TABLE t (id INT NOT NULL, s TEXT)");

        string pad = new('p', 500);
        var rows = Enumerable.Range(0, 60).Select(i => $"({i}, '{pad}')");
        db.Query("INSERT INTO t VALUES " + string.Join(", ", rows));
        db.Flush();
    }

    private static readonly string[] Workload =
    [
        "INSERT INTO t VALUES (1000, 'new')",
        "UPDATE t SET s = '" + "u" + "' WHERE id < 10",
        "UPDATE t SET s = '" + new string('g', 1500) + "' WHERE id >= 10 AND id < 30",
        "DELETE FROM t WHERE id > 40",
        "SELECT * FROM t ORDER BY id"
    ];

    private static int CountWorkloadWrites()
    {
        var disk = new SpyDisk();
        using var db = DatabaseEngine.Open(disk, poolSize: 3);
        Seed(db);
        int before = disk.WriteCalls;

        foreach (string sql in Workload)
        {
            db.Query(sql);
        }

        return disk.WriteCalls - before;
    }

    private static List<int> ReadIds(DatabaseEngine db) =>
        db.Query("SELECT id FROM t").Rows.Select(r => r[0].AsInt32).ToList();

    [Fact]
    public void WriteFailureAtEveryPosition_ShouldNeverLoseRows_AndNotDuplicateThemOutsideUpdate()
    {
        int totalWrites = CountWorkloadWrites();

        // +10: читання «до» теж можуть витісняти брудні сторінки, тож записів трохи більше
        for (int k = 0; k <= totalWrites + 10; k++)
        {
            var disk = new SpyDisk();
            using var db = DatabaseEngine.Open(disk, poolSize: 3);
            Seed(db);
            int writesLeft = k;

            foreach (string sql in Workload.Where(s => !s.StartsWith("SELECT")))
            {
                disk.FailWritesAfter = null;
                var before = ReadIds(db);
                disk.FailWritesAfter = disk.WriteCalls + writesLeft;

                bool failed = false;
                try
                {
                    db.Query(sql);
                }
                catch (MiniSqlException)
                {
                    failed = true;
                }

                writesLeft = Math.Max(0, disk.FailWritesAfter.Value - disk.WriteCalls);
                disk.FailWritesAfter = null;

                if (!failed)
                {
                    continue;
                }

                var after = ReadIds(db);
                string label = $"k={k}, after a failed '{sql[..Math.Min(30, sql.Length)]}'";

                // Workload: DELETE ... WHERE id > 40, тож рядки з id <= 40 мають вижити
                var mustSurvive = sql.StartsWith("DELETE") ? before.Where(id => id <= 40) : before;
                mustSurvive.Except(after).Should().BeEmpty($"{label}: no row may be lost");

                if (!sql.StartsWith("UPDATE") && before.Count == before.Distinct().Count())
                {
                    after.Should().OnlyHaveUniqueItems($"{label}: no id may appear twice");
                }
            }
        }
    }

    /// <summary>
    /// Для кожного k збій запису починається з k-го запису сторінки під час інструкцій.
    /// Рушій має кидати лише MiniSqlException і лишатися робочим, коли диск знову справний.
    /// Атомарності немає за дизайном, тож вміст даних не перевіряється.
    /// </summary>
    [Fact]
    public void WriteFailureAtEveryPosition_ShouldOnlyThrowMiniSqlExceptions_AndKeepEngineUsable()
    {
        // Сценарій робить лише ~20 записів сторінок: позиції далі за кінець нічого не перевіряють
        int totalWrites = CountWorkloadWrites();
        totalWrites.Should().BeGreaterThan(10);

        for (int k = 0; k <= totalWrites; k++)
        {
            var disk = new SpyDisk();
            var db = DatabaseEngine.Open(disk, poolSize: 3);

            try
            {
                Seed(db);
                disk.FailWritesAfter = disk.WriteCalls + k;

                foreach (string sql in Workload)
                {
                    try
                    {
                        db.Query(sql);
                    }
                    catch (MiniSqlException)
                    {
                        // Типізована помилка: правильна реакція на збій запису
                    }
                    catch (Exception ex) when (ex is not XunitException)
                    {
                        Assert.Fail($"k={k}: unexpected {ex.GetType().Name}: {ex.Message}\nSQL: {sql}");
                    }
                }

                disk.FailWritesAfter = null;

                // Диск знову справний: рушій не має лишитись із "загубленими" сторінками пулу
                Action usable = () => db.Query("SELECT id FROM t");
                usable.Should().NotThrow($"engine must stay usable after write failure at k={k}");
            }
            finally
            {
                disk.FailWritesAfter = null;
                db.Dispose();
            }

            // Перевідкриття: файл або читається, або дає типізовану помилку
            try
            {
                using var reopened = DatabaseEngine.Open(disk, poolSize: 3);
                reopened.Query("SELECT * FROM t");
            }
            catch (MiniSqlException)
            {
            }
            catch (Exception ex) when (ex is not XunitException)
            {
                Assert.Fail($"k={k}: reopen threw unexpected {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    [Fact]
    public void FileSystemWriteFailure_ShouldReachTheCallerAsIOException()
    {
        var disk = new SpyDisk { FailWritesWithIOException = true };
        using var db = DatabaseEngine.Open(disk, poolSize: 3);
        Seed(db);
        disk.FailWritesAfter = disk.WriteCalls;

        Action act = () => db.Query("UPDATE t SET s = 'u'");

        act.Should().Throw<IOException>();
        disk.FailWritesAfter = null;
    }
}
