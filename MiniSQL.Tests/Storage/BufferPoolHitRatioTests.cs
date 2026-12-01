using FluentAssertions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;

namespace MiniSQL.Tests.Storage;

public class BufferPoolHitRatioTests
{
    private const int PageCount = 100;
    private const int Accesses = 10_000;
    private const int HotPages = 3;

    // 90% звернень припадає на HotPages сторінок, решта розкидана по інших
    private static uint[] HotSequence()
    {
        var rng = new Random(12345);
        var sequence = new uint[Accesses];

        for (int i = 0; i < sequence.Length; i++)
        {
            sequence[i] = (uint)(rng.NextDouble() < 0.9
                ? rng.Next(HotPages)
                : rng.Next(HotPages, PageCount));
        }

        return sequence;
    }

    private static uint[] UniformSequence()
    {
        var rng = new Random(12345);
        return Enumerable.Range(0, Accesses).Select(_ => (uint)rng.Next(PageCount)).ToArray();
    }

    private static double HitRatio(uint[] sequence, int poolSize)
    {
        var disk = new InMemoryDiskManager();
        for (int i = 0; i < PageCount; i++)
        {
            disk.AllocatePage();
        }

        using var pool = new BufferPoolManager(disk, poolSize);
        foreach (uint pageId in sequence)
        {
            pool.FetchPage(pageId);
            pool.UnpinPage(pageId, isDirty: false);
        }

        return pool.CacheHitRatio;
    }

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(100)]
    public void HotWorkload_ShouldKeepCacheHitRatioAbove85Percent(int poolSize)
    {
        HitRatio(HotSequence(), poolSize).Should().BeGreaterThan(0.85);
    }

    [Fact]
    public void UniformWorkload_ShouldHitRoughlyAsOftenAsPoolSizeOverPageCount()
    {
        var sequence = UniformSequence();

        HitRatio(sequence, 5).Should().BeLessThan(0.10);
        HitRatio(sequence, 20).Should().BeInRange(0.15, 0.25);
        HitRatio(sequence, 100).Should().BeGreaterThanOrEqualTo(0.98); // усі 100 сторінок поміщаються в кеш
    }

    [Fact]
    public void LargerPool_ShouldNeverLowerHitRatioOnTheSameWorkload()
    {
        var sequence = HotSequence();

        double small = HitRatio(sequence, 5);
        double medium = HitRatio(sequence, 20);
        double large = HitRatio(sequence, 100);

        medium.Should().BeGreaterThanOrEqualTo(small);
        large.Should().BeGreaterThanOrEqualTo(medium);
    }
}
