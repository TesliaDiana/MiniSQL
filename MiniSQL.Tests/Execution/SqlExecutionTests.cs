using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Execution;

public sealed class SqlExecutionTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_write_{Guid.NewGuid():N}.db");

    private readonly DiskStorageManager _disk;
    private readonly BufferPoolManager _pool;
    private readonly CatalogManager _catalog;
    private readonly Binder _binder;
    private readonly SelectPlanner _planner;
    private readonly CreateTableExecutor _create;
    private readonly DropTableExecutor _drop;
    private readonly InsertExecutor _insert;
    private readonly UpdateExecutor _update;
    private readonly DeleteExecutor _delete;

    public SqlExecutionTests()
    {
        _disk = new DiskStorageManager(_dbPath);
        _pool = new BufferPoolManager(_disk, poolSize: 8);
        _catalog = CatalogManager.CreateNew(_pool);
        _binder = new Binder(_catalog);
        _planner = new SelectPlanner(_catalog);
        _create = new CreateTableExecutor(_catalog);
        _drop = new DropTableExecutor(_catalog);
        _insert = new InsertExecutor(_catalog);
        _update = new UpdateExecutor(_catalog);
        _delete = new DeleteExecutor(_catalog);
    }

    private static Tuple T(params DataValue[] values) => new(values);

    /// <summary>Виконує DDL/DML і повертає кількість зачеплених рядків (0 для DDL).</summary>
    private int Exec(string sql)
    {
        switch (_binder.Bind(Parser.Parse(sql)))
        {
            case BoundCreateTableStatement create:
                _create.Execute(create);
                return 0;
            case BoundDropTableStatement drop:
                _drop.Execute(drop);
                return 0;
            case BoundInsertStatement insert:
                return _insert.Execute(insert);
            case BoundUpdateStatement update:
                return _update.Execute(update);
            case BoundDeleteStatement delete:
                return _delete.Execute(delete);
            default:
                throw new InvalidOperationException($"Not a write statement: {sql}");
        }
    }

    private List<Tuple> Select(string sql)
    {
        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(Parser.Parse(sql)));
        return _planner.Build(bound).ReadAll();
    }

    // ---------- CREATE / DROP ----------

    [Fact]
    public void CreateAndDropTable_ShouldRegisterAndRemoveTableInCatalog()
    {
        Exec("CREATE TABLE d (id INT)");
        _catalog.TableExists("d").Should().BeTrue();
        Select("SELECT * FROM d").Should().BeEmpty();

        Exec("DROP TABLE d");
        _catalog.TableExists("d").Should().BeFalse();
    }

    [Fact]
    public void Select_ChainedEqualityAndOrdering_ShouldMatchSqliteReading()
    {
        Exec("CREATE TABLE b (id INT NOT NULL, x BOOL, y BOOL, z BOOL)");
        Exec("INSERT INTO b VALUES (0, FALSE, FALSE, FALSE), (1, FALSE, FALSE, TRUE), (2, FALSE, TRUE, FALSE), " +
             "(3, FALSE, TRUE, TRUE), (4, TRUE, FALSE, FALSE), (5, TRUE, FALSE, TRUE), " +
             "(6, TRUE, TRUE, FALSE), (7, TRUE, TRUE, TRUE)");

        Select("SELECT id FROM b WHERE x = y < z ORDER BY id").Should().Equal(T(0), T(2), T(3), T(5));

        Exec("CREATE TABLE f (id INT NOT NULL, f BOOL, n INT)");
        Exec("INSERT INTO f VALUES (1, TRUE, 5), (2, FALSE, 5), (3, TRUE, 0), (4, FALSE, 0)");
        Select("SELECT id FROM f WHERE f = n > 1 ORDER BY id").Should().Equal(T(1), T(4));
    }

    [Fact]
    public void Select_OrderBySignedPosition_ShouldRejectNegativeAndTreatPlusAsPosition()
    {
        Exec("CREATE TABLE sp (a INT, b INT)");
        Exec("INSERT INTO sp VALUES (1, 30), (2, 10), (3, 20)");

        Action negative = () => Select("SELECT b FROM sp ORDER BY -1");
        Action plusZero = () => Select("SELECT b FROM sp ORDER BY +0");
        Action plusTooLarge = () => Select("SELECT b FROM sp ORDER BY +99");

        negative.Should().Throw<ExecutionException>().WithMessage("*ORDER BY position -1*");
        plusZero.Should().Throw<ExecutionException>().WithMessage("*ORDER BY position 0*");
        plusTooLarge.Should().Throw<ExecutionException>().WithMessage("*ORDER BY position 99*");
        Select("SELECT b FROM sp ORDER BY +1").Should().Equal(T(10), T(20), T(30));
    }

    [Fact]
    public void Select_OrderByPositionOverStar_ShouldUseExpandedColumns()
    {
        Exec("CREATE TABLE ps (a INT, b INT)");
        Exec("INSERT INTO ps VALUES (1, 30), (2, 10), (3, 20)");

        Select("SELECT * FROM ps ORDER BY 2").Should().Equal(T(2, 10), T(3, 20), T(1, 30));
        Select("SELECT ps.* FROM ps ORDER BY 2 DESC").Should().Equal(T(1, 30), T(3, 20), T(2, 10));
    }

    [Fact]
    public void Select_LimitWithoutOrderBy_ShouldStopScanningBeforeALaterFailingRow()
    {
        Exec("CREATE TABLE lz (a INT)");
        Exec("INSERT INTO lz VALUES (5), (0)");

        Select("SELECT a FROM lz WHERE 10 / a > 0 LIMIT 1").Should().Equal(T(5));
    }

    [Fact]
    public void Identifiers_WithUnderscoreAndDigits_ShouldWorkInDdlAndQueries()
    {
        Exec("CREATE TABLE t_1 (_id INT NOT NULL, col2 INT)");
        Exec("INSERT INTO t_1 VALUES (1, 2)");

        Select("SELECT _id, col2 FROM t_1").Should().Equal(T(1, 2));
    }

    [Fact]
    public void Where_WithBareNull_ShouldMatchNoRowsInSelectUpdateAndDelete()
    {
        Exec("CREATE TABLE w (a INT)");
        Exec("INSERT INTO w VALUES (1), (2)");

        Select("SELECT a FROM w WHERE NULL").Should().BeEmpty();
        Exec("UPDATE w SET a = 9 WHERE NULL").Should().Be(0);
        Exec("DELETE FROM w WHERE NULL").Should().Be(0);
        Select("SELECT a FROM w ORDER BY a").Should().Equal(T(1), T(2));
    }

    // ---------- INSERT ----------

    [Fact]
    public void Insert_ShouldEvaluateNegativeLiteralsAndWidenIntToDouble()
    {
        Exec("CREATE TABLE m (a INT, b DOUBLE)");

        Exec("INSERT INTO m VALUES (-5, 3), (NULL, -2.5)").Should().Be(2);

        Select("SELECT a, b FROM m").Should().Equal(
            T(-5, 3.0),
            T(DataValue.Null, -2.5));
    }

    [Fact]
    public void Insert_WithColumnListInDifferentOrder_ShouldAlignValuesAndFillMissingWithNull()
    {
        Exec("CREATE TABLE u (id INT NOT NULL, name TEXT, age INT)");

        Exec("INSERT INTO u (name, id) VALUES ('Ann', 1)");

        Select("SELECT * FROM u").Should().Equal(T(1, "Ann", DataValue.Null));
    }

    [Fact]
    public void Insert_WhenSecondRowFailsEvaluation_ShouldInsertNothing()
    {
        Exec("CREATE TABLE a (id INT NOT NULL)");

        Action act = () => Exec("INSERT INTO a VALUES (1), (2147483647 + 1)");

        act.Should().Throw<ExecutionException>().WithMessage("*overflow*");
        Select("SELECT * FROM a").Should().BeEmpty();
    }

    [Fact]
    public void Insert_WhenExpressionEvaluatesToNullForNotNullColumn_ShouldThrowAndInsertNothing()
    {
        Exec("CREATE TABLE a (id INT NOT NULL)");

        Action act = () => Exec("INSERT INTO a VALUES (5), (1 + NULL)");

        act.Should().Throw<ExecutionException>().WithMessage("*cannot be NULL*");
        Select("SELECT * FROM a").Should().BeEmpty();
    }

    // ---------- UPDATE ----------

    [Fact]
    public void Update_ShouldReturnAffectedCountAndPropagateNulls()
    {
        Exec("CREATE TABLE t (id INT NOT NULL, v INT)");
        Exec("INSERT INTO t VALUES (1, 10), (2, 20), (3, 30), (4, NULL), (5, 50)");

        Exec("UPDATE t SET v = v + 1 WHERE id > 2").Should().Be(3);

        Select("SELECT id, v FROM t ORDER BY id").Should().Equal(
            T(1, 10),
            T(2, 20),
            T(3, 31),
            T(4, DataValue.Null),
            T(5, 51));
    }

    [Fact]
    public void Update_ShouldEvaluateAllAssignmentsAgainstOldRowValues()
    {
        Exec("CREATE TABLE sw (a INT, b INT)");
        Exec("INSERT INTO sw VALUES (1, 2)");

        Exec("UPDATE sw SET a = b, b = a");

        Select("SELECT * FROM sw").Should().Equal(T(2, 1));
    }

    [Fact]
    public void Update_WhenAnyRowFailsEvaluation_ShouldLeaveTableUntouched()
    {
        Exec("CREATE TABLE o (id INT NOT NULL, v INT)");
        Exec("INSERT INTO o VALUES (1, 1), (2, 2), (3, 2000000000)");

        Action act = () => Exec("UPDATE o SET v = v * 2");

        act.Should().Throw<ExecutionException>().WithMessage("*overflow*");
        Select("SELECT v FROM o ORDER BY id").Should().Equal(T(1), T(2), T(2000000000));
    }

    [Fact]
    public void Update_WhenRowsGrowAndRelocateToNewPages_ShouldUpdateEachRowExactlyOnce()
    {
        // Регресія для Halloween problem. Спочатку таблиця вже займає багато сторінок:
        // рядок ~1511 байт, по два на сторінку, тож 20 рядків це 10 сторінок у ланцюжку.
        Exec("CREATE TABLE h (id INT NOT NULL, n INT NOT NULL, s VARCHAR NOT NULL)");

        string small = new('a', 1500);
        for (int i = 1; i <= 20; i++)
        {
            Exec($"INSERT INTO h VALUES ({i}, 0, '{small}')");
        }

        // Після UPDATE рядок ~2411 байт: на сторінці вміщується лише один,
        // тож другий переїжджає на пізніші сторінки, які скан ще має відвідати.
        string big = new('z', 2400);
        Exec($"UPDATE h SET n = n + 1, s = '{big}'").Should().Be(20);

        var expected = Enumerable.Range(1, 20).Select(i => T(i, 1)).ToArray();
        Select("SELECT id, n FROM h ORDER BY id").Should().Equal(expected);
        Select("SELECT * FROM h").Should().HaveCount(20);
    }

    [Fact]
    public void Update_WhenRowMovesToLaterExistingPage_ShouldUpdateItExactlyOnce()
    {
        Exec("CREATE TABLE h2 (id INT NOT NULL, n INT NOT NULL, s TEXT NOT NULL)");
        Exec($"INSERT INTO h2 VALUES (1, 0, '{new string('a', 1500)}')");
        Exec($"INSERT INTO h2 VALUES (2, 0, '{new string('b', 2400)}')");
        Exec($"INSERT INTO h2 VALUES (3, 0, '{new string('c', 300)}')"); // на сторінку 1 не влізе, тож іде на сторінку 2

        Exec($"UPDATE h2 SET n = n + 1, s = '{new string('z', 2000)}' WHERE id = 1").Should().Be(1);

        Select("SELECT id, n FROM h2 ORDER BY id").Should().Equal(T(1, 1), T(2, 0), T(3, 0));
    }

    [Fact]
    public void Select_OrderByAliasNamedLikeTableColumn_ShouldSortByAlias()
    {
        Exec("CREATE TABLE al (a INT, b INT)");
        Exec("INSERT INTO al VALUES (1, 30), (2, 10), (3, 20)");

        Select("SELECT b AS a FROM al ORDER BY a").Should().Equal(T(10), T(20), T(30));
    }

    [Fact]
    public void Select_OrderByColumnPosition_ShouldSortByThatResultColumn()
    {
        Exec("CREATE TABLE pos (a INT, b INT)");
        Exec("INSERT INTO pos VALUES (1, 30), (2, 10), (3, 20)");

        Select("SELECT b FROM pos ORDER BY 1").Should().Equal(T(10), T(20), T(30));
        Select("SELECT a, b FROM pos ORDER BY 2 DESC").Should().Equal(T(1, 30), T(3, 20), T(2, 10));

        Action outOfRange = () => Select("SELECT b FROM pos ORDER BY 5");
        outOfRange.Should().Throw<ExecutionException>().WithMessage("*not in select list*");
    }

    [Fact]
    public void QualifiersAliasesAndJoinedColumnLookup_ShouldBeCaseInsensitive()
    {
        Exec("CREATE TABLE users (id INT)");
        Exec("CREATE TABLE orders (user_id INT)");
        Exec("INSERT INTO users VALUES (1)");
        Exec("INSERT INTO orders VALUES (1)");

        Select("SELECT USERS.ID, USER_ID AS X FROM users JOIN ORDERS ON USERS.id = Orders.USER_ID ORDER BY x")
            .Should().Equal(T(1, 1));
        Select("SELECT USERS.* FROM users JOIN orders ON users.id = orders.user_id").Should().Equal(T(1));
    }

    // ---------- DELETE ----------

    [Fact]
    public void Delete_WithWhere_ShouldRemoveOnlyMatchingRows()
    {
        Exec("CREATE TABLE t (id INT NOT NULL, v INT)");
        Exec("INSERT INTO t VALUES (1, 10), (2, NULL), (3, 30), (4, NULL)");

        Exec("DELETE FROM t WHERE v IS NULL").Should().Be(2);

        Select("SELECT id FROM t ORDER BY id").Should().Equal(T(1), T(3));
    }

    [Fact]
    public void Delete_WithoutWhere_ShouldEmptyTableAndAllowReinsertion()
    {
        Exec("CREATE TABLE t (id INT NOT NULL)");
        Exec("INSERT INTO t VALUES (1), (2), (3)");

        Exec("DELETE FROM t").Should().Be(3);
        Select("SELECT * FROM t").Should().BeEmpty();

        Exec("INSERT INTO t VALUES (9)");
        Select("SELECT * FROM t").Should().Equal(T(9));
    }

    [Fact]
    public void Delete_WhenNothingMatches_ShouldReturnZero()
    {
        Exec("CREATE TABLE t (id INT NOT NULL)");
        Exec("INSERT INTO t VALUES (1)");

        Exec("DELETE FROM t WHERE id > 100").Should().Be(0);
        Select("SELECT * FROM t").Should().HaveCount(1);
    }

    public void Dispose()
    {
        _pool.Dispose();
        _disk.Dispose();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
