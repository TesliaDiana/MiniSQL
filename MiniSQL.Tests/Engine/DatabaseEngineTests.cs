using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;

namespace MiniSQL.Tests.Engine;

public sealed class DatabaseEngineTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_engine_{Guid.NewGuid():N}.db");

    private const string JoinQuery = """
        SELECT users.name, orders.total
        FROM users
        INNER JOIN orders ON users.id = orders.user_id
        WHERE orders.total > 5
        ORDER BY orders.total DESC
        LIMIT 2
        """;

    private DatabaseEngine OpenDb(int poolSize = 16) => DatabaseEngine.Open(_dbPath, poolSize);

    private static Tuple T(params DataValue[] values) => new(values);

    private static void SeedUsersAndOrders(DatabaseEngine db)
    {
        db.Query("CREATE TABLE users (id INT NOT NULL, name VARCHAR(50) NOT NULL, age INT)");
        db.Query("CREATE TABLE orders (id INT NOT NULL, user_id INT NOT NULL, total DOUBLE)");
        db.Query("INSERT INTO users VALUES (1, 'Ann', 30), (2, 'Bob', NULL), (3, 'Cid', 25)");
        db.Query("INSERT INTO orders VALUES (10, 1, 99.5), (11, 1, 20), (12, 2, NULL), (13, 3, 5.5), (14, 7, 1.0)");
    }

    // ---------- Сценарій «Повний цикл» із дизайн-документа (розділ 7.5) ----------

    [Fact]
    public void FullCycle_TwoTablesJoinWhereOrderLimit_ShouldSurviveCloseAndReopen()
    {
        var expected = new[] { T("Ann", 99.5), T("Ann", 20.0) };

        using (var db = OpenDb())
        {
            SeedUsersAndOrders(db);

            var result = db.Query(JoinQuery);

            result.IsQuery.Should().BeTrue();
            result.Schema!.Columns.Select(c => c.Name).Should().Equal("name", "total");
            result.Rows.Should().Equal(expected);
        }

        using (var db = OpenDb())
        {
            db.GetTables().Select(t => t.Name).Should().BeEquivalentTo(new[] { "users", "orders" });
            db.Query(JoinQuery).Rows.Should().Equal(expected);

            db.Query("SELECT * FROM users").Rows.Should().Equal(
                T(1, "Ann", 30),
                T(2, "Bob", DataValue.Null),
                T(3, "Cid", 25));
        }
    }

    [Fact]
    public void Query_Results_ShouldDescribeCommandsAndQueries()
    {
        using var db = OpenDb();

        var create = db.Query("CREATE TABLE t (id INT NOT NULL)");
        create.IsQuery.Should().BeFalse();
        create.Schema.Should().BeNull();
        create.Message.Should().Contain("created");

        db.Query("INSERT INTO t VALUES (1), (2), (3)").RowsAffected.Should().Be(3);
        db.Query("UPDATE t SET id = id + 10 WHERE id > 1").RowsAffected.Should().Be(2);
        db.Query("DELETE FROM t WHERE id = 1").RowsAffected.Should().Be(1);

        var select = db.Query("SELECT id FROM t ORDER BY id");
        select.IsQuery.Should().BeTrue();
        select.Rows.Should().Equal(T(12), T(13));
        select.Message.Should().Contain("2 row(s)");
        select.RowsAffected.Should().Be(0);
    }

    [Fact]
    public void Query_CommandMessages_ShouldNameTheTableAndTheRowCount()
    {
        using var db = OpenDb();

        db.Query("CREATE TABLE t (id INT NOT NULL)").Message.Should().Be("Table 't' created.");
        db.Query("INSERT INTO t VALUES (1), (2)").Message.Should().Be("2 row(s) inserted.");
        db.Query("UPDATE t SET id = id + 1").Message.Should().Be("2 row(s) updated.");
        db.Query("DELETE FROM t WHERE id = 2").Message.Should().Be("1 row(s) deleted.");
        db.Query("DROP TABLE t").Message.Should().Be("Table 't' dropped.");
    }

    [Fact]
    public void Dispose_CalledTwice_ShouldDisposeTheDiskOnlyOnce()
    {
        var disk = new SpyDisk();
        var db = DatabaseEngine.Open(disk, poolSize: 4);

        db.Dispose();
        db.Dispose();

        disk.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public void DataChanges_ShouldPersistAcrossReopen_ForUpdateDeleteAndDrop()
    {
        using (var db = OpenDb())
        {
            db.Query("CREATE TABLE keep (id INT NOT NULL, v INT)");
            db.Query("CREATE TABLE gone (id INT)");
            db.Query("INSERT INTO keep VALUES (1, 10), (2, 20), (3, 30)");
            db.Query("UPDATE keep SET v = v * 2 WHERE id = 2");
            db.Query("DELETE FROM keep WHERE id = 3");
            db.Query("DROP TABLE gone");
        }

        using (var db = OpenDb())
        {
            db.GetTables().Select(t => t.Name).Should().Equal("keep");
            db.Query("SELECT id, v FROM keep ORDER BY id").Rows.Should().Equal(T(1, 10), T(2, 40));
        }
    }

    [Fact]
    public void LargeTable_ShouldSpanManyPagesAndSurviveReopenWithTinyBufferPool()
    {
        string pad = new('p', 200);
        string values = string.Join(", ", Enumerable.Range(1, 300).Select(i => $"({i}, '{pad}')"));

        using (var db = OpenDb(poolSize: 4))
        {
            db.Query("CREATE TABLE big (id INT NOT NULL, payload VARCHAR NOT NULL)");
            db.Query($"INSERT INTO big VALUES {values}").RowsAffected.Should().Be(300);
        }

        using (var db = OpenDb(poolSize: 4))
        {
            db.Query("SELECT id FROM big").Rows.Should().HaveCount(300);

            db.Query("SELECT id FROM big WHERE id > 295 ORDER BY id").Rows.Should().Equal(
                T(296), T(297), T(298), T(299), T(300));
        }
    }

    [Fact]
    public void Reopen_OfDatabaseWithoutTables_ShouldKeepWorking()
    {
        using (var db = OpenDb())
        {
            db.GetTables().Should().BeEmpty();
        }

        using (var db = OpenDb())
        {
            db.GetTables().Should().BeEmpty();
            db.Query("CREATE TABLE t (id INT NOT NULL)");
        }

        using (var db = OpenDb())
        {
            db.GetTables().Select(t => t.Name).Should().Equal("t");
        }
    }

    // ---------- Скрипти ----------

    [Fact]
    public void ExecuteScript_ShouldRunStatementsInOrder()
    {
        using var db = OpenDb();

        var results = db.ExecuteScript(
            "CREATE TABLE s (id INT); INSERT INTO s VALUES (1); INSERT INTO s VALUES (2); SELECT * FROM s;");

        results.Should().HaveCount(4);
        results[3].Rows.Should().Equal(T(1), T(2));
    }

    [Fact]
    public void ExecuteScript_WithSyntaxErrorInLaterStatement_ShouldExecuteNothing()
    {
        using var db = OpenDb();

        Action act = () => db.ExecuteScript("CREATE TABLE z (id INT); SELEC");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Unexpected token 'SELEC'*");
        db.GetTables().Should().BeEmpty();
    }

    [Fact]
    public void ExecuteScript_WithCallback_ShouldDeliverResultsBeforeLaterRuntimeError()
    {
        using var db = OpenDb();
        var delivered = new List<QueryResult>();

        Action act = () => db.ExecuteScript(
            "CREATE TABLE a (id INT); INSERT INTO a VALUES (1); SELECT * FROM ghost;", delivered.Add);

        act.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
        delivered.Should().HaveCount(2);
        db.Query("SELECT * FROM a").Rows.Should().Equal(T(1));
    }

    [Fact]
    public void Open_OnFileWithMisalignedSize_ShouldReleaseTheFileHandle()
    {
        File.WriteAllBytes(_dbPath, new byte[100]);

        Action open = () => DatabaseEngine.Open(_dbPath);
        open.Should().Throw<CorruptedPageException>().WithMessage("*size (100 bytes) is not aligned*");

        // Якщо дескриптор не звільнено, повторне ексклюзивне відкриття впаде (і на Linux, і на Windows)
        Action reopen = () => new FileStream(_dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
        reopen.Should().NotThrow();
    }

    // ---------- Помилки ----------

    [Fact]
    public void Errors_ShouldThrowTypedExceptionsAndLeaveEngineUsable()
    {
        using var db = OpenDb();
        db.Query("CREATE TABLE t (id INT NOT NULL)");

        Action syntax = () => db.Query("SELEC * FROM t");
        Action missingTable = () => db.Query("SELECT * FROM ghost");
        Action duplicate = () => db.Query("CREATE TABLE t (id INT)");
        Action typeMismatch = () => db.Query("INSERT INTO t VALUES ('text')");

        syntax.Should().Throw<SqlSyntaxException>();
        missingTable.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
        duplicate.Should().Throw<ExecutionException>().WithMessage("*already exists*");
        typeMismatch.Should().Throw<ExecutionException>().WithMessage("*Type mismatch*");

        db.Query("INSERT INTO t VALUES (1)").RowsAffected.Should().Be(1);
        db.Query("SELECT * FROM t").Rows.Should().Equal(T(1));
    }

    [Fact]
    public void DropTable_ThenRecreateWithOtherSchema_ShouldStartEmpty()
    {
        using var db = OpenDb();
        db.Query("CREATE TABLE d (id INT)");
        db.Query("INSERT INTO d VALUES (1)");
        db.Query("DROP TABLE d");

        Action select = () => db.Query("SELECT * FROM d");
        select.Should().Throw<ExecutionException>().WithMessage("*Table 'd' does not exist*");

        db.Query("CREATE TABLE d (name TEXT)");
        db.Query("SELECT * FROM d").Rows.Should().BeEmpty();

        db.Query("INSERT INTO d VALUES ('x')");
        db.Query("SELECT name FROM d").Rows.Should().Equal(T("x"));
    }

    // ---------- Життєвий цикл ----------

    [Fact]
    public void Open_OnCorruptedFile_ShouldThrowCorruptedPageExceptionAndReleaseFileHandle()
    {
        File.WriteAllBytes(_dbPath, new byte[EngineConstants.PageSize]);

        Action open = () => DatabaseEngine.Open(_dbPath);
        open.Should().Throw<CorruptedPageException>().WithMessage("*magic header*");

        // File.Delete на Linux успішний і для відкритого файлу, тому перевіряємо ексклюзивним відкриттям
        Action reopen = () => new FileStream(_dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
        reopen.Should().NotThrow();
    }

    [Fact]
    public void Dispose_ShouldBeIdempotentAndBlockFurtherUse()
    {
        var db = OpenDb();
        db.Dispose();
        db.Dispose();

        Action query = () => db.Query("SELECT 1 FROM t");
        query.Should().Throw<ObjectDisposedException>();
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public void Open_OnNewFile_ShouldWriteCatalogHeaderImmediately()
    {
        var disk = new InMemoryDiskManager();
        using var db = DatabaseEngine.Open(disk, poolSize: 4);

        // Другий пул читає лише те, що вже лежить на "диску", без Flush і Dispose першого рушія
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        Action act = () => CatalogManager.LoadExisting(pool);

        act.Should().NotThrow();
    }
    
    [Fact]
    public void Flush_ShouldWriteDirtyPagesToDiskWithoutClosingTheEngine()
    {
        var disk = new SpyDisk();
        using var db = DatabaseEngine.Open(disk, poolSize: 8);
        db.Query("CREATE TABLE t (id INT)");
        int writesBefore = disk.WriteCalls;

        db.Flush();

        disk.WriteCalls.Should().BeGreaterThan(writesBefore);
    }

    [Fact]
    public void Open_WhenInitialFlushFails_ShouldStillDisposeDiskAndRethrowFirstError()
    {
        var disk = new SpyDisk { FailWritesAfter = 0 };

        Action open = () => DatabaseEngine.Open(disk, poolSize: 4);

        open.Should().Throw<StorageException>().WithMessage("*injected write failure*");
        disk.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void Open_WhenFileIsHeldByAnotherEngine_ShouldThrowIOExceptionAndNotMiniSqlException()
    {
        using var first = OpenDb();

        Action second = () => DatabaseEngine.Open(_dbPath);

        second.Should().Throw<IOException>();
    }
}
