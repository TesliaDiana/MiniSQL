using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;
using Xunit.Sdk;

namespace MiniSQL.Tests.Fuzzing;

[Trait("Category", "Slow")]
public sealed class DatabaseFileFuzzTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_filefuzz_{Guid.NewGuid():N}.db");

    private byte[] BuildValidDatabase()
    {
        using (var db = DatabaseEngine.Open(_dbPath, poolSize: 8))
        {
            db.Query("CREATE TABLE t (id INT NOT NULL, label TEXT, score DOUBLE)");
            db.Query("CREATE TABLE u (id INT NOT NULL, t_id INT)");

            string pad = new('x', 40);
            var tRows = Enumerable.Range(0, 300).Select(i => $"({i}, 'label {i} {pad}', {i}.5)");
            var uRows = Enumerable.Range(0, 150).Select(i => $"({i}, {i % 300})");

            db.Query("INSERT INTO t VALUES " + string.Join(", ", tRows));
            db.Query("INSERT INTO u VALUES " + string.Join(", ", uRows));
        }

        byte[] bytes = File.ReadAllBytes(_dbPath);
        File.Delete(_dbPath);
        return bytes;
    }

    private static byte[] Mutate(byte[] original, Random rng)
    {
        byte[] data = (byte[])original.Clone();
        int pageSize = EngineConstants.PageSize;
        int pages = data.Length / pageSize;

        switch (rng.Next(6))
        {
            case 0: // біти навмання по файлу
                for (int i = rng.Next(1, 9); i > 0; i--)
                {
                    data[rng.Next(data.Length)] ^= (byte)(1 << rng.Next(8));
                }

                return data;

            case 1: // біти у заголовках сторінок та першому слоті
                for (int i = rng.Next(1, 9); i > 0; i--)
                {
                    int pos = rng.Next(pages) * pageSize + rng.Next(0, 64);
                    data[pos] ^= (byte)(1 << rng.Next(8));
                }

                return data;

            case 2: // сторінка заповнена випадковими байтами
                rng.NextBytes(data.AsSpan(rng.Next(pages) * pageSize, pageSize));
                return data;

            case 3: // сторінка обнулена
                data.AsSpan(rng.Next(pages) * pageSize, pageSize).Clear();
                return data;

            case 4: // дві сторінки міняються місцями
            {
                if (pages < 2)
                {
                    return data;
                }

                int first = rng.Next(pages);
                int second = (first + 1 + rng.Next(pages - 1)) % pages;
                var a = data.AsSpan(first * pageSize, pageSize);
                var b = data.AsSpan(second * pageSize, pageSize);

                byte[] temp = a.ToArray();
                b.CopyTo(a);
                temp.CopyTo(b);
                return data;
            }

            default: // файл обрізається до меншої кількості цілих сторінок
                return pages < 2 ? data : data[..(rng.Next(1, pages) * pageSize)];
        }
    }

    private static void TryQuery(DatabaseEngine db, string sql)
    {
        try
        {
            db.Query(sql);
        }
        catch (MiniSqlException)
        {
            // Типізована помилка: правильна реакція на пошкоджені дані
        }
    }

    private static void ExerciseDatabase(DatabaseEngine db)
    {
        foreach (string name in db.GetTables().Select(t => t.Name).ToList())
        {
            TryQuery(db, $"SELECT * FROM {name}");
        }

        TryQuery(db, "SELECT * FROM t JOIN u ON t.id = u.t_id ORDER BY t.id LIMIT 20");
        TryQuery(db, "INSERT INTO t VALUES (-1, 'fuzz', 0.5)");
        TryQuery(db, "UPDATE t SET score = score + 1 WHERE id < 10");
        TryQuery(db, "DELETE FROM u WHERE id > 100");
    }

    [Fact]
    public void Fuzzing_MutatedDatabaseFiles_ShouldOnlyProduceMiniSqlExceptions()
    {
        byte[] valid = BuildValidDatabase();
        var rng = new Random(9001);
        int opened = 0;

        for (int round = 0; round < 300; round++)
        {
            File.WriteAllBytes(_dbPath, Mutate(valid, rng));
            DatabaseEngine? db = null;

            try
            {
                db = DatabaseEngine.Open(_dbPath, poolSize: 4);
                opened++;
                ExerciseDatabase(db);
            }
            catch (MiniSqlException)
            {
                // Файл відхилено при відкритті: допустимо
            }
            catch (Exception ex) when (ex is not XunitException)
            {
                Assert.Fail($"Round {round}: unexpected {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            }
            finally
            {
                try
                {
                    db?.Dispose();
                }
                catch (MiniSqlException)
                {
                }
            }
        }

        // Зміни в сторінках даних не чіпають каталог, тож багато файлів має відкритися
        opened.Should().BeGreaterThan(30);
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
