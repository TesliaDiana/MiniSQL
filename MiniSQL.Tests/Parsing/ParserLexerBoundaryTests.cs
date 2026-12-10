using FluentAssertions;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Parsing.Ast;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public class ParserLexerMutationTests
{
    [Fact]
    public void Lexer_SlashStarSlash_ShouldBeAnUnterminatedBlockComment()
    {
        // "/*" відкриває коментар; наступна "/" не є закриттям, бо перед нею немає "*"
        Action act = () => new Lexer("SELECT /*/ 1").Tokenize();

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Unterminated block comment*");
    }

    [Fact]
    public void ParseAll_WithoutSemicolonBetweenStatements_ShouldThrow()
    {
        Action act = () => Parser.ParseAll("SELECT * FROM a SELECT * FROM b");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Expected ';' between SQL statements*");
    }

    [Fact]
    public void Parse_ErrorAtEndOfInput_ShouldSayEndOfInputInsteadOfEmptyLexeme()
    {
        Action act = () => Parser.Parse("SELECT * FROM");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*got 'end of input'*");
    }

    [Fact]
    public void Parse_EmptyInsertColumnList_ShouldThrowDedicatedError()
    {
        Action act = () => Parser.Parse("INSERT INTO t () VALUES (1)");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Column list in INSERT cannot be empty*");
    }

    [Fact]
    public void Parse_NumberFollowedByDotStar_ShouldNotBeTreatedAsQualifiedStar()
    {
        Action act = () => Parser.Parse("SELECT 5.* FROM t");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Expected 'FROM'*");
    }

    [Fact]
    public void Parse_LimitBeyondInt32_ShouldThrowRangeError()
    {
        Action act = () => Parser.Parse("SELECT * FROM t LIMIT 99999999999");

        act.Should().Throw<SqlSyntaxException>().WithMessage("*out of Int32 range*");
    }

    [Fact]
    public void Parse_ParenthesesNestingAtExactLimit_ShouldPassAndOneMoreShouldFail()
    {
        static string Nested(int depth) =>
            "SELECT " + new string('(', depth) + "1" + new string(')', depth) + " FROM t";

        Action atLimit = () => Parser.Parse(Nested(127));
        Action overLimit = () => Parser.Parse(Nested(128));

        atLimit.Should().NotThrow();
        overLimit.Should().Throw<SqlSyntaxException>().WithMessage("*maximum depth*");
    }

    [Fact]
    public void Parse_SeveralDeepButLegalSelectItems_ShouldNotLeakDepthBetweenExpressions()
    {
        string[] items =
        [
            "a" + string.Concat(Enumerable.Repeat(" + 1", 100)),
            string.Concat(Enumerable.Repeat("NOT ", 100)) + "a",
            string.Concat(Enumerable.Repeat("- ", 100)) + "1",
            "a" + string.Concat(Enumerable.Repeat(" IS NULL", 100))
        ];

        foreach (string item in items)
        {
            string sql = "SELECT " + string.Join(", ", Enumerable.Repeat(item, 3)) + " FROM t";

            Action act = () => Parser.Parse(sql);

            act.Should().NotThrow("each item stays within the depth limit and depth must be restored after it");
        }
    }

    [Fact]
    public void Parse_IsNullAfterAddition_ShouldApplyToTheWholeSum()
    {
        var statement = Assert.IsType<SelectStatement>(Parser.Parse("SELECT 1 + a IS NULL FROM t"));
        var item = Assert.IsType<ExpressionSelectItem>(Assert.Single(statement.Columns));

        var isNull = Assert.IsType<IsNullExpression>(item.Expression);
        Assert.IsType<BinaryExpression>(isNull.Operand);
    }
}
