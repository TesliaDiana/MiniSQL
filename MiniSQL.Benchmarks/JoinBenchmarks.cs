using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using MiniSQL.Core.Engine;

namespace MiniSQL.Benchmarks;

/// <summary>
/// INNER JOIN двох таблиць по N рядків (збіг 1:1). Nested Loop Join має складність O(N*M),
/// тож при зростанні N у 10 разів час має зростати приблизно у 100 разів.
/// SeqScan це базова лінія O(N): накладні витрати ітераторної моделі без JOIN.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 1, iterationCount: 5)]
public class JoinBenchmarks
{
    private string _path = "";
    private DatabaseEngine? _db;

    [Params(100, 1_000, 5_000)]
    public int N { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), $"minisql_join_bench_{Guid.NewGuid():N}.db");
        _db = DatabaseEngine.Open(_path, poolSize: 128);

        _db.Query("CREATE TABLE a (id INT NOT NULL, v INT)");
        _db.Query("CREATE TABLE b (a_id INT NOT NULL, w INT)");

        InsertRows("a", i => $"({i}, {i % 10})");
        InsertRows("b", i => $"({i}, {i % 7})");
    }

    private void InsertRows(string table, Func<int, string> row)
    {
        const int chunk = 500;

        for (int start = 0; start < N; start += chunk)
        {
            int count = Math.Min(chunk, N - start);
            string values = string.Join(", ", Enumerable.Range(start, count).Select(row));
            _db!.Query($"INSERT INTO {table} VALUES {values}");
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _db?.Dispose();

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    [Benchmark(Baseline = true)]
    public int SeqScan() => _db!.Query("SELECT id FROM a").Rows.Count;

    [Benchmark]
    public int InnerJoin() => _db!.Query("SELECT a.id, b.w FROM a INNER JOIN b ON a.id = b.a_id").Rows.Count;
}
