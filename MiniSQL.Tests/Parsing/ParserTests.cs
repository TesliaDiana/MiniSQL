using FluentAssertions;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Parsing.Ast;
using Xunit;

namespace MiniSQL.Tests.Parsing;

public sealed class ParserTests
{
    [Fact]
    public void Parse_CreateTable_ShouldParseColumnsTypesLengthAndNullability()
    {
        const string sql = """
            CREATE TABLE users (
                id INT NOT NULL,
                username VARCHAR(64) NOT NULL,
                bio TEXT NULL,
                score DOUBLE,
                active BOOL
            );
            """;

        var stmt = Parser.Parse(sql).Should().BeOfType<CreateTableStatement>().Subject;

        stmt.TableName.Should().Be("users");
        stmt.Columns.Should().Equal(
            new ColumnDefinitionNode("id", SqlTypeKind.Int, null, IsNullable: false),
            new ColumnDefinitionNode("username", SqlTypeKind.String, 64, IsNullable: false),
            new ColumnDefinitionNode("bio", SqlTypeKind.String, null, IsNullable: true),
            new ColumnDefinitionNode("score", SqlTypeKind.Double, null, IsNullable: true),
            new ColumnDefinitionNode("active", SqlTypeKind.Bool, null, IsNullable: true));
    }

    [Fact]
    public void Parse_DropTable_ShouldReturnDropTableStatement()
    {
        var stmt = Parser.Parse("DROP TABLE sessions;").Should().BeOfType<DropTableStatement>().Subject;
        stmt.TableName.Should().Be("sessions");
    }

    [Fact]
    public void Parse_InsertWithColumnListAndMultipleRows_ShouldBuildExpectedAst()
    {
        const string sql = "INSERT INTO users (id, name, age) VALUES (1, 'Alice', 25), (2, 'Bob', NULL);";

        var stmt = Parser.Parse(sql).Should().BeOfType<InsertStatement>().Subject;

        stmt.TableName.Should().Be("users");
        stmt.ColumnNames.Should().Equal("id", "name", "age");
        stmt.Rows.Should().HaveCount(2);

        stmt.Rows[0].Should().Equal(
            new LiteralExpression(LiteralKind.Integer, 1L),
            new LiteralExpression(LiteralKind.String, "Alice"),
            new LiteralExpression(LiteralKind.Integer, 25L));

        stmt.Rows[1].Should().Equal(
            new LiteralExpression(LiteralKind.Integer, 2L),
            new LiteralExpression(LiteralKind.String, "Bob"),
            new LiteralExpression(LiteralKind.Null, null));
    }

    [Fact]
    public void Parse_InsertWithoutColumnList_ShouldLeaveColumnNamesNull()
    {
        var stmt = Parser.Parse("INSERT INTO items VALUES (10, -3.5, TRUE)").Should().BeOfType<InsertStatement>().Subject;

        stmt.ColumnNames.Should().BeNull();
        stmt.Rows.Should().ContainSingle();
        stmt.Rows[0][1].Should().Be(
            new UnaryExpression(UnaryOperator.Negate, new LiteralExpression(LiteralKind.Float, 3.5d)));
    }

    [Fact]
    public void Parse_SelectFullQuery_ShouldParseItemsAliasesWhereOrderByLimitAndOffset()
    {
        const string sql = """
            SELECT u.*, id AS user_id, age + 1 next_age
            FROM users
            WHERE active = TRUE AND bio IS NOT NULL
            ORDER BY age DESC, id ASC
            LIMIT 20 OFFSET 5;
            """;

        var stmt = Parser.Parse(sql).Should().BeOfType<SelectStatement>().Subject;

        stmt.TableName.Should().Be("users");
        stmt.Columns.Should().HaveCount(3);
        stmt.Columns[0].Should().Be(new StarSelectItem("u"));
        stmt.Columns[1].Should().Be(new ExpressionSelectItem(new ColumnReferenceExpression(null, "id"), "user_id"));
        stmt.Columns[2].Should().Be(new ExpressionSelectItem(
            new BinaryExpression(
                new ColumnReferenceExpression(null, "age"),
                BinaryOperator.Add,
                new LiteralExpression(LiteralKind.Integer, 1L)),
            "next_age"));

        stmt.WhereClause.Should().Be(
            new BinaryExpression(
                new BinaryExpression(
                    new ColumnReferenceExpression(null, "active"),
                    BinaryOperator.Equal,
                    new LiteralExpression(LiteralKind.Boolean, true)),
                BinaryOperator.And,
                new IsNullExpression(new ColumnReferenceExpression(null, "bio"), IsNegated: true)));

        stmt.OrderBy.Should().Equal(
            new OrderByItem(new ColumnReferenceExpression(null, "age"), IsDescending: true),
            new OrderByItem(new ColumnReferenceExpression(null, "id"), IsDescending: false));

        stmt.Limit.Should().Be(20);
        stmt.Offset.Should().Be(5);
    }

    [Fact]
    public void Parse_ExpressionPrecedence_ShouldBindArithmeticComparisonsNotAndOrCorrectly()
    {
        // Очікувана структура:
        // (a = (1 + (2 * 3))) OR ((NOT (b IS NULL)) AND (c > (-5)))
        const string sql = "SELECT * FROM t WHERE a = 1 + 2 * 3 OR NOT b IS NULL AND c > -5";

        var stmt = Parser.Parse(sql).Should().BeOfType<SelectStatement>().Subject;

        var expectedWhere = new BinaryExpression(
            new BinaryExpression(
                new ColumnReferenceExpression(null, "a"),
                BinaryOperator.Equal,
                new BinaryExpression(
                    new LiteralExpression(LiteralKind.Integer, 1L),
                    BinaryOperator.Add,
                    new BinaryExpression(
                        new LiteralExpression(LiteralKind.Integer, 2L),
                        BinaryOperator.Multiply,
                        new LiteralExpression(LiteralKind.Integer, 3L)))),
            BinaryOperator.Or,
            new BinaryExpression(
                new UnaryExpression(
                    UnaryOperator.Not,
                    new IsNullExpression(new ColumnReferenceExpression(null, "b"), IsNegated: false)),
                BinaryOperator.And,
                new BinaryExpression(
                    new ColumnReferenceExpression(null, "c"),
                    BinaryOperator.Greater,
                    new UnaryExpression(
                        UnaryOperator.Negate,
                        new LiteralExpression(LiteralKind.Integer, 5L)))));

        stmt.WhereClause.Should().Be(expectedWhere);
    }

    [Fact]
    public void Parse_ParenthesesAndLeftAssociativity_ShouldOverrideDefaultPrecedence()
    {
        const string sql = "SELECT (1 + 2) * 3, 10 - 4 - 2 FROM calc";

        var stmt = Parser.Parse(sql).Should().BeOfType<SelectStatement>().Subject;

        var first = stmt.Columns[0].Should().BeOfType<ExpressionSelectItem>().Subject.Expression;
        first.Should().Be(
            new BinaryExpression(
                new BinaryExpression(
                    new LiteralExpression(LiteralKind.Integer, 1L),
                    BinaryOperator.Add,
                    new LiteralExpression(LiteralKind.Integer, 2L)),
                BinaryOperator.Multiply,
                new LiteralExpression(LiteralKind.Integer, 3L)));

        // Ліва асоціативність: (10 - 4) - 2
        var second = stmt.Columns[1].Should().BeOfType<ExpressionSelectItem>().Subject.Expression;
        second.Should().Be(
            new BinaryExpression(
                new BinaryExpression(
                    new LiteralExpression(LiteralKind.Integer, 10L),
                    BinaryOperator.Subtract,
                    new LiteralExpression(LiteralKind.Integer, 4L)),
                BinaryOperator.Subtract,
                new LiteralExpression(LiteralKind.Integer, 2L)));
    }

    [Fact]
    public void Parse_UpdateAndDelete_ShouldBuildExpectedAst()
    {
        var update = Parser.Parse("UPDATE users SET age = age + 1, name = 'Max' WHERE id = 7")
            .Should().BeOfType<UpdateStatement>().Subject;

        update.TableName.Should().Be("users");
        update.Assignments.Should().HaveCount(2);
        update.Assignments[0].ColumnName.Should().Be("age");
        update.Assignments[1].Should().Be(
            new AssignmentNode("name", new LiteralExpression(LiteralKind.String, "Max")));
        update.WhereClause.Should().NotBeNull();

        var delete = Parser.Parse("DELETE FROM users WHERE age < 18")
            .Should().BeOfType<DeleteStatement>().Subject;

        delete.TableName.Should().Be("users");
        delete.WhereClause.Should().Be(
            new BinaryExpression(
                new ColumnReferenceExpression(null, "age"),
                BinaryOperator.Less,
                new LiteralExpression(LiteralKind.Integer, 18L)));
    }

    [Fact]
    public void ParseAll_MultipleStatementsWithEmptySemicolons_ShouldParseAllStatements()
    {
        const string script = "; CREATE TABLE t (id INT); INSERT INTO t VALUES (1); SELECT * FROM t;;";
        var statements = Parser.ParseAll(script);

        statements.Should().HaveCount(3);
        statements[0].Should().BeOfType<CreateTableStatement>();
        statements[1].Should().BeOfType<InsertStatement>();
        statements[2].Should().BeOfType<SelectStatement>();
    }

    [Theory]
    [InlineData("", "Expected SQL statement")]
    [InlineData("SELECT FROM users", "Expected expression")]
    [InlineData("SELECT * users", "Expected 'FROM'")]
    [InlineData("CREATE TABLE t ()", "at least one column")]
    [InlineData("CREATE TABLE t (a VARCHAR(0))", "Invalid VARCHAR length")]
    [InlineData("INSERT INTO t VALUES ()", "cannot be empty")]
    [InlineData("SELECT * FROM t WHERE a IS 5", "Expected 'NULL' after 'IS'")]
    [InlineData("SELECT * FROM t LIMIT abc", "Expected non-negative integer")]
    [InlineData("SELECT * FROM t extra_garbage", "Unexpected token")]
    [InlineData("CREATE TABLE t (a VARCHAR(x))", "Expected positive integer length for VARCHAR")]
    [InlineData("CREATE TABLE t (a VARCHAR(5, b INT)", "Expected ')' after VARCHAR length")]
    [InlineData("CREATE TABLE t (a FOO)", "Expected column data type, got 'FOO'")]
    [InlineData("DROP t", "Expected 'TABLE' after 'DROP'")]
    [InlineData("DROP TABLE", "Expected table name, got 'end of input'")]
    [InlineData("INSERT INTO t (1) VALUES (1)", "Expected column name, got '1'")]
    [InlineData("INSERT INTO t (a VALUES (1)", "Expected ')' after column list")]
    [InlineData("SELECT * FROM t OFFSET abc", "Expected non-negative integer after 'OFFSET'")]
    [InlineData("SELECT a AS FROM t", "Expected column alias, got 'FROM'")]
    [InlineData("SELECT 99999999999999999999 FROM t", "Integer literal '99999999999999999999' is out of Int64 range")]
    [InlineData("SELECT ; FROM t", "Expected expression, got ';'")]
    [InlineData("SELECT != 1 FROM t", "Expected expression, got '!='")]

    public void Parse_InvalidSql_ShouldThrowSqlSyntaxException(string sql, string expectedMessage)
    {
        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage($"*{expectedMessage}*");
    }

    [Fact]
    public void Parse_ExcessiveExpressionNesting_ShouldThrowSqlSyntaxExceptionInsteadOfStackOverflow()
    {
        string deeplyNested = "SELECT " + new string('(', 150) + "1" + new string(')', 150) + " FROM t";

        Action act = () => Parser.Parse(deeplyNested);
        act.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_ExcessiveUnaryChain_ShouldThrowSqlSyntaxException()
    {
        // Пробіл після кожного мінуса обов'язковий: "--" лексер сприймає як коментар
        string sql = "SELECT " + string.Concat(Enumerable.Repeat("- ", 5000)) + "1 FROM t";

        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_UnaryMinusBindsTighterThanBinaryOperators()
    {
        var stmt = Parser.Parse("SELECT -a + b * -c FROM t").Should().BeOfType<SelectStatement>().Subject;
        var expression = stmt.Columns[0].Should().BeOfType<ExpressionSelectItem>().Subject.Expression;

        expression.Should().Be(new BinaryExpression(
            new UnaryExpression(UnaryOperator.Negate, new ColumnReferenceExpression(null, "a")),
            BinaryOperator.Add,
            new BinaryExpression(
                new ColumnReferenceExpression(null, "b"),
                BinaryOperator.Multiply,
                new UnaryExpression(UnaryOperator.Negate, new ColumnReferenceExpression(null, "c")))));
    }

    [Fact]
    public void Parse_ExcessiveNotChain_ShouldThrowSqlSyntaxException()
    {
        string sql = "SELECT * FROM t WHERE " + string.Concat(Enumerable.Repeat("NOT ", 5000)) + "TRUE";

        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_SelectWithInnerJoins_ShouldBuildJoinClausesInOrder()
    {
        const string sql = """
            SELECT users.name, orders.total
            FROM users
            INNER JOIN orders ON users.id = orders.user_id
            JOIN items ON orders.id = items.order_id AND items.qty > 0
            WHERE orders.total >= 10;
            """;

        var stmt = Parser.Parse(sql).Should().BeOfType<SelectStatement>().Subject;

        stmt.TableName.Should().Be("users");

        stmt.Joins.Should().NotBeNull();
        var joins = stmt.Joins!;
        joins.Should().HaveCount(2);

        joins[0].Should().Be(new JoinClause(
            "orders",
            new BinaryExpression(
                new ColumnReferenceExpression("users", "id"),
                BinaryOperator.Equal,
                new ColumnReferenceExpression("orders", "user_id"))));

        joins[1].TableName.Should().Be("items");
        joins[1].Condition.Should().BeOfType<BinaryExpression>()
            .Which.Operator.Should().Be(BinaryOperator.And);

        stmt.WhereClause.Should().NotBeNull();
    }

    [Fact]
    public void Parse_SelectDistinct_ShouldReportUnsupportedInsteadOfTreatingItAsAColumn()
    {
        Action distinct = () => Parser.Parse("SELECT DISTINCT a FROM t");
        distinct.Should().Throw<SqlSyntaxException>().WithMessage("*DISTINCT is not supported*");

        Parser.Parse("SELECT distinct FROM t");
        Parser.Parse("SELECT distinct, a FROM t");
        Parser.Parse("SELECT distinct.x FROM t");
    }

    [Fact]
    public void Parse_SelectWithoutJoin_ShouldLeaveJoinsNull()
    {
        var stmt = Parser.Parse("SELECT * FROM users").Should().BeOfType<SelectStatement>().Subject;
        stmt.Joins.Should().BeNull();
    }

    [Theory]
    [InlineData("SELECT * FROM a INNER b ON a.id = b.id", "Expected 'JOIN' after 'INNER'")]
    [InlineData("SELECT * FROM a JOIN b", "Expected 'ON'")]
    [InlineData("SELECT * FROM a JOIN ON a.id = 1", "Expected table name")]
    [InlineData("SELECT * FROM a JOIN b ON", "Expected expression")]
    public void Parse_InvalidJoin_ShouldThrowSqlSyntaxException(string sql, string expectedMessage)
    {
        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage($"*{expectedMessage}*");
    }

    [Theory]
    [InlineData(" + 1")]    // арифметичний ланцюжок
    [InlineData(" OR a")]   // логічний ланцюжок
    [InlineData(" = a")]    // ланцюжок порівнянь
    [InlineData(" IS NULL")] // постфіксний ланцюжок
    public void Parse_ExcessiveOperatorChain_ShouldThrowSqlSyntaxException(string link)
    {
        string sql = "SELECT a" + string.Concat(Enumerable.Repeat(link, 20000)) + " FROM t";

        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_ModerateOperatorChain_ShouldStillParse()
    {
        string sql = "SELECT a" + string.Concat(Enumerable.Repeat(" + 1", 100)) + " FROM t";

        Action act = () => Parser.Parse(sql);
        act.Should().NotThrow();
    }

    [Fact]
    public void Parse_ChainsInsideNestedParentheses_ShouldCountTowardsTotalDepth()
    {
        // 20 рівнів дужок по 100 операторів у кожному: глибина дерева ~2000, хоча кожна частина окремо мала б пройти
        string expr = "a";
        for (int level = 0; level < 20; level++)
        {
            expr = "(" + string.Concat(Enumerable.Repeat("a + ", 100)) + expr + ")";
        }

        Action act = () => Parser.Parse("SELECT " + expr + " FROM t");
        act.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_FloatLiteralThatOverflowsToInfinity_ShouldThrowSqlSyntaxException()
    {
        string sql = "SELECT " + new string('9', 400) + ".5 FROM t";

        Action act = () => Parser.Parse(sql);
        act.Should().Throw<SqlSyntaxException>().WithMessage("*out of range*");
    }

    [Fact]
    public void Parse_EqualityBindsLooserThanOrdering_LikeSqlite()
    {
        static ColumnReferenceExpression C(string name) => new(null, name);

        var stmt = Parser.Parse("SELECT * FROM t WHERE x = y < z AND a <> b >= c")
            .Should().BeOfType<SelectStatement>().Subject;

        var expected = new BinaryExpression(
            new BinaryExpression(C("x"), BinaryOperator.Equal,
                new BinaryExpression(C("y"), BinaryOperator.Less, C("z"))),
            BinaryOperator.And,
            new BinaryExpression(C("a"), BinaryOperator.NotEqual,
                new BinaryExpression(C("b"), BinaryOperator.GreaterOrEqual, C("c"))));

        stmt.WhereClause.Should().Be(expected);
    }
}
