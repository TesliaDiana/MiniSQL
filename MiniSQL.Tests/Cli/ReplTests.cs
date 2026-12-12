using FluentAssertions;
using MiniSQL.CLI;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Exceptions;
using Xunit;
using MiniSQL.Tests.Fuzzing;

namespace MiniSQL.Tests.Cli;

public sealed class ReplTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"minisql_repl_{Guid.NewGuid():N}.db");

    private string RunRepl(string input, bool interactive = false)
    {
        using var db = DatabaseEngine.Open(_dbPath);
        var output = new StringWriter();

        new Repl(db, new StringReader(input), output, interactive).Run();

        return output.ToString().Replace("\r\n", "\n");
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    [Fact]
    public void Run_ShouldExecuteMultiLineStatementsAndPrintFormattedTable()
    {
        string input =
            "CREATE TABLE t (id INT NOT NULL, name TEXT);\n" +
            "INSERT INTO t VALUES (1, 'Ann'),\n" +
            "  (2, 'Bob');\n" +
            "SELECT * FROM t ORDER BY id;\n";

        RunRepl(input).Should().Be(Lines(
            "Table 't' created.",
            "2 row(s) inserted.",
            "+----+------+",
            "| id | name |",
            "+----+------+",
            "|  1 | Ann  |",
            "|  2 | Bob  |",
            "+----+------+",
            "(2 rows)"));
    }

    [Fact]
    public void Run_ReadmeQuickStartSession_ShouldProduceExactlyTheDocumentedOutput()
    {
        string input = string.Join("\n",
            "CREATE TABLE users (id INT NOT NULL, name TEXT);",
            "INSERT INTO users VALUES (1, 'Олена'), (2, 'Bob');",
            "SELECT * FROM users ORDER BY name;",
            ".schema",
            ".exit") + "\n";

        RunRepl(input).Should().Be(Lines(
            "Table 'users' created.",
            "2 row(s) inserted.",
            "+----+-------+",
            "| id | name  |",
            "+----+-------+",
            "|  2 | Bob   |",
            "|  1 | Олена |",
            "+----+-------+",
            "(2 rows)",
            "CREATE TABLE users (id INT NOT NULL, name TEXT);"));
    }

    [Fact]
    public void Run_OnSqlError_ShouldPrintErrorAndContinueWithNextStatement()
    {
        string output = RunRepl("SELEC * FROM t;\nCREATE TABLE ok (id INT);\n");

        output.Should().Contain("Error: Unexpected token 'SELEC'");
        output.Should().Contain("Table 'ok' created.");
    }

    [Fact]
    public void Run_ScriptOnOneLine_ShouldPrintResultsOfSuccessfulStatementsBeforeError()
    {
        string output = RunRepl("CREATE TABLE a (id INT); INSERT INTO a VALUES (1); SELECT * FROM ghost;\n");

        output.Should().Be(Lines(
            "Table 'a' created.",
            "1 row(s) inserted.",
            "Error: Table 'ghost' does not exist."));
    }

    [Fact]
    public void Run_DotCommands_ShouldListTablesShowSchemaAndStopAtExit()
    {
        string input = string.Join("\n",
            ".tables",
            "CREATE TABLE zeta (id INT);",
            "CREATE TABLE alpha (id INT NOT NULL, label TEXT, price DOUBLE, ok BOOL);",
            ".tables",
            ".schema alpha",
            ".schema nope",
            ".foo",
            ".exit",
            "CREATE TABLE never (id INT);") + "\n";

        RunRepl(input).Should().Be(Lines(
            "(no tables)",
            "Table 'zeta' created.",
            "Table 'alpha' created.",
            "alpha",
            "zeta",
            "CREATE TABLE alpha (id INT NOT NULL, label TEXT, price DOUBLE, ok BOOL);",
            "Table 'nope' does not exist.",
            "Unknown command '.foo'. Type .help for a list of commands."));
    }

    [Fact]
    public void Run_Help_ShouldListAvailableCommands()
    {
        string output = RunRepl(".help\n");

        output.Should().Contain(".tables").And.Contain(".schema").And.Contain(".exit");
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("QUIT;")]
    public void Run_BareExitOrQuit_ShouldStopWithoutExecutingFurtherInput(string command)
    {
        RunRepl(command + "\nCREATE TABLE never (id INT);\n").Should().BeEmpty();
    }

    [Fact]
    public void Run_ShouldIgnoreBlankLinesBetweenStatements()
    {
        RunRepl("\n\n   \nCREATE TABLE t (id INT);\n\n").Should().Be(Lines("Table 't' created."));
    }

    [Fact]
    public void Run_LastStatementWithoutSemicolonAtEndOfInput_ShouldStillBeExecuted()
    {
        RunRepl("CREATE TABLE e (id INT)").Should().Be(Lines("Table 'e' created."));
    }

    [Fact]
    public void Run_InInteractiveMode_ShouldShowPromptsAndContinuationPrompts()
    {
        string output = RunRepl("CREATE TABLE t\n(id INT);\n.exit\n", interactive: true);

        output.Should().Contain(Repl.Prompt);
        output.Should().Contain(Repl.ContinuationPrompt);
        output.Should().Contain("Table 't' created.");
    }

    [Fact]
    public void Run_CommentOnlyLine_ShouldNotSwallowFollowingDotCommands()
    {
        RunRepl("-- note\n.tables\n").Should().Be(Lines("(no tables)"));
    }

    [Fact]
    public void Run_MultiLineBlockCommentOnly_ShouldBeIgnored()
    {
        RunRepl("/* start\nend */\n.tables\n").Should().Be(Lines("(no tables)"));
    }

    [Theory]
    [InlineData("SELECT * FROM t;", true)]
    [InlineData("SELECT * FROM t;   ", true)]
    [InlineData(";", true)]
    [InlineData("SELECT * FROM t", false)]
    [InlineData("", false)]
    [InlineData("INSERT INTO t VALUES (';')", false)]
    [InlineData("INSERT INTO t VALUES ('a'';", false)]
    [InlineData("SELECT 1 -- done;", false)]
    [InlineData("SELECT * FROM t; -- done", true)]
    [InlineData("SELECT /* ; */ 1", false)]
    [InlineData("SELECT /* unterminated;", false)]
    [InlineData("INSERT INTO t VALUES ('a--b');", true)]
    [InlineData("SELECT 'a/*b';", true)]
    public void IsStatementComplete_ShouldIgnoreSemicolonsInsideStringsAndComments(string text, bool expected)
    {
        Repl.IsStatementComplete(text).Should().Be(expected);
    }

    [Fact]
    public void IsStatementComplete_ShouldAgreeWithLexerOnRandomText()
    {
        const string alphabet = "ab1;'\"-/* \n\r\t(),.";
        var rng = new Random(2026);

        for (int i = 0; i < 20000; i++)
        {
            string text = string.Concat(Enumerable.Range(0, rng.Next(0, 25)).Select(_ => alphabet[rng.Next(alphabet.Length)]));

            bool expected;
            try
            {
                var tokens = new Lexer(text).Tokenize();
                expected = tokens.Count >= 2 && tokens[^2].Type == TokenType.Semicolon;
            }
            catch (SqlSyntaxException ex) when (ex.Message.Contains("Unterminated"))
            {
                expected = false;
            }
            catch (SqlSyntaxException)
            {
                continue; // інша лексична помилка (наприклад, '!'): сканеру REPL вона не відома
            }

            Repl.IsStatementComplete(text).Should().Be(expected, $"text was: {text.Replace("\n", "\\n").Replace("\r", "\\r")}");
        }
    }

    [Fact]
    public void Run_WhenEngineThrowsANonMiniSqlException_ShouldReportInternalErrorAndFlushFailure()
    {
        var db = DatabaseEngine.Open(_dbPath);
        db.Dispose(); // після Dispose рушій кидає ObjectDisposedException, а це не MiniSqlException
        var output = new StringWriter();

        new Repl(db, new StringReader("SELECT 1 FROM t;\n"), output, interactive: false).Run();

        output.ToString().Should().Contain("Internal error (ObjectDisposedException)");
        output.ToString().Should().Contain("Error: could not flush changes to disk");
    }

    [Fact]
    public void Run_TwoStatementsInOneInput_ShouldFlushAfterTheInsertBeforeTheSelectPrints()
    {
        var disk = new SpyDisk();
        using var db = DatabaseEngine.Open(disk);
        db.Query("CREATE TABLE t (id INT NOT NULL)");
        db.Flush();
        int flushesBefore = disk.FlushCalls;
        var printed = new List<(string Text, int Flushes)>();
        var output = new RecordingWriter(disk, printed);

        new Repl(db, new StringReader("INSERT INTO t VALUES (7); SELECT id FROM t;\n"), output, interactive: false).Run();

        printed.Single(p => p.Text.Contains("(1 row)")).Flushes
            .Should().BeGreaterThan(flushesBefore, "the INSERT must be flushed before the SELECT result is printed");
    }

    private sealed class RecordingWriter(SpyDisk disk, List<(string Text, int Flushes)> printed) : StringWriter
    {
        public override void WriteLine(string? value) => printed.Add((value ?? string.Empty, disk.FlushCalls));
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
