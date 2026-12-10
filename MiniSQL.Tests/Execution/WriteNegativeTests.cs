using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using Xunit;

namespace MiniSQL.Tests.Execution;

public sealed class WriteNegativeTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"minisql_neg_{Guid.NewGuid():N}.db");

    private readonly DatabaseEngine _db;

    public WriteNegativeTests()
    {
        _db = DatabaseEngine.Open(_path);
        _db.Query("CREATE TABLE t (id INT NOT NULL, v INT, s TEXT)");
        _db.Query("CREATE TABLE d (x DOUBLE)");
        _db.Query("INSERT INTO t VALUES (1, 10, 'a'), (2, NULL, 'b'), (3, 30, NULL)");
        _db.Query("INSERT INTO d VALUES (1.5)");
    }

    private static Tuple T(params DataValue[] values) => new(values);

    private static Tuple[] Original() =>
        [T(1, 10, "a"), T(2, DataValue.Null, "b"), T(3, 30, DataValue.Null)];

    private List<Tuple> Rows() => _db.Query("SELECT id, v, s FROM t ORDER BY id").Rows.ToList();

    [Theory]
    [InlineData("UPDATE t SET nope = 1", "*does not exist*")]
    [InlineData("UPDATE t SET v = 1 WHERE ghost = 1", "*does not exist*")]
    [InlineData("UPDATE t SET id = NULL", "*cannot be NULL*")]
    [InlineData("UPDATE t SET id = id + NULL", "*cannot be NULL*")]
    [InlineData("UPDATE t SET id = 'x'", "*Type mismatch*")]
    [InlineData("UPDATE t SET s = 5", "*Type mismatch*")]
    [InlineData("UPDATE t SET v = 1 WHERE id", "*WHERE clause must evaluate to Boolean*")]
    [InlineData("UPDATE t SET v = 1, V = 2", "*assigned more than once*")]
    [InlineData("UPDATE t SET v = v / 0", "*Division by zero*")]
    [InlineData("UPDATE t SET v = 2147483647 + id", "*overflow*")]
    [InlineData("UPDATE ghost SET v = 1", "*does not exist*")]
    [InlineData("DELETE FROM t WHERE ghost = 1", "*does not exist*")]
    [InlineData("DELETE FROM t WHERE id", "*WHERE clause must evaluate to Boolean*")]
    [InlineData("DELETE FROM t WHERE v / 0 = 1", "*Division by zero*")]
    [InlineData("DELETE FROM t WHERE s > 5", "*Cannot apply operator*")]
    [InlineData("DELETE FROM ghost", "*does not exist*")]
    [InlineData("INSERT INTO ghost VALUES (1)", "*does not exist*")]
    // Збій на ДРУГОМУ рядку: «таблиця без змін» перевіряє, що рядок 1 не встиг записатися
    [InlineData("UPDATE t SET v = 5 / (id - 2)", "*Division by zero*")]
    [InlineData("UPDATE t SET id = v", "*cannot be NULL*")]
    [InlineData("DELETE FROM t WHERE 10 / (id - 2) < 0", "*Division by zero*")]

    public void FailingWrite_ShouldThrowExecutionException_AndLeaveTableUntouched(string sql, string message)
    {
        Action act = () => _db.Query(sql);

        act.Should().Throw<ExecutionException>().WithMessage(message);
        Rows().Should().Equal(Original());
    }

    [Fact]
    public void Select_WithUnknownColumn_ShouldThrowExecutionExceptionNamingTheColumn()
    {
        Action act = () => _db.Query("SELECT nope FROM t");

        act.Should().Throw<ExecutionException>().WithMessage("*'nope' does not exist*");
    }

    [Fact]
    public void Update_WithOversizedRow_ShouldThrowTooLargeAndLeaveTableUntouched()
    {
        Action act = () => _db.Query($"UPDATE t SET s = '{new string('x', 5000)}'");

        act.Should().Throw<ExecutionException>().WithMessage("*too large*");
        Rows().Should().Equal(Original());
    }

    [Fact]
    public void Update_WhenNothingMatches_ShouldReturnZeroAndChangeNothing()
    {
        _db.Query("UPDATE t SET v = 0 WHERE id > 100").RowsAffected.Should().Be(0);

        Rows().Should().Equal(Original());
    }

    [Fact]
    public void UpdateAndDelete_ShouldSkipRowsWhereWhereIsNull()
    {
        // У рядка 2 v = NULL, тож "v > 5" для нього NULL і він не чіпається
        _db.Query("UPDATE t SET s = 'z' WHERE v > 5").RowsAffected.Should().Be(2);
        Rows().Should().Equal(T(1, 10, "z"), T(2, DataValue.Null, "b"), T(3, 30, "z"));

        _db.Query("DELETE FROM t WHERE v > 5").RowsAffected.Should().Be(2);
        Rows().Should().Equal(T(2, DataValue.Null, "b"));
    }

    [Fact]
    public void Update_ShouldWidenIntToDoubleAndAllowNullInNullableColumn()
    {
        _db.Query("UPDATE d SET x = 2").RowsAffected.Should().Be(1);
        _db.Query("SELECT x FROM d").Rows.Should().Equal(T(2.0));

        _db.Query("UPDATE t SET s = NULL WHERE id = 1").RowsAffected.Should().Be(1);
        Rows()[0].Should().Be(T(1, 10, DataValue.Null));
    }

    public void Dispose()
    {
        _db.Dispose();

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
