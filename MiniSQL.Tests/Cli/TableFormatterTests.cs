using FluentAssertions;
using MiniSQL.CLI;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using Xunit;

namespace MiniSQL.Tests.Cli;

public class TableFormatterTests
{
    private static Tuple T(params DataValue[] values) => new(values);

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    [Fact]
    public void Format_Query_ShouldDrawAlignedTableWithRightAlignedNumbersAndNulls()
    {
        var schema = new Schema([
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("name", DataType.String)
        ]);
        var result = QueryResult.ForQuery(schema, [T(1, "Ann"), T(20, DataValue.Null)]);

        TableFormatter.Format(result).Should().Be(Lines(
            "+----+------+",
            "| id | name |",
            "+----+------+",
            "|  1 | Ann  |",
            "| 20 | NULL |",
            "+----+------+",
            "(2 rows)"));
    }

    [Fact]
    public void Format_Doubles_ShouldAlwaysShowFractionalPartAndAlignRight()
    {
        var schema = new Schema([new ColumnDef("total", DataType.Double)]);
        var result = QueryResult.ForQuery(schema, [T(20.0), T(99.5), T(DataValue.Null)]);

        TableFormatter.Format(result).Should().Be(Lines(
            "+-------+",
            "| total |",
            "+-------+",
            "|  20.0 |",
            "|  99.5 |",
            "|  NULL |",
            "+-------+",
            "(3 rows)"));
    }

    [Fact]
    public void Format_EmptyResult_ShouldStillShowHeaderAndZeroRows()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32)]);

        TableFormatter.Format(QueryResult.ForQuery(schema, [])).Should().Be(Lines(
            "+----+",
            "| id |",
            "+----+",
            "+----+",
            "(0 rows)"));
    }

    [Fact]
    public void Format_SingleRow_ShouldUseSingularFooter()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32)]);

        TableFormatter.Format(QueryResult.ForQuery(schema, [T(7)])).Should().EndWith("(1 row)");
    }

    [Fact]
    public void Format_CommandResult_ShouldReturnMessageOnly()
    {
        var result = QueryResult.ForCommand(2, "2 row(s) inserted.");

        TableFormatter.Format(result).Should().Be("2 row(s) inserted.");
    }

    [Fact]
    public void Format_BooleansAndControlCharacters_ShouldNotBreakTableLayout()
    {
        var schema = new Schema([
            new ColumnDef("flag", DataType.Boolean),
            new ColumnDef("note", DataType.String)
        ]);
        var result = QueryResult.ForQuery(schema, [T(true, "a\nb")]);

        TableFormatter.Format(result).Should().Be(Lines(
            "+------+------+",
            "| flag | note |",
            "+------+------+",
            "| TRUE | a\\nb |",
            "+------+------+",
            "(1 row)"));
    }

    [Fact]
    public void Format_LongValues_ShouldBeTruncatedWithEllipsis()
    {
        var schema = new Schema([new ColumnDef("s", DataType.String)]);
        var result = QueryResult.ForQuery(schema, [T("abcdefghij")]);

        TableFormatter.Format(result, maxColumnWidth: 6).Should().Be(Lines(
            "+--------+",
            "| s      |",
            "+--------+",
            "| abc... |",
            "+--------+",
            "(1 row)"));
    }

    [Fact]
    public void Format_TooSmallMaxWidth_ShouldThrowArgumentOutOfRange()
    {
        var result = QueryResult.ForCommand(0, "x");

        Action act = () => TableFormatter.Format(result, maxColumnWidth: 3);

        act.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*at least 4*");
    }

        [Fact]
    public void Format_TruncationInTheMiddleOfAnEmoji_ShouldNotSplitTheSurrogatePair()
    {
        var schema = new Schema([new ColumnDef("s", DataType.String)]);
        var result = QueryResult.ForQuery(schema, [T("ab\U0001F642cdef")]);

        TableFormatter.Format(result, maxColumnWidth: 6).Should().Be(Lines(
            "+-------+",
            "| s     |",
            "+-------+",
            "| ab... |",
            "+-------+",
            "(1 row)"));
    }
}
