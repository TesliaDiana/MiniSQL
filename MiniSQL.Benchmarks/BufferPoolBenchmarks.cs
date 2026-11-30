using BenchmarkDotNet.Attributes;
using MiniSQL.Core.Storage;

namespace MiniSQL.Benchmarks;

public enum AccessPattern
{
    /// <summary>90% звернень припадає на 3 "гарячі" сторінки.</summary>
    Hot,

    /// <summary>Рівномірний доступ до всіх сторінок: найгірший випадок для кешу.</summary>
    Uniform
}

/// <summary>
/// Час 10 000 запитів читання сторінок із файлу при різному розмірі буферного пулу.
/// Кожен виклик починає з порожнього пулу. Hit ratio виводить окрема команда: --hit-ratio.
/// </summary>
[MemoryDiagnoser]
public class BufferPoolBenchmarks
{
    public const int PageCount = 100;
    public const int Accesses = 10_000;
    public const int HotPages = 3;

    private string _path = "";
    private DiskStorageManager? _disk;
    private uint[] _sequence = [];

    [Params(5, 20, 100)]
    public int PoolSize { get; set; }

    [Params(AccessPattern.Hot, AccessPattern.Uniform)]
    public AccessPattern Pattern { get; set; }

    public static uint[] BuildSequence(AccessPattern pattern)
    {
        var rng = new Random(12345);
        var sequence = new uint[Accesses];

        for (int i = 0; i < sequence.Length; i++)
        {
            sequence[i] = pattern == AccessPattern.Hot
                ? (uint)(rng.NextDouble() < 0.9 ? rng.Next(HotPages) : rng.Next(HotPages, PageCount))
                : (uint)rng.Next(PageCount);
        }

        return sequence;
    }

    public static DiskStorageManager CreateDisk(string path)
    {
        var disk = new DiskStorageManager(path);
        for (int i = 0; i < PageCount; i++)
        {
            disk.AllocatePage();
        }

        return disk;
    }

    [GlobalSetup]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), $"minisql_pool_bench_{Guid.NewGuid():N}.db");
        _disk = CreateDisk(_path);
        _sequence = BuildSequence(Pattern);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _disk?.Dispose();

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    [Benchmark(OperationsPerInvoke = Accesses)]
    public long FetchPages()
    {
        var pool = new BufferPoolManager(_disk!, PoolSize);
        long checksum = 0;

        foreach (uint pageId in _sequence)
        {
            var frame = pool.FetchPage(pageId);
            checksum += frame.Data[0];
            pool.UnpinPage(pageId, isDirty: false);
        }

        return checksum;
    }
}

/// <summary>Друкує Cache Hit Ratio для тих самих навантажень: dotnet run -c Release -- --hit-ratio</summary>
internal static class HitRatioReport
{
    public static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), $"minisql_hitratio_{Guid.NewGuid():N}.db");

        try
        {
            using var disk = BufferPoolBenchmarks.CreateDisk(path);

            Console.WriteLine($"{BufferPoolBenchmarks.Accesses} page requests over {BufferPoolBenchmarks.PageCount} pages");
            Console.WriteLine("| Pattern | Pool | Hits | Misses | Hit ratio |");
            Console.WriteLine("|---------|-----:|-----:|-------:|----------:|");

            foreach (var pattern in Enum.GetValues<AccessPattern>())
            {
                uint[] sequence = BufferPoolBenchmarks.BuildSequence(pattern);

                foreach (int poolSize in new[] { 5, 20, 100 })
                {
                    var pool = new BufferPoolManager(disk, poolSize);

                    foreach (uint pageId in sequence)
                    {
                        pool.FetchPage(pageId);
                        pool.UnpinPage(pageId, isDirty: false);
                    }

                    Console.WriteLine(
                        $"| {pattern} | {poolSize} | {pool.CacheHits} | {pool.CacheMisses} | {pool.CacheHitRatio:P1} |");
                }
            }
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
