using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;
using Xunit.Sdk;

namespace MiniSQL.Tests.Fuzzing;

public class CatalogFuzzTests
{
    private static byte[] BuildValidCatalogPage()
    {
        var disk = new InMemoryDiskManager();
        using var pool = new BufferPoolManager(disk, poolSize: 8);
        var catalog = CatalogManager.CreateNew(pool);

        catalog.CreateTable("users", new Schema([
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("email", DataType.String, IsNullable: false),
            new ColumnDef("score", DataType.Double, IsNullable: true)
        ]));

        catalog.CreateTable("orders", new Schema([
            new ColumnDef("order_id", DataType.Int32, IsNullable: false),
            new ColumnDef("paid", DataType.Boolean, IsNullable: true)
        ]));

        pool.FlushAllPages();
        return disk.Snapshot(CatalogManager.CatalogPageId);
    }

    [Fact]
    public void Fuzzing_MutatedCatalogPage_ShouldOnlyThrowCorruptedPageException()
    {
        byte[] valid = BuildValidCatalogPage();
        int usedBytes = CatalogManager.HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(valid.AsSpan(10));

        var rng = new Random(555);
        int loaded = 0;
        int rejected = 0;

        for (int round = 0; round < 5000; round++)
        {
            byte[] mutated = (byte[])valid.Clone();

            for (int flips = rng.Next(1, 7); flips > 0; flips--)
            {
                // 90% змін потрапляють у корисну частину каталогу, решта кудись на сторінку
                int pos = rng.Next(10) < 9 ? rng.Next(0, usedBytes) : rng.Next(0, EngineConstants.PageSize);

                if (rng.Next(3) == 0)
                {
                    mutated[pos] = (byte)rng.Next(256);
                }
                else
                {
                    mutated[pos] ^= (byte)(1 << rng.Next(8));
                }
            }

            var disk = InMemoryDiskManager.FromPages(mutated);
            using var pool = new BufferPoolManager(disk, poolSize: 2);

            try
            {
                var catalog = CatalogManager.LoadExisting(pool);
                loaded++;

                foreach (var table in catalog.GetAllTables())
                {
                    table.Schema.Count.Should().BeGreaterThan(0);
                }
            }
            catch (CorruptedPageException)
            {
                rejected++;
            }
            catch (Exception ex) when (ex is not XunitException)
            {
                Assert.Fail($"Round {round}: unexpected {ex.GetType().Name}: {ex.Message}");
            }
        }

        loaded.Should().BeGreaterThan(100);
        rejected.Should().BeGreaterThan(100);
    }

    [Fact]
    public void Fuzzing_RandomPageZero_ShouldAlwaysBeRejectedAsCorrupted()
    {
        var rng = new Random(99);

        for (int round = 0; round < 2000; round++)
        {
            byte[] random = new byte[EngineConstants.PageSize];
            rng.NextBytes(random);

            var disk = InMemoryDiskManager.FromPages(random);
            using var pool = new BufferPoolManager(disk, poolSize: 2);

            Action act = () => CatalogManager.LoadExisting(pool);
            act.Should().Throw<CorruptedPageException>();
        }
    }

    [Theory]
    [InlineData("users")] // назва таблиці
    [InlineData("email")] // назва колонки
    public void LoadExisting_WithBlankIdentifier_ShouldThrowCorruptedPageException(string identifier)
    {
        byte[] page = BuildValidCatalogPage();
        byte[] needle = System.Text.Encoding.ASCII.GetBytes(identifier);

        int position = page.AsSpan().IndexOf((ReadOnlySpan<byte>)needle);
        position.Should().BeGreaterThan(0);

        // Назва тієї ж довжини, але з самих пробілів
        page.AsSpan(position, needle.Length).Fill((byte)' ');

        var disk = InMemoryDiskManager.FromPages(page);
        using var pool = new BufferPoolManager(disk, poolSize: 2);

        Action act = () => CatalogManager.LoadExisting(pool);
        act.Should().Throw<CorruptedPageException>();
    }
}
