using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Engine;

public sealed class EverydayScenarioTests : IDisposable
{
    private readonly DatabaseEngine _db = DatabaseEngine.Open(new InMemoryDiskManager(), poolSize: 8);

    private static Tuple T(params DataValue[] values) => new(values);

    private List<Tuple> Q(string sql) => _db.Query(sql).Rows.ToList();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Null_InWhere_ShouldFollowSqlRulesInTheMostCommonForms()
    {
        _db.Query("CREATE TABLE t (id INT NOT NULL, a INT)");
        _db.Query("INSERT INTO t VALUES (1, 1), (2, 2), (3, NULL)");

        Q("SELECT id FROM t WHERE NOT (a = 1) ORDER BY id").Should().Equal(T(2));
        Q("SELECT id FROM t WHERE a = NULL").Should().BeEmpty();
        Q("SELECT id FROM t WHERE a <> 1 OR a IS NULL ORDER BY id").Should().Equal(T(2), T(3));
    }

    [Fact]
    public void Text_EmptyStringIsNotNull_AndQuotesRoundTrip()
    {
        _db.Query("CREATE TABLE s (v TEXT)");
        _db.Query("INSERT INTO s VALUES (''), (NULL), ('O''Brien')");

        Q("SELECT v FROM s WHERE v IS NULL").Should().HaveCount(1);
        Q("SELECT v FROM s WHERE v = ''").Should().HaveCount(1);
        Q("SELECT v FROM s WHERE v = 'O''Brien'").Should().Equal(T("O'Brien"));
    }

    [Fact]
    public void Names_ShouldBeCaseInsensitive()
    {
        _db.Query("CREATE TABLE Users (Id INT NOT NULL)");
        _db.Query("INSERT INTO users VALUES (1)");

        Q("SELECT ID FROM USERS").Should().Equal(T(1));
    }

    [Fact]
    public void EmptyTable_ShouldWorkWithEveryStatement()
    {
        _db.Query("CREATE TABLE e (a INT)");

        Q("SELECT * FROM e ORDER BY a LIMIT 5").Should().BeEmpty();
        _db.Query("UPDATE e SET a = 1").RowsAffected.Should().Be(0);
        _db.Query("DELETE FROM e").RowsAffected.Should().Be(0);
    }

    [Fact]
    public void Arithmetic_ShouldUseSqlPrecedenceTruncatingDivisionAndWidening()
    {
        _db.Query("CREATE TABLE one (x INT)");
        _db.Query("INSERT INTO one VALUES (1)");

        Q("SELECT 5 - -3, -7 / 2, 7 / 2.0, 2 + 3 * 4 FROM one").Should().Equal(T(8, -3, 3.5, 14));
    }

    [Fact]
    public void CreateTable_WithDuplicateColumnDifferingInCase_ShouldBeRejected()
    {
        Action act = () => _db.Query("CREATE TABLE d (a INT, A INT)");

        act.Should().Throw<ExecutionException>().WithMessage("*Duplicate column*");
    }

    [Fact]
    public void OrderBy_MultipleKeysWithDirectionsAndPaging_ShouldBehaveAsDocumented()
    {
        _db.Query("CREATE TABLE o (a INT, b INT)");
        _db.Query("INSERT INTO o VALUES (1, 2), (1, 1), (2, 9), (2, 3)");

        Q("SELECT a, b FROM o ORDER BY a DESC, b ASC").Should().Equal(T(2, 3), T(2, 9), T(1, 1), T(1, 2));
        Q("SELECT a, b FROM o ORDER BY a DESC, b ASC LIMIT 2 OFFSET 1").Should().Equal(T(2, 9), T(1, 1));
    }

    [Fact]
    public void Join_ShouldMultiplyDuplicateKeysAndIgnoreNullKeysAndUnmatchedRows()
    {
        _db.Query("CREATE TABLE l (k INT)");
        _db.Query("CREATE TABLE r (k INT, v TEXT)");
        _db.Query("INSERT INTO l VALUES (1), (1), (2), (NULL)");
        _db.Query("INSERT INTO r VALUES (1, 'a'), (1, 'b'), (3, 'c'), (NULL, 'n')");

        Q("SELECT l.k, r.v FROM l JOIN r ON l.k = r.k ORDER BY r.v")
            .Should().Equal(T(1, "a"), T(1, "a"), T(1, "b"), T(1, "b"));
    }

    [Fact]
    public void ReadmeGrammarExamples_ShouldAllBeAccepted()
    {
        _db.Query("CREATE TABLE t (id INT NOT NULL, name VARCHAR(64), score DOUBLE, active BOOL)");
        _db.Query("INSERT INTO t (id, name) VALUES (1, 'a'), (2, 'b')");
        _db.Query("UPDATE t SET score = 1.5, active = TRUE WHERE id = 1");
        Q("SELECT t.*, id AS x, score + 1 y FROM t WHERE active IS NOT NULL ORDER BY id DESC LIMIT 5 OFFSET 0")
            .Should().HaveCount(1);
        _db.Query("DELETE FROM t WHERE id = 2").RowsAffected.Should().Be(1);
        _db.Query("DROP TABLE t");
    }
}