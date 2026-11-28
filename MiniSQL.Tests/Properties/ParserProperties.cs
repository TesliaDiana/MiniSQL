using FluentAssertions;
using FsCheck.Xunit;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Parsing.Ast;
using Xunit;

namespace MiniSQL.Tests.Properties;

public class ParserProperties
{
    private static string Escape(string text) =>
        text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    /// <summary>
    /// Інваріант з дизайн-документа: sElEcT / fRoM, будь-які пробіли, переноси та коментарі
    /// дають те саме AST. Ідентифікатори й рядкові літерали регістр не змінюють.
    /// </summary>
    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void Parser_IsInsensitiveToKeywordCaseWhitespaceAndComments(int a, int b, int c)
    {
        var rng = RandomData.CreateRng(a, b, c);

        foreach (var template in RandomSql.Templates)
        {
            string expected = AstDump.Statement(Parser.Parse(RandomSql.Canonical(template)));
            string variant = RandomSql.Variant(template, rng);

            AstDump.Statement(Parser.Parse(variant)).Should().Be(expected, "variant was: {0}", Escape(variant));
        }
    }

    /// <summary>Випадкове дерево виразу -> повністю дужковий SQL -> парсер -> те саме дерево.</summary>
    [Property(MaxTest = 500, QuietOnSuccess = true)]
    public void Parser_RoundTripsRandomFullyParenthesizedExpressions(int a, int b, int c)
    {
        var rng = RandomData.CreateRng(a, b, c);
        var expression = RandomSql.RandomExpression(rng, depth: 6);
        string sql = "SELECT " + RandomSql.Render(expression) + " FROM t";

        var statement = Assert.IsType<SelectStatement>(Parser.Parse(sql));
        var item = Assert.IsType<ExpressionSelectItem>(Assert.Single(statement.Columns));

        AstDump.Expr(item.Expression).Should().Be(AstDump.Expr(expression), "sql was: {0}", sql);
    }
}
