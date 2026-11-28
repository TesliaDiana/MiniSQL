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

string dbPath = args.Length > 0 ? args[0] : "minisql.db";

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

try
{
    using var db = DatabaseEngine.Open(dbPath);
    bool interactive = !Console.IsInputRedirected;

    if (interactive)
    {
        Console.WriteLine($"Database: {Path.GetFullPath(dbPath)}");
    }

    new Repl(db, Console.In, Console.Out, interactive).Run();
    return 0;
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
