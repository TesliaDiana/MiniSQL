using System.Text.Json;
using BenchmarkDotNet.Attributes;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Storage;
using Tuple = MiniSQL.Core.Common.Tuple;

namespace MiniSQL.Benchmarks;

public sealed record RowDto(int Id, string Name, int? Score);

/// <summary>
/// Вичитування 50 000 рядків: бінарні сторінки (у пам'яті та через TableHeap з файлу) проти JSON (з файлу та з пам'яті).
/// </summary>
[MemoryDiagnoser]
public class DeserializationBenchmarks
{
    private const int RowCount = 50_000;

    private static readonly Schema RowSchema = new(
    [
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("name", DataType.String, IsNullable: false),
        new ColumnDef("score", DataType.Int32, IsNullable: true)
    ]);

    private readonly List<byte[]> _pages = new();
    private string _jsonPath = "";
    private byte[] _jsonBytes = [];
    private string _dbPath = "";
    private DiskStorageManager? _disk;
    private BufferPoolManager? _pool;
    private TableHeap? _heap;

    private static Tuple ToTuple(RowDto row) =>
        new(new DataValue[] { row.Id, row.Name, row.Score is int score ? score : DataValue.Null });

    [GlobalSetup]
    public void Setup()
    {
        var rows = Enumerable.Range(0, RowCount)
            .Select(i => new RowDto(i, "user_" + i, i % 5 == 0 ? null : i * 3))
            .ToList();

        // 1) бінарні сторінки в пам'яті
        byte[] buffer = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(buffer, 0);
        _pages.Add(buffer);

        foreach (var row in rows)
        {
            var tuple = ToTuple(row);
            byte[] bytes = new byte[TupleSerializer.CalculateSerializedSize(tuple, RowSchema)];
            TupleSerializer.Serialize(tuple, RowSchema, bytes);

            if (!page.TryInsertTuple(bytes, out _))
            {
                buffer = new byte[EngineConstants.PageSize];
                page = SlottedPage.Initialize(buffer, (uint)_pages.Count);
                _pages.Add(buffer);
                page.TryInsertTuple(bytes, out _);
            }
        }

        // 2) JSON на диску та в пам'яті
        _jsonBytes = JsonSerializer.SerializeToUtf8Bytes(rows);
        _jsonPath = Path.Combine(Path.GetTempPath(), $"minisql_json_bench_{Guid.NewGuid():N}.json");
        File.WriteAllBytes(_jsonPath, _jsonBytes);

        // 3) бінарний файл БД: пул менший за таблицю, тож сторінки читаються з диска
        _dbPath = Path.Combine(Path.GetTempPath(), $"minisql_heap_bench_{Guid.NewGuid():N}.db");
        _disk = new DiskStorageManager(_dbPath);
        _pool = new BufferPoolManager(_disk, poolSize: 64);
        _heap = new TableHeap(_pool, TableHeap.CreateFirstPage(_pool), RowSchema);

        foreach (var row in rows)
        {
            _heap.InsertTuple(ToTuple(row));
        }

        _pool.FlushAllPages();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _pool?.Dispose();
        _disk?.Dispose();

        foreach (string path in new[] { _jsonPath, _dbPath })
        {
            if (path.Length > 0 && File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Benchmark(Baseline = true)]
    public long SlottedPage_InMemoryBuffers()
    {
        long sum = 0;

        foreach (byte[] buffer in _pages)
        {
            var page = SlottedPage.Load(buffer);

            for (ushort slot = 0; slot < page.SlotCount; slot++)
            {
                if (!page.TryGetTupleBytes(slot, out var bytes))
                {
                    continue;
                }

                sum += TupleSerializer.Deserialize(bytes, RowSchema)[0].AsInt32;
            }
        }

        return sum;
    }

    [Benchmark]
    public long TableHeap_ScanFromFile()
    {
        long sum = 0;

        foreach (var (_, tuple) in _heap!.Scan())
        {
            sum += tuple[0].AsInt32;
        }

        return sum;
    }

    [Benchmark]
    public long Json_FromFile()
    {
        using var stream = File.OpenRead(_jsonPath);
        var rows = JsonSerializer.Deserialize<List<RowDto>>(stream)!;

        long sum = 0;
        foreach (var row in rows)
        {
            sum += row.Id;
        }

        return sum;
    }

    [Benchmark]
    public long Json_FromMemory()
    {
        var rows = JsonSerializer.Deserialize<List<RowDto>>(_jsonBytes)!;

        long sum = 0;
        foreach (var row in rows)
        {
            sum += row.Id;
        }

        return sum;
    }
}
