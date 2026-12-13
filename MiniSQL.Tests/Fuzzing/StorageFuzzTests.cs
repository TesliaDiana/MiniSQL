using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Fuzzing;

public class StorageFuzzTests
{
    private static readonly Schema FuzzSchema = new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("title", DataType.String, IsNullable: true),
        new ColumnDef("score", DataType.Int32, IsNullable: true)
    ]);

    [Fact]
    public void Fuzzing_RandomByteArrays_ShouldNeverCrashDeserializerWithUnhandledException()
    {
        var rng = new Random(1337); // Фіксований seed для 100% відтворюваності тестів
        int rejected = 0;

        for (int iteration = 0; iteration < 500; iteration++)
        {
            int length = rng.Next(0, 256);
            byte[] randomBytes = new byte[length];
            rng.NextBytes(randomBytes);

            try
            {
                _ = TupleSerializer.Deserialize(randomBytes, FuzzSchema);
            }
            catch (CorruptedPageException)
            {
                // Очікувана безпечна реакція на сміттєві байти
                rejected++;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Iteration {iteration}: unexpected exception {ex.GetType().Name}: {ex.Message}");
            }
        }
        rejected.Should().BeGreaterThan(450);
    }

    [Fact]
    public void Fuzzing_BitFlipsInValidSlottedPage_ShouldOnlyThrowCorruptedPageExceptionOrSucceed()
    {
        var rng = new Random(4242);
        int survived = 0; 
        int rejected = 0;

        // Створюємо коректну сторінку з кількома серіалізованими кортежами
        byte[] validPage = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(validPage, pageId: 0);

        for (int i = 0; i < 10; i++)
        {
            var tuple = new Tuple([i, $"Item_{i}", i * 10]);
            byte[] serialized = new byte[TupleSerializer.CalculateSerializedSize(tuple, FuzzSchema)];
            TupleSerializer.Serialize(tuple, FuzzSchema, serialized);
            page.TryInsertTuple(serialized, out _).Should().BeTrue();
        }

        // 300 раундів випадкового псування (bit-flips у заголовку, директорії слотів та даних)
        for (int round = 0; round < 300; round++)
        {
            byte[] mutated = (byte[])validPage.Clone();

            int flips = rng.Next(1, 12);
            for (int f = 0; f < flips; f++)
            {
                int pos = rng.Next(0, EngineConstants.PageSize);
                mutated[pos] ^= (byte)(1 << rng.Next(0, 8));
            }

            try
            {
                var loaded = SlottedPage.Load(mutated);
                for (ushort slot = 0; slot < loaded.SlotCount; slot++)
                {
                    if (loaded.TryGetTupleBytes(slot, out var bytes))
                    {
                        _ = TupleSerializer.Deserialize(bytes, FuzzSchema);
                    }
                }
                survived++;
            }
            catch (CorruptedPageException)
            {
                // Єдиний дозволений тип винятку при пошкоджених даних
                rejected++;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Fuzz round {round}: unexpected {ex.GetType().Name}: {ex.Message}");
            }
        }
        survived.Should().BeGreaterThan(30); rejected.Should().BeGreaterThan(5);
    }

    [Fact]
    public void SlottedPage_Load_ShouldRejectSlotThatRunsPastPageEnd()
    {
        byte[] corrupted = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(corrupted, pageId: 0);
        page.TryInsertTuple([1, 2, 3, 4], out _);
        page.TryInsertTuple([5, 6, 7, 8], out _);

        // Накручуємо довжину слота 0 до 100: діапазон [4092..4192) виходить за межі сторінки
        int slot0LengthPos = SlottedPage.DataPageHeaderSize + 2;
        BinaryPrimitives.WriteUInt16LittleEndian(corrupted.AsSpan(slot0LengthPos), 100);

        Action act = () => _ = SlottedPage.Load(corrupted);
        act.Should().Throw<CorruptedPageException>();
    }
}
