using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Execution;

public sealed class OperatorTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_ops_{Guid.NewGuid():N}.db");

    // ---------- Хелпери ----------

    private static Tuple T(params DataValue[] values) => new(values);

    private static ListOperator Rows(params Tuple[] rows) => new(rows);

    private static BoundColumnExpression Col(int index, DataType type) => new(index, $"c{index}", type);

    private static BoundLiteralExpression Lit(DataValue value) => new(value);

    private static BoundBinaryExpression Bin(
        BoundExpression left, BinaryOperator op, BoundExpression right, DataType type) =>
        new(left, op, right, type);

    private static List<Tuple> Drain(IPhysicalOperator op)
    {
        var rows = new List<Tuple>();
        Tuple? row;
        while ((row = op.Next()) is not null)
        {
            rows.Add(row);
        }

        return rows;
    }

    private static TableHeap CreateHeap(BufferPoolManager pool, Schema schema) =>
        new(pool, TableHeap.CreateFirstPage(pool), schema);

    private static ListOperator Users() => Rows(T(1, "Ann"), T(2, "Bob"), T(3, "Cid"));

    private static ListOperator Orders() => Rows(T(10, 1), T(11, 1), T(12, 2), T(13, 9));

    // Об'єднаний рядок users(id, name) + orders(order_id, user_id): users.id = 0, orders.user_id = 3
    private static BoundExpression UsersOrdersCondition() =>
        Bin(Col(0, DataType.Int32), BinaryOperator.Equal, Col(3, DataType.Int32), DataType.Boolean);

    [Fact]
    public void Filter_Reset_ShouldReplayTheFilteredRowsFromTheStart()
    {
        var filter = new FilterOperator(Rows(T(1), T(2), T(3)),
            Bin(Col(0, DataType.Int32), BinaryOperator.Greater, Lit(1), DataType.Boolean));

        filter.Open();
        var first = Drain(filter);
        filter.Reset();
        var second = Drain(filter);
        filter.Close();

        first.Select(r => r[0].AsInt32).Should().Equal(2, 3);
        second.Should().Equal(first);
    }

    [Fact]
    public void Projection_Reset_ShouldReplayProjectedRowsFromTheStart()
    {
        var projection = new ProjectionOperator(Rows(T(1), T(2)),
            [Bin(Col(0, DataType.Int32), BinaryOperator.Add, Lit(10), DataType.Int32)]);

        projection.Open();
        var first = Drain(projection);
        projection.Reset();
        var second = Drain(projection);
        projection.Close();

        first.Should().Equal(T(11), T(12));
        second.Should().Equal(first);
    }

    // ---------- FilterOperator ----------

    [Fact]
    public void Filter_ShouldKeepOnlyTrueRows_AndDropFalseAndNullResults()
    {
        var child = Rows(T(1, "a"), T(2, "b"), T(3, DataValue.Null), T(DataValue.Null, "z"));
        var predicate = Bin(Col(0, DataType.Int32), BinaryOperator.Greater, Lit(1), DataType.Boolean);

        var result = new FilterOperator(child, predicate).ReadAll();

        result.Select(r => r[0].AsInt32).Should().Equal(2, 3);
        child.OpenCount.Should().Be(1);
        child.CloseCount.Should().Be(1);
    }

    // ---------- ProjectionOperator ----------

    [Fact]
    public void Projection_ShouldEvaluateExpressionsAndPropagateNulls()
    {
        var child = Rows(T(1, "a"), T(2, DataValue.Null));
        var projection = new ProjectionOperator(child,
        [
            Col(1, DataType.String),
            Bin(Col(0, DataType.Int32), BinaryOperator.Add, Lit(10), DataType.Int32)
        ]);

        var result = projection.ReadAll();

        result.Should().Equal(T("a", 11), T(DataValue.Null, 12));
    }

    // ---------- NestedLoopJoinOperator ----------

    [Fact]
    public void Join_ShouldProduceMatchingPairsInOuterThenInnerOrder()
    {
        var join = new NestedLoopJoinOperator(Users(), Orders(), UsersOrdersCondition());

        var result = join.ReadAll();

        result.Select(r => (r[1].AsString, r[2].AsInt32)).Should().Equal(
            ("Ann", 10),
            ("Ann", 11),
            ("Bob", 12));
        result.Should().OnlyContain(r => r.Length == 4);
    }

    [Fact]
    public void Join_WithoutCondition_ShouldReturnCartesianProduct()
    {
        var result = new NestedLoopJoinOperator(Users(), Orders(), null).ReadAll();

        result.Should().HaveCount(12);
    }

    [Fact]
    public void Join_WithEmptyOuter_ShouldReturnNothingAndNeverReadInner()
    {
        var inner = Orders();
        var result = new NestedLoopJoinOperator(Rows(), inner, UsersOrdersCondition()).ReadAll();

        result.Should().BeEmpty();
        inner.NextCalls.Should().Be(0);
    }

    [Fact]
    public void Join_WithEmptyInner_ShouldReturnNothing()
    {
        var result = new NestedLoopJoinOperator(Users(), Rows(), UsersOrdersCondition()).ReadAll();

        result.Should().BeEmpty();
    }

    [Fact]
    public void Join_ShouldNotMatchNullKeys()
    {
        var outer = Rows(T(DataValue.Null, "Nobody"), T(1, "Ann"));
        var inner = Rows(T(10, 1), T(11, DataValue.Null));

        var result = new NestedLoopJoinOperator(outer, inner, UsersOrdersCondition()).ReadAll();

        result.Should().ContainSingle().Which[1].AsString.Should().Be("Ann");
    }

    [Fact]
    public void Join_ShouldResetInnerOncePerOuterRow()
    {
        var inner = Orders();
        var join = new NestedLoopJoinOperator(Users(), inner, UsersOrdersCondition());

        join.ReadAll();

        inner.ResetCount.Should().Be(3);
    }

    [Fact]
    public void Join_Reset_ShouldRestartWholeJoin()
    {
        var join = new NestedLoopJoinOperator(Users(), Orders(), UsersOrdersCondition());

        join.Open();
        var first = Drain(join);
        join.Reset();
        var second = Drain(join);
        join.Close();

        first.Should().HaveCount(3);
        second.Should().Equal(first);
    }

    [Fact]
    public void Join_ChainedJoins_ShouldWorkAsLeftDeepTree()
    {
        // A(id) JOIN B(a_id, b_id) ON a.id = b.a_id JOIN C(b_id, val) ON b.b_id = c.b_id
        var a = Rows(T(1), T(2));
        var b = Rows(T(1, 10), T(2, 20), T(2, 21));
        var c = Rows(T(20, "x"), T(21, "y"), T(99, "z"));

        var ab = new NestedLoopJoinOperator(
            a, b, Bin(Col(0, DataType.Int32), BinaryOperator.Equal, Col(1, DataType.Int32), DataType.Boolean));
        var abc = new NestedLoopJoinOperator(
            ab, c, Bin(Col(2, DataType.Int32), BinaryOperator.Equal, Col(3, DataType.Int32), DataType.Boolean));

        var result = abc.ReadAll();

        result.Should().Equal(
            T(2, 2, 20, 20, "x"),
            T(2, 2, 21, 21, "y"));
    }

    // ---------- SortOperator ----------

    private static ListOperator SortInput() =>
        Rows(T("b", 1), T("a", 5), T("a", 9), T(DataValue.Null, 3), T("b", 7));

    [Fact]
    public void Sort_Ascending_ShouldPutNullsFirstAndKeepEqualKeysStable()
    {
        var sort = new SortOperator(SortInput(), [new BoundOrderByItem(Col(0, DataType.String), false)]);

        sort.ReadAll().Should().Equal(
            T(DataValue.Null, 3),
            T("a", 5),
            T("a", 9),
            T("b", 1),
            T("b", 7));
    }

    [Fact]
    public void Sort_Descending_ShouldPutNullsLast()
    {
        var sort = new SortOperator(SortInput(), [new BoundOrderByItem(Col(0, DataType.String), true)]);

        sort.ReadAll().Should().Equal(
            T("b", 1),
            T("b", 7),
            T("a", 5),
            T("a", 9),
            T(DataValue.Null, 3));
    }

    [Fact]
    public void Sort_MultipleKeys_ShouldApplyEachDirectionIndependently()
    {
        var sort = new SortOperator(SortInput(),
        [
            new BoundOrderByItem(Col(0, DataType.String), false),
            new BoundOrderByItem(Col(1, DataType.Int32), true)
        ]);

        sort.ReadAll().Should().Equal(
            T(DataValue.Null, 3),
            T("a", 9),
            T("a", 5),
            T("b", 7),
            T("b", 1));
    }

    [Fact]
    public void Sort_Reset_ShouldReplaySortedRows()
    {
        var sort = new SortOperator(SortInput(), [new BoundOrderByItem(Col(1, DataType.Int32), false)]);

        sort.Open();
        var first = Drain(sort);
        sort.Reset();
        var second = Drain(sort);
        sort.Close();

        first.Select(r => r[1].AsInt32).Should().Equal(1, 3, 5, 7, 9);
        second.Should().Equal(first);
    }

    [Fact]
    public void Sort_WithManyEqualKeys_ShouldKeepInputOrderOfTies()
    {
        var rows = Enumerable.Range(0, 40).Select(i => T(i % 2, i)).ToArray();
        var sort = new SortOperator(Rows(rows), [new BoundOrderByItem(Col(0, DataType.Int32), false)]);

        sort.ReadAll().Select(r => r[1].AsInt32).Should().Equal(
            Enumerable.Range(0, 40).Where(i => i % 2 == 0).Concat(Enumerable.Range(0, 40).Where(i => i % 2 == 1)));
    }

    [Fact]
    public void Sort_OpenedTwice_ShouldSortAgain()
    {
        var sort = new SortOperator(SortInput(), [new BoundOrderByItem(Col(1, DataType.Int32), false)]);

        sort.Open();
        var first = Drain(sort);
        sort.Open();
        var second = Drain(sort);
        sort.Close();

        second.Should().Equal(first);
    }

    // ---------- LimitOperator ----------

    private static ListOperator Five() => Rows(T(1), T(2), T(3), T(4), T(5));

    [Fact]
    public void Limit_ShouldStopReadingChildOnceLimitIsReached()
    {
        var child = Five();

        var result = new LimitOperator(child, limit: 2, offset: null).ReadAll();

        result.Select(r => r[0].AsInt32).Should().Equal(1, 2);
        child.NextCalls.Should().Be(2);
    }

    [Fact]
    public void Limit_WithOffset_ShouldSkipFirstThenTake()
    {
        var child = Five();

        var result = new LimitOperator(child, limit: 2, offset: 1).ReadAll();

        result.Select(r => r[0].AsInt32).Should().Equal(2, 3);
        child.NextCalls.Should().Be(3);
    }

    [Fact]
    public void Limit_WithZeroOffset_ShouldBeAcceptedAndReturnAllRows()
    {
        new LimitOperator(Five(), limit: null, offset: 0).ReadAll()
            .Select(r => r[0].AsInt32).Should().Equal(1, 2, 3, 4, 5);
        new LimitOperator(Five(), limit: 2, offset: 0).ReadAll()
            .Select(r => r[0].AsInt32).Should().Equal(1, 2);
    }

    [Fact]
    public void Limit_OffsetOnly_ShouldReturnRemainingRows()
    {
        new LimitOperator(Five(), limit: null, offset: 3).ReadAll()
            .Select(r => r[0].AsInt32).Should().Equal(4, 5);
    }

    [Fact]
    public void Limit_OffsetBeyondEnd_ShouldReturnNothing()
    {
        new LimitOperator(Five(), limit: null, offset: 10).ReadAll().Should().BeEmpty();
    }

    [Fact]
    public void Limit_Zero_ShouldReturnNothingWithoutReadingChild()
    {
        var child = Five();

        new LimitOperator(child, limit: 0, offset: null).ReadAll().Should().BeEmpty();

        child.NextCalls.Should().Be(0);
    }

    [Fact]
    public void Limit_Reset_ShouldRestartCounters()
    {
        var limit = new LimitOperator(Five(), limit: 2, offset: 1);

        limit.Open();
        var first = Drain(limit);
        limit.Reset();
        var second = Drain(limit);
        limit.Close();

        first.Select(r => r[0].AsInt32).Should().Equal(2, 3);
        second.Should().Equal(first);
    }

    [Fact]
    public void Limit_NegativeValues_ShouldThrowArgumentOutOfRange()
    {
        Action negLimit = () => new LimitOperator(Five(), -1, null);
        Action negOffset = () => new LimitOperator(Five(), null, -1);

        negLimit.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*LIMIT cannot be negative*");
        negOffset.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*OFFSET cannot be negative*");
    }

    [Fact]
    public void Limit_OpenedTwice_ShouldResetItsCounters()
    {
        var limit = new LimitOperator(Five(), limit: 2, offset: 1);

        limit.Open();
        var first = Drain(limit);
        limit.Open();
        var second = Drain(limit);
        limit.Close();

        second.Should().Equal(first);
    }

    // ---------- SeqScanOperator та повний конвеєр на реальних таблицях ----------

    private static readonly Schema UsersSchema = new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("name", DataType.String, IsNullable: false)
    ]);

    private static readonly Schema OrdersSchema = new([
        new ColumnDef("order_id", DataType.Int32, IsNullable: false),
        new ColumnDef("user_id", DataType.Int32, IsNullable: false),
        new ColumnDef("amount", DataType.Int32, IsNullable: false)
    ]);

    [Fact]
    public void SeqScan_ShouldStreamAllLiveRowsAndSupportReset()
    {
        using var disk = new DiskStorageManager(_dbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 3);
        var heap = CreateHeap(pool, UsersSchema);

        var rids = new List<RecordId>();
        for (int i = 1; i <= 4; i++)
        {
            rids.Add(heap.InsertTuple(T(i, $"user{i}")));
        }

        heap.DeleteTuple(rids[1]).Should().BeTrue();

        var scan = new SeqScanOperator(heap);
        scan.Open();
        var first = Drain(scan);
        scan.Reset();
        var second = Drain(scan);
        scan.Close();

        first.Select(r => r[0].AsInt32).Should().Equal(1, 3, 4);
        second.Should().Equal(first);
    }

    [Fact]
    public void SeqScan_NextBeforeOpenOrAfterClose_ShouldThrowExecutionException()
    {
        using var disk = new DiskStorageManager(_dbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        var heap = CreateHeap(pool, UsersSchema);

        var scan = new SeqScanOperator(heap);
        Action beforeOpen = () => scan.Next();
        beforeOpen.Should().Throw<ExecutionException>().WithMessage("*not open*");

        scan.Open();
        scan.Close();
        Action afterClose = () => scan.Next();
        afterClose.Should().Throw<ExecutionException>().WithMessage("*not open*");
    }

    [Fact]
    public void FullPipeline_ScanJoinFilterSortLimitProjection_ShouldWorkOverRealTablesWithTinyPool()
    {
        // Навмисно poolSize: 2 — перевіряємо, що два одночасні скани не тримають піни
        using var disk = new DiskStorageManager(_dbPath);
        using var pool = new BufferPoolManager(disk, poolSize: 2);
        var users = CreateHeap(pool, UsersSchema);
        var orders = CreateHeap(pool, OrdersSchema);

        users.InsertTuple(T(1, "Ann"));
        users.InsertTuple(T(2, "Bob"));
        users.InsertTuple(T(3, "Cid"));

        orders.InsertTuple(T(100, 1, 5));
        orders.InsertTuple(T(101, 1, 50));
        orders.InsertTuple(T(102, 2, 20));
        orders.InsertTuple(T(103, 3, 7));
        orders.InsertTuple(T(104, 9, 99)); // без відповідного користувача

        // Об'єднаний рядок: id=0, name=1, order_id=2, user_id=3, amount=4
        var amount = Col(4, DataType.Int32);

        // SELECT name, amount FROM users JOIN orders ON users.id = orders.user_id
        // WHERE amount > 5 ORDER BY amount DESC LIMIT 2
        IPhysicalOperator plan = new NestedLoopJoinOperator(
            new SeqScanOperator(users),
            new SeqScanOperator(orders),
            UsersOrdersCondition());
        plan = new FilterOperator(plan, Bin(amount, BinaryOperator.Greater, Lit(5), DataType.Boolean));
        plan = new SortOperator(plan, [new BoundOrderByItem(amount, IsDescending: true)]);
        plan = new LimitOperator(plan, limit: 2, offset: null);
        plan = new ProjectionOperator(plan, [Col(1, DataType.String), amount]);

        var result = plan.ReadAll();

        result.Should().Equal(T("Ann", 50), T("Bob", 20));
    }

    [Fact]
    public void Join_OpenedTwice_ShouldProduceTheSameRows()
    {
        var join = new NestedLoopJoinOperator(Users(), Orders(), UsersOrdersCondition());

        join.Open();
        var first = Drain(join);
        join.Open();
        var second = Drain(join);
        join.Close();

        second.Should().Equal(first);
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
