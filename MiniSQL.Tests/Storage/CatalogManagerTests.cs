using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public sealed class CatalogManagerTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_catalog_test_{Guid.NewGuid():N}.db");

    private static Schema UsersSchema => new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("email", DataType.String, IsNullable: false),
        new ColumnDef("age", DataType.Int32, IsNullable: true)
    ]);

    private static Schema OrdersSchema => new([
        new ColumnDef("order_id", DataType.Int32, IsNullable: false),
        new ColumnDef("user_id", DataType.Int32, IsNullable: false),
        new ColumnDef("note", DataType.String, IsNullable: true)
    ]);

    [Fact]
    public void CreateGetAndDropTable_ShouldManageCaseInsensitiveTableNames()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);

        var meta = catalog.CreateTable("Users", UsersSchema);
        meta.Name.Should().Be("Users");
        meta.FirstPageId.Should().BeGreaterThan(CatalogManager.CatalogPageId);

        catalog.TableExists("users").Should().BeTrue();
        catalog.GetTable("USERS").FirstPageId.Should().Be(meta.FirstPageId);

        Action duplicate = () => catalog.CreateTable("users", UsersSchema);
        duplicate.Should().Throw<ExecutionException>().WithMessage("*already exists*");

        catalog.DropTable("USERS");
        catalog.TableExists("Users").Should().BeFalse();

        Action dropMissing = () => catalog.DropTable("Users");
        dropMissing.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
    }

    [Fact]
    public void Persistence_TablesSchemasAndRows_ShouldSurviveDatabaseCloseAndReopen()
    {
        // Сесія 1: створюємо БД, 2 таблиці, вставляємо дані (з переходом на кілька сторінок) та закриваємо
        {
            using var disk = new DiskStorageManager(_tempDbPath);
            using var pool = new BufferPoolManager(disk, poolSize: 4);
            var catalog = CatalogManager.CreateNew(pool);

            catalog.CreateTable("users", UsersSchema);
            catalog.CreateTable("orders", OrdersSchema);

            var usersHeap = catalog.OpenTableHeap("users");
            for (int i = 1; i <= 50; i++)
            {
                usersHeap.InsertTuple(new Tuple([i, $"user{i}@example.com", i % 2 == 0 ? i + 18 : DataValue.Null]));
            }

            var ordersHeap = catalog.OpenTableHeap("orders");
            ordersHeap.InsertTuple(new Tuple([100, 1, "Термінове замовлення 📦"]));
            ordersHeap.InsertTuple(new Tuple([101, 2, DataValue.Null]));
        }

        // Сесія 2: відкриваємо той самий файл із нуля та перевіряємо відновлення каталогу й усіх рядків
        {
            using var disk = new DiskStorageManager(_tempDbPath);
            using var pool = new BufferPoolManager(disk, poolSize: 4);
            var catalog = CatalogManager.LoadExisting(pool);

            catalog.GetAllTables().Should().HaveCount(2);

            var usersMeta = catalog.GetTable("users");
            usersMeta.Schema.Count.Should().Be(3);
            usersMeta.Schema[0].Should().Be(new ColumnDef("id", DataType.Int32, IsNullable: false));
            usersMeta.Schema[2].Should().Be(new ColumnDef("age", DataType.Int32, IsNullable: true));

            var usersRows = catalog.OpenTableHeap("users").Scan().Select(x => x.Tuple).ToList();
            usersRows.Should().HaveCount(50);
            usersRows[0][1].AsString.Should().Be("user1@example.com");
            usersRows[0][2].IsNull.Should().BeTrue();
            usersRows[1][2].AsInt32.Should().Be(20);

            var ordersRows = catalog.OpenTableHeap("orders").Scan().Select(x => x.Tuple).ToList();
            ordersRows.Should().HaveCount(2);
            ordersRows[0][2].AsString.Should().Be("Термінове замовлення 📦");
            ordersRows[1][2].IsNull.Should().BeTrue();
        }
    }

    [Fact]
    public void LoadExisting_ShouldThrowCorruptedPageException_WhenPage0HeaderIsCorrupted()
    {
        {
            using var disk = new DiskStorageManager(_tempDbPath);
            using var pool = new BufferPoolManager(disk, poolSize: 2);
            var catalog = CatalogManager.CreateNew(pool);
            catalog.CreateTable("users", UsersSchema);
        }

        // Псуємо Magic Bytes на початку файлу (Page 0)
        using (var fs = new FileStream(_tempDbPath, FileMode.Open, FileAccess.Write))
        {
            fs.Write("XXXX"u8);
        }

        using var disk2 = new DiskStorageManager(_tempDbPath);
        using var pool2 = new BufferPoolManager(disk2, poolSize: 2);

        Action act = () => CatalogManager.LoadExisting(pool2);
        act.Should().Throw<CorruptedPageException>().WithMessage("*magic header*");
    }

    [Fact]
    public void CreateTable_ShouldRollbackInMemoryState_WhenCatalogExceedsPage0Capacity()
    {
        using var disk = new DiskStorageManager(_tempDbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 4);
        var catalog = CatalogManager.CreateNew(pool);

        // Створюємо таблицю з величезною кількістю колонок, яка переповнить 4096 байт Page 0
        var hugeColumns = Enumerable.Range(0, 300)
            .Select(i => new ColumnDef($"very_long_column_name_{i:D3}", DataType.String, IsNullable: true))
            .ToArray();
        var hugeSchema = new Schema([.. hugeColumns]);

        Action act = () => catalog.CreateTable("too_wide", hugeSchema);
        act.Should().Throw<StorageException>().WithMessage("*Page 0 capacity*");

        // Стан каталогу не повинен зламатися — таблиці в ньому немає
        catalog.TableExists("too_wide").Should().BeFalse();
        catalog.GetAllTables().Should().BeEmpty();
    }

    public void Dispose()
    {
        if (File.Exists(_tempDbPath))
        {
            File.Delete(_tempDbPath);
        }
    }
}
