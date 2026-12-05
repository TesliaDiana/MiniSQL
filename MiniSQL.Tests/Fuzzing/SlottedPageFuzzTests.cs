using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;
using Xunit.Sdk;

namespace MiniSQL.Tests.Fuzzing;

public class SlottedPageFuzzTests
{
    // Зміщення полів заголовка сторінки (формат див. SlottedPage.cs)
    private const int SlotCountOffset = 8;
    private const int FreeSpacePointerOffset = 10;
    private const int PageTypeOffset = 12;

    private static readonly byte[] InsertProbe = [1, 2, 3, 4, 5, 6, 7, 8];

    private static readonly Schema FuzzSchema = new([
        new ColumnDef("id", DataType.Int32, IsNullable: false),
        new ColumnDef("title", DataType.String, IsNullable: true),
        new ColumnDef("score", DataType.Double, IsNullable: true),
        new ColumnDef("flag", DataType.Boolean, IsNullable: true)
    ]);

    private static byte[] BuildStructuredPage(Random rng)
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        rng.NextBytes(raw);

        int slotCount = rng.Next(0, 24);
        int minFree = SlottedPage.HeaderSize + slotCount * SlottedPage.SlotSize;
        int freePtr = rng.Next(minFree, EngineConstants.PageSize + 1);
        ushort pageType = rng.Next(20) == 0 ? (ushort)rng.Next(0, 5) : SlottedPage.DataPageType;

        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(0), (uint)rng.Next());
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), (uint)rng.Next());
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(SlotCountOffset), (ushort)slotCount);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(FreeSpacePointerOffset), (ushort)freePtr);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(PageTypeOffset), pageType);

        // Одна сторінка з п'яти отримує один "отруєний" слот із випадковими offset/length
        int poisonedSlot = slotCount > 0 && rng.Next(5) == 0 ? rng.Next(slotCount) : -1;

        int cursor = EngineConstants.PageSize; // живі слоти розкладаємо від кінця сторінки вниз, без перетинів

        for (int slot = 0; slot < slotCount; slot++)
        {
            ushort offset;
            ushort length;

            if (slot == poisonedSlot)
            {
                offset = (ushort)rng.Next(0, 65536);
                length = (ushort)rng.Next(0, 65536);
            }
            else if (freePtr >= EngineConstants.PageSize || rng.Next(5) == 0)
            {
                offset = 0; // tombstone
                length = 0;
            }
            else
            {
                int maxLength = Math.Min(200, cursor - freePtr);
                if (maxLength < 1)
                {
                    offset = 0; // місця немає: tombstone
                    length = 0;
                }
                else
                {
                    length = (ushort)rng.Next(1, maxLength + 1);
                    cursor -= length;
                    offset = (ushort)cursor;
                }
            }

            int pos = SlottedPage.HeaderSize + slot * SlottedPage.SlotSize;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(pos), offset);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(pos + 2), length);
        }

        return raw;
    }

    private static byte[] BuildValidPage()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 3);

        for (int i = 0; i < 5; i++)
        {
            page.TryInsertTuple(Enumerable.Repeat((byte)0xAB, 20).ToArray(), out _).Should().BeTrue();
        }

        return raw;
    }

    private static void DecodeAndCheckRoundTrip(ReadOnlySpan<byte> bytes, string context)
    {
        Tuple decoded;
        try
        {
            decoded = TupleSerializer.Deserialize(bytes, FuzzSchema);
        }
        catch (CorruptedPageException)
        {
            return;
        }

        // Якщо десеріалізатор прийняв байти, повторне кодування й декодування мають дати той самий рядок
        byte[] encoded = new byte[TupleSerializer.CalculateSerializedSize(decoded, FuzzSchema)];
        TupleSerializer.Serialize(decoded, FuzzSchema, encoded);

        TupleSerializer.Deserialize(encoded, FuzzSchema).Should().Be(decoded, context);
    }

    private static void ExerciseLoadedPage(SlottedPage page, byte[] raw, string context)
    {
        var before = new List<(ushort Slot, byte[] Bytes)>();

        for (ushort slot = 0; slot < page.SlotCount; slot++)
        {
            if (!page.TryGetTupleBytes(slot, out var bytes))
            {
                continue;
            }

            before.Add((slot, bytes.ToArray()));
            DecodeAndCheckRoundTrip(bytes, context);
        }

        page.LiveTupleCount.Should().Be(before.Count, context);

        // Ущільнення не має змінювати жодного живого запису й номерів слотів
        page.Compact();
        foreach (var (slot, expected) in before)
        {
            page.TryGetTupleBytes(slot, out var after).Should().BeTrue(context);
            after.SequenceEqual(expected).Should().BeTrue($"{context}: slot {slot} was changed by Compact");
        }

        if (page.TryInsertTuple(InsertProbe, out ushort newSlot))
        {
            page.GetTupleBytes(newSlot).SequenceEqual(InsertProbe).Should().BeTrue(context);
        }

        _ = SlottedPage.Load(raw); // сторінка після операцій залишається валідною
    }

    [Fact]
    public void Fuzzing_StructuredRandomPages_ShouldOnlyThrowCorruptedPageException_AndStayConsistentWhenLoaded()
    {
        var rng = new Random(20240607);
        int loaded = 0;
        int rejected = 0;

        for (int iteration = 0; iteration < 5000; iteration++)
        {
            byte[] raw = BuildStructuredPage(rng);
            string context = $"iteration {iteration}";

            SlottedPage page;
            try
            {
                page = SlottedPage.Load(raw);
            }
            catch (CorruptedPageException)
            {
                rejected++;
                continue;
            }
            catch (Exception ex) when (ex is not XunitException)
            {
                Assert.Fail($"{context}: Load threw unexpected {ex.GetType().Name}: {ex.Message}");
                return;
            }

            loaded++;

            try
            {
                ExerciseLoadedPage(page, raw, context);
            }
            catch (Exception ex) when (ex is not XunitException)
            {
                Assert.Fail($"{context}: operation on a loaded page threw {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Захист від порожнього фаззингу: має бути і прийняті, і відхилені сторінки
        loaded.Should().BeGreaterThan(500);
        rejected.Should().BeGreaterThan(100);
    }

    [Fact]
    public void Load_WithBoundaryHeaderAndSlotValues_ShouldOnlyThrowCorruptedPageException()
    {
        ushort[] boundary = [0, 1, 15, 16, 17, 20, 4079, 4080, 4095, 4096, 4097, 32768, 65535];

        // Зміщення 16 та 18 це Offset та Length слота 0
        foreach (int fieldOffset in new[] { SlotCountOffset, FreeSpacePointerOffset, PageTypeOffset, 16, 18 })
        {
            foreach (ushort value in boundary)
            {
                byte[] raw = BuildValidPage();
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(fieldOffset), value);
                string context = $"byte {fieldOffset} set to {value}";

                try
                {
                    var page = SlottedPage.Load(raw);
                    ExerciseLoadedPage(page, raw, context);
                }
                catch (CorruptedPageException)
                {
                    // Дозволено: структура пошкоджена
                }
                catch (Exception ex) when (ex is not XunitException)
                {
                    Assert.Fail($"{context}: unexpected {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }
}
