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
}
