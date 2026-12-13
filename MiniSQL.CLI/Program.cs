using System.Text;
using MiniSQL.CLI;
using MiniSQL.Core.Engine;
using MiniSQL.Core.Exceptions;

if (args.Length > 0 && args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: dotnet run --project MiniSQL.CLI -- [database-file]");
    Console.WriteLine("If no file is given, 'minisql.db' in the current directory is used.");
    return 0;
}

if (args.Length > 0 && args[0].StartsWith('-'))
{
    Console.Error.WriteLine($"Unknown option '{args[0]}'. Use --help.");
    return 2;
}

string dbPath = args.Length > 0 ? args[0] : "minisql.db";

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

DatabaseEngine db;
try
{
    db = DatabaseEngine.Open(dbPath);
}
catch (MiniSqlException ex)
{
    Console.Error.WriteLine($"Cannot open database '{dbPath}': {ex.Message}");
    return 1;
}
catch (IOException ex)
{
    Console.Error.WriteLine($"Cannot access database file '{dbPath}': {ex.Message}");
    return 1;
}
catch (UnauthorizedAccessException ex)
{
    Console.Error.WriteLine($"Cannot access database file '{dbPath}': {ex.Message}");
    return 1;
}

int exitCode = 0;
try
{
    bool interactive = !Console.IsInputRedirected;

    if (interactive)
    {
        Console.WriteLine($"Database: {Path.GetFullPath(dbPath)}");
    }

    new Repl(db, Console.In, Console.Out, interactive).Run();
}
finally
{
    try
    {
        db.Dispose();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Error: could not save database '{dbPath}': {ex.Message}");
        exitCode = 1;
    }
}

return exitCode;
