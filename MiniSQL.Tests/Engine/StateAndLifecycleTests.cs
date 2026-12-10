using FluentAssertions;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;
using MiniSQL.Tests.Fuzzing;
using MiniSQL.Core.Common;

namespace MiniSQL.Tests.Engine;

public sealed class StateAndLifecycleTests
{
    private static Tuple T(params DataValue[] values) => new(values);

    // Не пускає стару підказку хвоста до нової таблиці з тим самим іменем
    [Fact]
    public void DropAndRecreateSameName_InsertAfterwards_ShouldLandInNewTable()
    {
        using var db = DatabaseEngine.Open(new SpyDisk(), poolSize: 16);
        db.Query("CREATE TABLE t (a INT)");
        db.Query("INSERT INTO t VALUES (1)");
        db.Query("DROP TABLE t");
        db.Query("CREATE TABLE t (a INT)");
        db.Query("INSERT INTO t VALUES (2)");

        db.Query("SELECT a FROM t").Rows.Should().Equal(T(2));
    }

    // Виправлення phantom table: CatalogManager.CreateTable прибирає запис, якщо сторінку не виділено
    [Fact]
    public void CreateTable_WhenPageAllocationFails_ShouldLeaveNoTableBehind()
    {
        var disk = new SpyDisk();
        using var db = DatabaseEngine.Open(disk, poolSize: 8);
        disk.FailAllocate = true;

        Action create = () => db.Query("CREATE TABLE u (id INT NOT NULL)");

        create.Should().Throw<StorageException>().WithMessage("*injected allocation failure*");
        disk.FailAllocate = false;
        db.GetTables().Should().BeEmpty();

        db.Query("CREATE TABLE u (id INT NOT NULL)");
        db.Query("INSERT INTO u VALUES (1)");
        db.Query("SELECT id FROM u").Rows.Should().Equal(T(1));
    }

    // Обіцянка design doc 2.5: UPDATE спершу вставляє нову копію, лише потім видаляє стару
    [Fact]
    public void Update_WhenRowMustMoveAndPageAllocationFails_ShouldKeepTheOldRow()
    {
        var disk = new SpyDisk();
        using var db = DatabaseEngine.Open(disk, poolSize: 16);
        db.Query("CREATE TABLE h (id INT NOT NULL, s TEXT)");
        string pad = new('p', 300); // 12 рядків по ~311 байт заповнюють першу сторінку
        db.Query("INSERT INTO h VALUES " +
                 string.Join(", ", Enumerable.Range(1, 12).Select(i => $"({i}, '{pad}')")));
        disk.FailAllocate = true;

        Action update = () => db.Query($"UPDATE h SET s = '{new string('g', 700)}' WHERE id = 1");

        update.Should().Throw<StorageException>().WithMessage("*injected allocation failure*");
        disk.FailAllocate = false;
        db.Query("SELECT id FROM h ORDER BY id").Rows.Select(r => r[0].AsInt32)
            .Should().Equal(Enumerable.Range(1, 12));
    }
}
