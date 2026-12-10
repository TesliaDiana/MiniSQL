using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Execution;

public sealed class SelectPlannerTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_planner_{Guid.NewGuid():N}.db");

    private readonly DiskStorageManager _disk;
    private readonly BufferPoolManager _pool;
    private readonly CatalogManager _catalog;
    private readonly Binder _binder;
    private readonly SelectPlanner _planner;

    public SelectPlannerTests()
    {
        _disk = new DiskStorageManager(_dbPath);
        _pool = new BufferPoolManager(_disk, poolSize: 4);
        _catalog = CatalogManager.CreateNew(_pool);
        _binder = new Binder(_catalog);
        _planner = new SelectPlanner(_catalog);

        SeedData();
    }

    private static Tuple T(params DataValue[] values) => new(values);

    private void SeedData()
    {
        _catalog.CreateTable("users", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("name", DataType.String, IsNullable: false),
            new ColumnDef("age", DataType.Int32, IsNullable: true)
        ]));

        _catalog.CreateTable("orders", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("user_id", DataType.Int32, IsNullable: false),
            new ColumnDef("total", DataType.Double, IsNullable: true)
        ]));

        _catalog.CreateTable("payments", new Schema(
        [
            new ColumnDef("order_id", DataType.Int32, IsNullable: false),
            new ColumnDef("method", DataType.String, IsNullable: false)
        ]));

        // Навмисно не в порядку жодного ORDER BY цього файлу: інакше тести не побачать, чи Sort виконався
        var users = _catalog.OpenTableHeap("users");
        users.InsertTuple(T(3, "Cid", 25));
        users.InsertTuple(T(1, "Ann", 30));
        users.InsertTuple(T(2, "Bob", DataValue.Null));

        var orders = _catalog.OpenTableHeap("orders");
        orders.InsertTuple(T(12, 2, DataValue.Null));
        orders.InsertTuple(T(11, 1, 20.0));
        orders.InsertTuple(T(14, 7, 1.0)); // користувача 7 не існує
        orders.InsertTuple(T(10, 1, 99.5));
        orders.InsertTuple(T(13, 3, 5.0));

        var payments = _catalog.OpenTableHeap("payments");
        payments.InsertTuple(T(10, "card"));
        payments.InsertTuple(T(12, "cash"));
        payments.InsertTuple(T(13, "card"));
    }

    private List<Tuple> Run(string sql)
    {
        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(Parser.Parse(sql)));
        return _planner.Build(bound).ReadAll();
    }

    [Fact]
    public void Select_Star_ShouldReturnAllRowsInInsertionOrder()
    {
        Run("SELECT * FROM users").Should().Equal(
            T(3, "Cid", 25),
            T(1, "Ann", 30),
            T(2, "Bob", DataValue.Null));
    }

    [Fact]
    public void Select_WhereIsNotNullWithOrderByDesc_ShouldFilterAndSort()
    {
        Run("SELECT * FROM users WHERE age IS NOT NULL ORDER BY age DESC").Should().Equal(
            T(1, "Ann", 30),
            T(3, "Cid", 25));
    }

    [Fact]
    public void Select_ExpressionWithAliasInOrderBy_ShouldProjectAndSortNullsFirst()
    {
        Run("SELECT name, age + 1 AS next_age FROM users ORDER BY next_age").Should().Equal(
            T("Bob", DataValue.Null),
            T("Cid", 26),
            T("Ann", 31));
    }

    [Fact]
    public void Select_LimitZero_ShouldReturnNoRows()
    {
        Run("SELECT * FROM users LIMIT 0").Should().BeEmpty();
    }

    [Fact]
    public void Select_InnerJoinWithWhereAndOrderBy_ShouldMatchRowsAcrossTables()
    {
        // Замовлення з total = NULL відкидається умовою WHERE, замовлення неіснуючого користувача — JOIN-ом
        const string sql = """
            SELECT users.name, orders.total
            FROM users
            INNER JOIN orders ON users.id = orders.user_id
            WHERE orders.total > 10
            ORDER BY orders.total DESC
            """;

        Run(sql).Should().Equal(
            T("Ann", 99.5),
            T("Ann", 20.0));
    }

    [Fact]
    public void Select_InnerJoinWithLimitAndOffset_ShouldPageSortedResult()
    {
        // Після JOIN залишаються замовлення 10, 11, 12, 13
        const string sql = """
            SELECT orders.id
            FROM users
            JOIN orders ON users.id = orders.user_id
            ORDER BY orders.id
            LIMIT 2 OFFSET 1
            """;

        Run(sql).Should().Equal(T(11), T(12));
    }

    [Fact]
    public void Select_ThreeTableJoin_ShouldChainJoinsLeftToRight()
    {
        const string sql = """
            SELECT users.name, payments.method
            FROM users
            JOIN orders ON users.id = orders.user_id
            JOIN payments ON orders.id = payments.order_id
            ORDER BY users.name
            """;

        Run(sql).Should().Equal(
            T("Ann", "card"),
            T("Bob", "cash"),
            T("Cid", "card"));
    }

    [Fact]
    public void Select_StarOverJoin_ShouldReturnColumnsOfBothTables()
    {
        var rows = Run("SELECT * FROM users JOIN orders ON users.id = orders.user_id");

        rows.Should().HaveCount(4);
        rows.Should().OnlyContain(r => r.Length == 6);
    }

    [Fact]
    public void Build_NullStatement_ShouldThrowArgumentNullException()
    {
        Action act = () => _planner.Build(null!);

        act.Should().Throw<ArgumentNullException>();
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
