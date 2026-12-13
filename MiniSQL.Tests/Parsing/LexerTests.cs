using FluentAssertions;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using Xunit;

namespace MiniSQL.Tests.Parsing;

public sealed class LexerTests
{
    [Fact]
    public void Tokenize_SelectQueryWithClauses_ShouldProduceExpectedTokens()
    {
        const string sql = "SELECT id, name FROM users WHERE age >= 18 AND active != FALSE ORDER BY id DESC LIMIT 10;";
        var tokens = new Lexer(sql).Tokenize();

        tokens.Select(t => t.Type).Should().Equal(
            TokenType.Select,
            TokenType.Identifier,
            TokenType.Comma,
            TokenType.Identifier,
            TokenType.From,
            TokenType.Identifier,
            TokenType.Where,
            TokenType.Identifier,
            TokenType.GreaterOrEqual,
            TokenType.IntegerLiteral,
            TokenType.And,
            TokenType.Identifier,
            TokenType.NotEqual,
            TokenType.False,
            TokenType.Order,
            TokenType.By,
            TokenType.Identifier,
            TokenType.Desc,
            TokenType.Limit,
            TokenType.IntegerLiteral,
            TokenType.Semicolon,
            TokenType.EndOfFile);
    }

    [Fact]
    public void Tokenize_Keywords_ShouldBeCaseInsensitiveAndSupportAliases()
    {
        const string sql = "CrEaTe TaBlE items (id INTEGER NOT null, title varchar, price float, flag boolean)";
        var tokens = new Lexer(sql).Tokenize();

        tokens.Select(t => t.Type).Should().Equal(
            TokenType.Create,
            TokenType.Table,
            TokenType.Identifier,
            TokenType.LeftParen,
            TokenType.Identifier,
            TokenType.Int,
            TokenType.Not,
            TokenType.Null,
            TokenType.Comma,
            TokenType.Identifier,
            TokenType.Varchar,
            TokenType.Comma,
            TokenType.Identifier,
            TokenType.Double,
            TokenType.Comma,
            TokenType.Identifier,
            TokenType.Bool,
            TokenType.RightParen,
            TokenType.EndOfFile);
    }

    [Fact]
    public void Tokenize_StringLiterals_ShouldDecodeEscapedQuotesAndUnicode()
    {
        const string sql = "'Привіт, світ! 🚀', 'O''Brien', ''";
        var tokens = new Lexer(sql).Tokenize();

        tokens[0].Should().Be(new Token(TokenType.StringLiteral, "Привіт, світ! 🚀", 1, 1));
        tokens[2].Should().Be(new Token(TokenType.StringLiteral, "O'Brien", 1, 21));
        tokens[4].Should().Be(new Token(TokenType.StringLiteral, "", 1, 33));
    }

    [Fact]
    public void Tokenize_NumbersAndOperators_ShouldDistinguishIntFloatAndDot()
    {
        const string sql = "42 3.14 10.name <> <= >= < > = + - * /";
        var tokens = new Lexer(sql).Tokenize();

        tokens.Select(t => (t.Type, t.Lexeme)).Should().Equal(
            (TokenType.IntegerLiteral, "42"),
            (TokenType.FloatLiteral, "3.14"),
            (TokenType.IntegerLiteral, "10"),
            (TokenType.Dot, "."),
            (TokenType.Identifier, "name"),
            (TokenType.NotEqual, "<>"),
            (TokenType.LessOrEqual, "<="),
            (TokenType.GreaterOrEqual, ">="),
            (TokenType.Less, "<"),
            (TokenType.Greater, ">"),
            (TokenType.Equal, "="),
            (TokenType.Plus, "+"),
            (TokenType.Minus, "-"),
            (TokenType.Star, "*"),
            (TokenType.Slash, "/"),
            (TokenType.EndOfFile, ""));
    }

    [Fact]
    public void Tokenize_CommentsAndMultilineInput_ShouldSkipCommentsAndTrackCoordinates()
    {
        const string sql = "-- header comment\r\nSELECT /* inline\ncomment */ id\nFROM users";
        var tokens = new Lexer(sql).Tokenize();

        tokens.Should().Equal(
            new Token(TokenType.Select, "SELECT", 2, 1),
            new Token(TokenType.Identifier, "id", 3, 12),
            new Token(TokenType.From, "FROM", 4, 1),
            new Token(TokenType.Identifier, "users", 4, 6),
            new Token(TokenType.EndOfFile, "", 4, 11));
    }

    [Theory]
    [InlineData("SELECT 'unterminated", "Unterminated string literal", 1, 8)]
    [InlineData("SELECT /* unclosed", "Unterminated block comment", 1, 8)]
    [InlineData("SELECT @bad", "Unexpected character '@'", 1, 8)]
    [InlineData("SELECT a ! b", "Unexpected character '!'", 1, 10)]
    public void Tokenize_InvalidInput_ShouldThrowSqlSyntaxExceptionWithCoordinates(
        string sql, string expectedMessage, int expectedLine, int expectedColumn)
    {
        Action act = () => new Lexer(sql).Tokenize();

        var ex = act.Should().Throw<SqlSyntaxException>().Which;
        ex.Message.Should().Contain(expectedMessage);
        ex.Line.Should().Be(expectedLine);
        ex.Column.Should().Be(expectedColumn);
    }

    [Fact]
    public void Tokenize_JoinKeywords_ShouldBeCaseInsensitive()
    {
        var tokens = new Lexer("inner JOIN orders On a.id = b.id").Tokenize();

        tokens.Select(t => t.Type).Should().Equal(
            TokenType.Inner,
            TokenType.Join,
            TokenType.Identifier,
            TokenType.On,
            TokenType.Identifier,
            TokenType.Dot,
            TokenType.Identifier,
            TokenType.Equal,
            TokenType.Identifier,
            TokenType.Dot,
            TokenType.Identifier,
            TokenType.EndOfFile);
    }

    [Fact]
    public void Tokenize_NonAsciiDigit_ShouldBeRejectedAsUnexpectedCharacter()
    {
        Action act = () => new Lexer("SELECT \u0663").Tokenize();

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Unexpected character*");
    }

    [Fact]
    public void Tokenize_StringLiteralWithWindowsNewline_ShouldKeepBothCharacters()
    {
        var tokens = new Lexer("'a\r\nb' x").Tokenize();

        tokens[0].Lexeme.Should().Be("a\r\nb");
        tokens[1].Line.Should().Be(2);
        tokens[1].Column.Should().Be(4);
    }

    [Fact]
    public void Tokenize_StringAndTextKeywords_ShouldBothMapToTextType()
    {
        var tokens = new Lexer("a STRING, b string, c TEXT").Tokenize();

        tokens.Where(t => t.Type == TokenType.Text).Should().HaveCount(3);
    }

    [Fact]
    public void Tokenize_LineCommentEndedByLoneCarriageReturn_ShouldNotSwallowTheNextLine()
    {
        var tokens = new Lexer("SELECT 1 -- note\rFROM t").Tokenize();

        tokens.Select(t => t.Type).Should().Equal(
            TokenType.Select, TokenType.IntegerLiteral, TokenType.From, TokenType.Identifier, TokenType.EndOfFile);
    }

    [Fact]
    public void Tokenize_LoneCarriageReturn_ShouldStartNewLine()
    {
        var tokens = new Lexer("a\rb").Tokenize();

        tokens[1].Line.Should().Be(2);
        tokens[1].Column.Should().Be(1);
    }

    [Fact]
    public void Tokenize_IdentifiersWithUnderscoresAndDigits_ShouldBeSingleIdentifiers()
    {
        var tokens = new Lexer("_x _1 col2 t22 a1_b2").Tokenize();

        tokens.Select(t => (t.Type, t.Lexeme)).Should().Equal(
            (TokenType.Identifier, "_x"),
            (TokenType.Identifier, "_1"),
            (TokenType.Identifier, "col2"),
            (TokenType.Identifier, "t22"),
            (TokenType.Identifier, "a1_b2"),
            (TokenType.EndOfFile, ""));
    }

    [Theory]
    [InlineData("SELECT 1e2 FROM t")]
    [InlineData("SELECT 1x FROM t")]
    [InlineData("SELECT 1_ FROM t")]
    public void Tokenize_NumberFollowedByLetter_ShouldThrowSqlSyntaxException(string sql)
    {
        Action act = () => new Lexer(sql).Tokenize();

        act.Should().Throw<SqlSyntaxException>().WithMessage("*Invalid numeric literal*");
    }
}
