using BenchmarkDotNet.Attributes;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;
using MiniSQL.Core.Engine;
using Tuple = MiniSQL.Core.Common.Tuple;

namespace MiniSQL.Benchmarks;

/// <summary>
/// Пропускна здатність вставки: Mean це час одного INSERT (OperationsPerInvoke), ops/sec = 1 / Mean.
/// SlottedPage_* міряють лише серіалізацію в сторінки; Heap_* додають TableHeap та BufferPoolManager (диск у пам'яті).
/// </summary>
[MemoryDiagnoser]
public class InsertBenchmarks
{
    private const int RowCount = 10_000;

    private static readonly Schema IntSchema = new(
    [
        new ColumnDef("a", DataType.Int32, IsNullable: false),
        new ColumnDef("b", DataType.Int32, IsNullable: false),
        new ColumnDef("c", DataType.Int32, IsNullable: false)
    ]);

    private static readonly Schema TextSchema = new(
    [
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("s", DataType.String, IsNullable: false)
    ]);

    private Tuple[] _intRows = [];
    private Tuple[] _shortTextRows = [];
    private Tuple[] _longTextRows = [];
    private string[] _singleInserts = [];
    private string[] _batchInserts = [];

    [GlobalSetup]
    public void Setup()
    {
        string longText = new('x', 200);

        _intRows = Enumerable.Range(0, RowCount)
            .Select(i => new Tuple(new DataValue[] { i, i * 2, i * 3 })).ToArray();
        _shortTextRows = Enumerable.Range(0, RowCount)
            .Select(i => new Tuple(new DataValue[] { i, "user_" + i })).ToArray();
        _longTextRows = Enumerable.Range(0, RowCount)
            .Select(i => new Tuple(new DataValue[] { i, longText })).ToArray();
        
        _singleInserts = Enumerable.Range(0, RowCount)
            .Select(i => $"INSERT INTO t VALUES ({i}, {i * 2}, {i * 3})")
            .ToArray();

        const int batch = 500;
        _batchInserts = Enumerable.Range(0, RowCount / batch)
            .Select(chunk => "INSERT INTO t VALUES " + string.Join(", ",
                Enumerable.Range(chunk * batch, batch).Select(i => $"({i}, {i * 2}, {i * 3})")))
            .ToArray();
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = RowCount)]
    public int SlottedPage_IntRows() => FillPages(_intRows, IntSchema);

    [Benchmark(OperationsPerInvoke = RowCount)]
    public int SlottedPage_ShortStrings() => FillPages(_shortTextRows, TextSchema);

    [Benchmark(OperationsPerInvoke = RowCount)]
    public int SlottedPage_LongStrings() => FillPages(_longTextRows, TextSchema);

    [Benchmark(OperationsPerInvoke = RowCount)]
    public int Heap_IntRows() => InsertIntoHeap(_intRows, IntSchema);

    [Benchmark(OperationsPerInvoke = RowCount)]
    public int Heap_ShortStrings() => InsertIntoHeap(_shortTextRows, TextSchema);

    [Benchmark(OperationsPerInvoke = RowCount)]
    public int Heap_LongStrings() => InsertIntoHeap(_longTextRows, TextSchema);

    private static DatabaseEngine OpenEngine()
    {
        var db = DatabaseEngine.Open(new MemoryDisk(), poolSize: 1024);
        db.Query("CREATE TABLE t (a INT NOT NULL, b INT NOT NULL, c INT NOT NULL)");
        return db;
    }

    /// <summary>Повний шлях: Lexer, Parser, Binder, InsertExecutor, TableHeap для одного рядка за інструкцію.</summary>
    [Benchmark(OperationsPerInvoke = RowCount)]
    public int Engine_Sql_OneRowPerStatement()
    {
        using var db = OpenEngine();
        int total = 0;

        foreach (string sql in _singleInserts)
        {
            total += db.Query(sql).RowsAffected;
        }

        return total;
    }

    /// <summary>Той самий обсяг, але по 500 рядків в одній інструкції: вартість парсингу ділиться на 500.</summary>
    [Benchmark(OperationsPerInvoke = RowCount)]
    public int Engine_Sql_BatchesOf500()
    {
        using var db = OpenEngine();
        int total = 0;

        foreach (string sql in _batchInserts)
        {
            total += db.Query(sql).RowsAffected;
        }

        return total;
    }

    private static int FillPages(Tuple[] rows, Schema schema)
    {
        int pageCount = 1;
        byte[] buffer = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(buffer, 0);
        Span<byte> scratch = stackalloc byte[512];

        foreach (var row in rows)
        {
            int size = TupleSerializer.CalculateSerializedSize(row, schema);
            Span<byte> bytes = scratch[..size];
            TupleSerializer.Serialize(row, schema, bytes);

            if (!page.TryInsertTuple(bytes, out _))
            {
                buffer = new byte[EngineConstants.PageSize];
                page = SlottedPage.Initialize(buffer, (uint)pageCount++);
                page.TryInsertTuple(bytes, out _);
            }
        }

        return pageCount;
    }

    private static int InsertIntoHeap(Tuple[] rows, Schema schema)
    {
        using var pool = new BufferPoolManager(new MemoryDisk(), poolSize: 1024);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), schema);

        foreach (var row in rows)
        {
            heap.InsertTuple(row);
        }

        return pool.CachedPageCount;
    }
}
