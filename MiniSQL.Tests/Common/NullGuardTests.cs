using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Execution;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public sealed class NullGuardTests : IDisposable
{
    private static readonly Schema OneColumn = new([new ColumnDef("id", DataType.Int32, IsNullable: false)]);

    private readonly BufferPoolManager _pool = new(new InMemoryDiskManager(), poolSize: 8);
    private readonly CatalogManager _catalog;

    public NullGuardTests()
    {
        _catalog = CatalogManager.CreateNew(_pool);
    }

    private static void AssertAllReject(Dictionary<string, Action> cases)
    {
        foreach (var (name, action) in cases)
        {
            action.Should().Throw<ArgumentNullException>($"{name} must reject null");
        }
    }

    [Fact]
    public void Executors_ShouldRejectNullCatalogAndNullStatement()
    {
        var create = new CreateTableExecutor(_catalog);
        var drop = new DropTableExecutor(_catalog);
        var insert = new InsertExecutor(_catalog);
        var update = new UpdateExecutor(_catalog);
        var delete = new DeleteExecutor(_catalog);

        AssertAllReject(new Dictionary<string, Action>
        {
            ["CreateTableExecutor ctor"] = () => new CreateTableExecutor(null!),
            ["DropTableExecutor ctor"] = () => new DropTableExecutor(null!),
            ["InsertExecutor ctor"] = () => new InsertExecutor(null!),
            ["UpdateExecutor ctor"] = () => new UpdateExecutor(null!),
            ["DeleteExecutor ctor"] = () => new DeleteExecutor(null!),
            ["SelectPlanner ctor"] = () => new SelectPlanner(null!),
            ["CreateTableExecutor.Execute"] = () => create.Execute(null!),
            ["DropTableExecutor.Execute"] = () => drop.Execute(null!),
            ["InsertExecutor.Execute"] = () => insert.Execute(null!),
            ["UpdateExecutor.Execute"] = () => update.Execute(null!),
            ["DeleteExecutor.Execute"] = () => delete.Execute(null!)
        });
    }

    [Fact]
    public void Operators_ShouldRejectNullChildrenAndArguments()
    {
        var child = new ListOperator(Array.Empty<Tuple>());
        var predicate = new BoundLiteralExpression(true);
        BoundExpression[] noExpressions = [];
        BoundOrderByItem[] noOrder = [];

        AssertAllReject(new Dictionary<string, Action>
        {
            ["Filter child"] = () => new FilterOperator(null!, predicate),
            ["Filter predicate"] = () => new FilterOperator(child, null!),
            ["Projection child"] = () => new ProjectionOperator(null!, noExpressions),
            ["Projection expressions"] = () => new ProjectionOperator(child, null!),
            ["Sort child"] = () => new SortOperator(null!, noOrder),
            ["Sort orderBy"] = () => new SortOperator(child, null!),
            ["Join outer"] = () => new NestedLoopJoinOperator(null!, child, null),
            ["Join inner"] = () => new NestedLoopJoinOperator(child, null!, null),
            ["Limit child"] = () => new LimitOperator(null!, 1, 1),
            ["SeqScan heap"] = () => new SeqScanOperator(null!)
        });
    }

    [Fact]
    public void StorageAndParsingEntryPoints_ShouldRejectNullArguments()
    {
        var heap = new TableHeap(_pool, TableHeap.CreateFirstPage(_pool), OneColumn);
        var tuple = new Tuple(new DataValue[] { 1 });

        AssertAllReject(new Dictionary<string, Action>
        {
            ["TableHeap.CreateFirstPage"] = () => TableHeap.CreateFirstPage(null!),
            ["TableHeap.InsertTuple"] = () => heap.InsertTuple(null!),
            ["TableHeap.UpdateTuple"] = () => heap.UpdateTuple(new RecordId(1, 0), null!),
            ["TupleSerializer schema"] = () => TupleSerializer.CalculateSerializedSize(tuple, null!),
            ["Schema ctor"] = () => new Schema(null!),
            ["Lexer ctor"] = () => new Lexer(null!),
            ["Parser ctor"] = () => new Parser(null!)
        });
    }

    [Fact]
    public void Parser_ShouldRejectTokenStreamsThatDoNotEndWithEndOfFile()
    {
        Action empty = () => new Parser(new List<Token>());
        Action unterminated = () => new Parser(new List<Token> { new Token(TokenType.Select, "SELECT", 1, 1) });

        empty.Should().ThrowExactly<ArgumentException>().WithMessage("*EndOfFile*");
        unterminated.Should().ThrowExactly<ArgumentException>().WithMessage("*EndOfFile*");
    }

    public void Dispose() => _pool.Dispose();
}
