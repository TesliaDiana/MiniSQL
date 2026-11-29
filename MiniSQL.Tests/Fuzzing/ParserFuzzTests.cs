using System.Text;
using FluentAssertions;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using MiniSQL.Tests.Properties;
using Xunit;
using Xunit.Sdk;

namespace MiniSQL.Tests.Fuzzing;

public class ParserFuzzTests
{
    private static readonly string[] TokenPool =
    [
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "DROP",
        "ORDER", "BY", "ASC", "DESC", "LIMIT", "OFFSET", "AS", "INNER", "JOIN", "ON", "AND", "OR", "NOT", "IS",
        "NULL", "TRUE", "FALSE", "INT", "TEXT", "VARCHAR", "BOOL", "DOUBLE",
        "t", "users", "id", "name", "a", "b", "x1", "_y",
        "0", "1", "42", "2147483648", "99999999999999999999", "3.14", "0.5", "1.", "'text'", "'it''s'", "''", "'",
        "(", ")", ",", ";", ".", "*", "+", "-", "/", "=", "!=", "<>", "<", "<=", ">", ">=", "!", "@", "#", "$",
        "--", "/*", "*/", "\n"
    ];

    // Містить керівні символи, кирилицю, CJK, арабську цифру (char.IsDigit == true) та одиночний сурогат
    private const string CharPool =
        "abcxyzXYZ_019 \t\r\n'\";,.()*+-/=<>!@#$%^&|[]{}`~?\\:\0\u00A0\u0660Жж中\uD83D\uDE42\uD800";

    private static readonly string[] Separators = [" ", " ", " ", "", "\n", "\t", "  "];

    private static string Describe(string sql)
    {
        string shown = sql.Length > 200 ? sql[..200] + "..." : sql;
        var sb = new StringBuilder();

        foreach (char ch in shown)
        {
            sb.Append(ch < 0x20 || char.IsSurrogate(ch) ? $"\\u{(int)ch:X4}" : ch.ToString());
        }

        return sb.ToString();
    }

    private static void Fail(string stage, Exception ex, string sql) =>
        Assert.Fail($"{stage} threw unexpected {ex.GetType().Name}: {ex.Message}\nSQL: {Describe(sql)}");

    private static void CheckPosition(SqlSyntaxException ex, string sql)
    {
        if (ex.Line < 1 || ex.Column < 1)
        {
            Assert.Fail($"Invalid error position {ex.Line}:{ex.Column}.\nSQL: {Describe(sql)}");
        }
    }

    /// <returns>true, якщо Parser.Parse прийняв текст.</returns>
    private static bool CheckInput(string sql)
    {
        try
        {
            var tokens = new Lexer(sql).Tokenize();

            if (tokens.Count == 0 || tokens[^1].Type != TokenType.EndOfFile)
            {
                Assert.Fail($"Token stream does not end with EndOfFile.\nSQL: {Describe(sql)}");
            }

            foreach (var token in tokens)
            {
                if (token.Line < 1 || token.Column < 1)
                {
                    Assert.Fail($"Token {token} has invalid position.\nSQL: {Describe(sql)}");
                }
            }
        }
        catch (SqlSyntaxException ex)
        {
            CheckPosition(ex, sql);
        }
        catch (Exception ex) when (ex is not XunitException)
        {
            Fail("Lexer", ex, sql);
        }

        try
        {
            foreach (var statement in Parser.ParseAll(sql))
            {
                _ = AstDump.Statement(statement);
            }
        }
        catch (SqlSyntaxException ex)
        {
            CheckPosition(ex, sql);
        }
        catch (Exception ex) when (ex is not XunitException)
        {
            Fail("Parser.ParseAll", ex, sql);
        }

        try
        {
            _ = AstDump.Statement(Parser.Parse(sql));
            return true;
        }
        catch (SqlSyntaxException ex)
        {
            CheckPosition(ex, sql);
        }
        catch (Exception ex) when (ex is not XunitException)
        {
            Fail("Parser.Parse", ex, sql);
        }

        return false;
    }

    private static string RandomCharSoup(Random rng)
    {
        int length = rng.Next(0, 121);
        var sb = new StringBuilder(length);

        for (int i = 0; i < length; i++)
        {
            sb.Append(CharPool[rng.Next(CharPool.Length)]);
        }

        return sb.ToString();
    }

    private static string RandomTokenSoup(Random rng)
    {
        int count = rng.Next(1, 41);
        var sb = new StringBuilder();

        for (int i = 0; i < count; i++)
        {
            sb.Append(TokenPool[rng.Next(TokenPool.Length)]);
            sb.Append(Separators[rng.Next(Separators.Length)]);
        }

        return sb.ToString();
    }

    private static string MutateTemplate(string[] template, Random rng)
    {
        var tokens = new List<string>(template);

        for (int edit = rng.Next(0, 4); edit > 0 && tokens.Count > 0; edit--)
        {
            int i = rng.Next(tokens.Count);

            switch (rng.Next(5))
            {
                case 0:
                    tokens.RemoveAt(i);
                    break;
                case 1:
                    tokens.Insert(i, tokens[i]);
                    break;
                case 2:
                    tokens.Insert(rng.Next(tokens.Count + 1), TokenPool[rng.Next(TokenPool.Length)]);
                    break;
                case 3:
                    tokens[i] = TokenPool[rng.Next(TokenPool.Length)];
                    break;
                default:
                    if (i + 1 < tokens.Count)
                    {
                        (tokens[i], tokens[i + 1]) = (tokens[i + 1], tokens[i]);
                    }

                    break;
            }
        }

        if (rng.Next(8) == 0)
        {
            int keep = rng.Next(tokens.Count + 1);
            tokens.RemoveRange(keep, tokens.Count - keep);
        }

        return string.Join(" ", tokens);
    }

    [Fact]
    public void Fuzzing_RandomCharacterSoup_ShouldOnlyThrowSqlSyntaxException()
    {
        var rng = new Random(101);

        for (int i = 0; i < 20000; i++)
        {
            CheckInput(RandomCharSoup(rng));
        }
    }

    [Fact]
    public void Fuzzing_RandomTokenSoup_ShouldOnlyThrowSqlSyntaxException()
    {
        var rng = new Random(202);

        for (int i = 0; i < 20000; i++)
        {
            CheckInput(RandomTokenSoup(rng));
        }
    }

    [Fact]
    public void Fuzzing_MutatedValidStatements_ShouldOnlyThrowSqlSyntaxException()
    {
        var rng = new Random(303);
        int parsed = 0;

        for (int i = 0; i < 20000; i++)
        {
            var template = RandomSql.Templates[rng.Next(RandomSql.Templates.Length)];

            if (CheckInput(MutateTemplate(template, rng)))
            {
                parsed++;
            }
        }

        // Чверть варіантів не мутується взагалі, тож прийнятих інструкцій має бути багато
        parsed.Should().BeGreaterThan(1000);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void Fuzzing_HostileHugeAndDeeplyNestedInputs_ShouldNeverCrash()
    {
        string[] hostile =
        [
            "SELECT " + new string('(', 100000),
            "SELECT " + string.Concat(Enumerable.Repeat("- ", 100000)),
            "SELECT " + string.Concat(Enumerable.Repeat("NOT ", 100000)),
            "SELECT " + string.Concat(Enumerable.Repeat("NOT - (", 50000)),
            "SELECT 1" + string.Concat(Enumerable.Repeat(" + 1", 100000)),
            "SELECT a" + string.Concat(Enumerable.Repeat(" OR a", 100000)) + " FROM t",
            "SELECT a" + string.Concat(Enumerable.Repeat(" IS NULL", 100000)) + " FROM t",
            "SELECT * FROM t WHERE " + string.Concat(Enumerable.Repeat("(a = 1) AND ", 100000)) + "TRUE",
            "CREATE TABLE t (" + string.Concat(Enumerable.Repeat("a INT, ", 50000)) + "z INT)",
            "INSERT INTO t VALUES " + string.Join(", ", Enumerable.Repeat("(1, 'x')", 50000)),
            "SELECT '" + new string('x', 1_000_000) + "'",
            "SELECT " + new string('x', 1_000_000),
            "SELECT /* " + new string('*', 100000),
            "SELECT 'unterminated " + new string('\'', 99999),
            string.Concat(Enumerable.Repeat(";", 100000)),
            "SELECT " + new string('9', 100000) + " FROM t",
            "SELECT 1." + new string('9', 100000) + " FROM t"
        ];

        foreach (string sql in hostile)
        {
            CheckInput(sql);
        }
    }
}
