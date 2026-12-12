using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Execution;
using Xunit;

namespace MiniSQL.Tests.Engine;

public sealed class EngineAndOperatorEdgeTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"minisql_engine_edge_{Guid.NewGuid():N}.db");

    private sealed class ThrowingOperator : IPhysicalOperator
    {
        public bool Closed { get; private set; }
        public bool ThrowOnOpen { get; init; }

        public void Open()
        {
            if (ThrowOnOpen)
            {
                throw new InvalidOperationException("open failed");
            }
        }

        public Tuple? Next() => throw new InvalidOperationException("boom");

        public void Close() => Closed = true;

        public void Reset()
        {
        }
    }

    [Fact]
    public void Engine_ShouldRejectNullArguments()
    {
        using var db = DatabaseEngine.Open(_path);

        Action query = () => db.Query(null!);
        Action script = () => db.ExecuteScript(null!);
        Action callback = () => db.ExecuteScript("SELECT 1 FROM t", null!);

        query.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "sql");
        script.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "sql");
        callback.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "onResult");
    }

    [Fact]
    public void Engine_AfterDispose_ShouldRejectEveryPublicOperation()
    {
        var db = DatabaseEngine.Open(_path);
        db.Dispose();

        Action tables = () => db.GetTables();
        Action flush = () => db.Flush();
        Action script = () => db.ExecuteScript("SELECT 1 FROM t");
        Action callback = () => db.ExecuteScript("SELECT 1 FROM t", _ => { });

        tables.Should().Throw<ObjectDisposedException>();
        flush.Should().Throw<ObjectDisposedException>().Where(e => e.ObjectName.Contains("DatabaseEngine"));
        script.Should().Throw<ObjectDisposedException>();
        callback.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Engine_Open_WithInvalidPoolSize_ShouldThrowAndReleaseTheFile()
    {
        Action open = () => DatabaseEngine.Open(_path, poolSize: 0);
        open.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*greater than zero*");

        Action delete = () => File.Delete(_path);
        delete.Should().NotThrow();
    }

    [Fact]
    public void QueryResult_Factories_ShouldValidateArgumentsAndDescribeResults()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32)]);

        Action nullSchema = () => QueryResult.ForQuery(null!, Array.Empty<Tuple>());
        Action nullRows = () => QueryResult.ForQuery(schema, null!);
        nullSchema.Should().Throw<ArgumentNullException>();
        nullRows.Should().Throw<ArgumentNullException>();

        var query = QueryResult.ForQuery(schema, Array.Empty<Tuple>());
        query.IsQuery.Should().BeTrue();
        query.RowsAffected.Should().Be(0);
        query.Message.Should().Be("0 row(s) returned.");

        var command = QueryResult.ForCommand(3, "done");
        command.IsQuery.Should().BeFalse();
        command.Schema.Should().BeNull();
        command.Rows.Should().BeEmpty();
        command.RowsAffected.Should().Be(3);
        command.Message.Should().Be("done");
    }

    [Fact]
    public void QueryResult_ForCommand_ShouldRejectNegativeRowsAffected()
    {
        Action act = () => QueryResult.ForCommand(-5, "x");

        act.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*rowsAffected*");
    }

    [Fact]
    public void QueryResult_ForQuery_ShouldReportZeroRowsAffectedEvenWhenRowsAreReturned()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32)]);
        var rows = new[] { new Tuple(new DataValue[] { 1 }), new Tuple(new DataValue[] { 2 }) };

        var result = QueryResult.ForQuery(schema, rows);

        result.RowsAffected.Should().Be(0);
        result.Message.Should().Be("2 row(s) returned.");
    }

    [Fact]
    public void ReadAll_ShouldCloseOperatorEvenWhenNextThrows_AndRejectNull()
    {
        var op = new ThrowingOperator();

        Action act = () => op.ReadAll();
        Action nullOp = () => PhysicalOperatorExtensions.ReadAll(null!);

        act.Should().Throw<InvalidOperationException>().WithMessage("boom");
        op.Closed.Should().BeTrue();
        nullOp.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ReadAll_ShouldCloseOperatorEvenWhenOpenThrows()
    {
        var op = new ThrowingOperator { ThrowOnOpen = true };

        Action act = () => op.ReadAll();

        act.Should().Throw<InvalidOperationException>().WithMessage("open failed");
        op.Closed.Should().BeTrue();
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
