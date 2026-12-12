using MiniSQL.Core.Binding;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Engine;

/// <summary>
/// Публічний фасад рушія: SQL-рядок -> Lexer -> Parser -> Binder -> виконання -> QueryResult.
/// Рушій однопотоковий: не викликай його методи одночасно з різних потоків.
/// </summary>
public sealed class DatabaseEngine : IDisposable
{
    public const int DefaultPoolSize = 64;

    private readonly IDiskManager _disk;
    private readonly BufferPoolManager _pool;
    private readonly CatalogManager _catalog;
    private readonly Binder _binder;
    private readonly SelectPlanner _selectPlanner;
    private readonly CreateTableExecutor _createTable;
    private readonly DropTableExecutor _dropTable;
    private readonly InsertExecutor _insert;
    private readonly UpdateExecutor _update;
    private readonly DeleteExecutor _delete;
    private bool _disposed;

    private DatabaseEngine(IDiskManager disk, BufferPoolManager pool, CatalogManager catalog)
    {
        _disk = disk;
        _pool = pool;
        _catalog = catalog;
        _binder = new Binder(catalog);
        _selectPlanner = new SelectPlanner(catalog);
        _createTable = new CreateTableExecutor(catalog);
        _dropTable = new DropTableExecutor(catalog);
        _insert = new InsertExecutor(catalog);
        _update = new UpdateExecutor(catalog);
        _delete = new DeleteExecutor(catalog);
    }

    /// <summary>
    /// Відкриває існуючий файл БД або створює новий (порожній файл ініціалізується каталогом на Page 0).
    /// Відсутні каталоги шляху створюються; помилково введений шлях дає нову порожню БД, а не помилку.
    /// </summary>
    public static DatabaseEngine Open(string filePath, int poolSize = DefaultPoolSize) =>
        Open(new DiskStorageManager(filePath), poolSize);

    internal static DatabaseEngine Open(IDiskManager disk, int poolSize = DefaultPoolSize)
    {
        BufferPoolManager? pool = null;

        try
        {
            pool = new BufferPoolManager(disk, poolSize);
            bool isNew = disk.PageCount == 0;
            var catalog = isNew
                ? CatalogManager.CreateNew(pool)
                : CatalogManager.LoadExisting(pool);

            if (isNew)
            {
                // Інакше заголовок каталогу лишається лише в пулі, а на диску Page 0 це самі нулі
                pool.FlushAllPages();
            }

            return new DatabaseEngine(disk, pool, catalog);
        }
        catch
        {
            // Якщо відкриття не вдалося, звільняємо файл, щоб його можна було видалити чи виправити.
            // Вторинний збій при звільненні не має ні лишати файл відкритим, ні маскувати першу помилку.
            try { pool?.Dispose(); } catch { }
            try { disk.Dispose(); } catch { }
            throw;
        }
    }

    public IReadOnlyCollection<TableMetadata> GetTables()
    {
        ThrowIfDisposed();
        return _catalog.GetAllTables();
    }

    /// <summary>Виконує рівно одну SQL-інструкцію.</summary>
    public QueryResult Query(string sql)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sql);

        return ExecuteStatement(Parser.Parse(sql));
    }

    /// <summary>
    /// Виконує скрипт із кількох інструкцій через ';'. Спочатку розбирається весь скрипт,
    /// тому синтаксична помилка не залишає наполовину виконаного скрипта.
    /// </summary>
    public IReadOnlyList<QueryResult> ExecuteScript(string sql)
    {
        var results = new List<QueryResult>();
        ExecuteScript(sql, results.Add);
        return results;
    }

    /// <summary>
    /// Те саме, що ExecuteScript(sql), але результат кожної інструкції передається в onResult одразу
    /// після її виконання. Якщо пізніша інструкція впаде, результати попередніх уже доставлені.
    /// </summary>
    public void ExecuteScript(string sql, Action<QueryResult> onResult)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(onResult);

        foreach (var statement in Parser.ParseAll(sql))
        {
            onResult(ExecuteStatement(statement));
        }
    }

    /// <summary>Скидає всі змінені сторінки на диск, не закриваючи БД.</summary>
    public void Flush()
    {
        ThrowIfDisposed();
        _pool.FlushAllPages();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _pool.Dispose(); // скидає брудні сторінки на диск
        }
        finally
        {
            _disk.Dispose();
        }
    }

    private QueryResult ExecuteStatement(StatementNode statement)
    {
        // Binder викликається саме тут, після виконання попередніх інструкцій скрипта,
        // тому CREATE TABLE та INSERT в одному скрипті працюють
        var bound = _binder.Bind(statement);

        switch (bound)
        {
            case BoundCreateTableStatement createStmt:
                _createTable.Execute(createStmt);
                return QueryResult.ForCommand(0, $"Table '{createStmt.TableName}' created.");

            case BoundDropTableStatement dropStmt:
                _dropTable.Execute(dropStmt);
                return QueryResult.ForCommand(0, $"Table '{dropStmt.TableName}' dropped.");

            case BoundInsertStatement insertStmt:
                {
                    int inserted = _insert.Execute(insertStmt);
                    return QueryResult.ForCommand(inserted, $"{inserted} row(s) inserted.");
                }

            case BoundUpdateStatement updateStmt:
                {
                    int updated = _update.Execute(updateStmt);
                    return QueryResult.ForCommand(updated, $"{updated} row(s) updated.");
                }

            case BoundDeleteStatement deleteStmt:
                {
                    int deleted = _delete.Execute(deleteStmt);
                    return QueryResult.ForCommand(deleted, $"{deleted} row(s) deleted.");
                }

            case BoundSelectStatement selectStmt:
                {
                    var rows = _selectPlanner.Build(selectStmt).ReadAll();
                    return QueryResult.ForQuery(selectStmt.OutputSchema, rows);
                }

            default:
                throw new ExecutionException($"Unsupported statement: {bound.GetType().Name}.");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
