using System.Buffers.Binary;
using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public class SlottedPageMutationTests
{
    private const int PageSize = EngineConstants.PageSize;

    // Зміщення полів заголовка (див. SlottedPage.cs): SlotCount = 8, FreeSpacePointer = 10, PageType = 12
    private static void Patch(byte[] raw, int slotCount, int freePointer, params (int Offset, int Length)[] slots)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(8), (ushort)slotCount);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(10), (ushort)freePointer);

        for (int i = 0; i < slots.Length; i++)
        {
            int position = SlottedPage.HeaderSize + i * SlottedPage.SlotSize;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(position), (ushort)slots[i].Offset);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(position + 2), (ushort)slots[i].Length);
        }
    }

    private static byte[] BuildRaw(int slotCount, int freePointer, params (int Offset, int Length)[] slots)
    {
        byte[] raw = new byte[PageSize];
        _ = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, slotCount, freePointer, slots);
        return raw;
    }

    private static Action LoadOf(byte[] raw) => () => _ = SlottedPage.Load(raw);

    // ---------- Initialize ----------

    [Fact]
    public void Initialize_ShouldZeroEverythingAfterTheHeader()
    {
        byte[] raw = Enumerable.Repeat((byte)0xFF, PageSize).ToArray();

        _ = SlottedPage.Initialize(raw, pageId: 5);

        raw.Skip(SlottedPage.HeaderSize).Should().OnlyContain(b => b == 0);
    }

    // ---------- Слоти за межами SlotCount та "напівтомбстоуни" ----------

    [Fact]
    public void SlotsBeyondSlotCount_ShouldBeTreatedAsAbsentEvenWhenDirectoryBytesAreNonZero()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 0, PageSize, (4000, 10));

        page.IsSlotOccupied(0).Should().BeFalse();
        page.TryGetTupleBytes(0, out _).Should().BeFalse();
        page.DeleteTuple(0).Should().BeFalse();
    }

    [Fact]
    public void UpdateOfSlotBeyondSlotCount_ShouldThrowStorageException()
    {
        Action act = () =>
        {
            byte[] raw = new byte[PageSize];
            var page = SlottedPage.Initialize(raw, pageId: 1);
            Patch(raw, 0, PageSize, (4000, 10));
            page.TryUpdateTuple(0, new byte[] { 1 });
        };

        act.Should().Throw<StorageException>().WithMessage("*out of range*");
    }

    [Fact]
    public void PartialTombstoneSlots_ShouldNotCountAsOccupied()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 2, PageSize, (0, 5), (4000, 0));

        page.IsSlotOccupied(0).Should().BeFalse();
        page.IsSlotOccupied(1).Should().BeFalse();
    }

    [Fact]
    public void Insert_ShouldNotReusePartialTombstoneAsDeletedSlot()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, PageSize, (4000, 0));

        page.TryInsertTuple(new byte[] { 1, 2, 3 }, out ushort slot).Should().BeTrue();

        slot.Should().Be(1);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(4000, 0)]
    public void DeleteTuple_OfPartialTombstone_ShouldTreatItAsLiveAndTombstoneIt(int offset, int length)
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, PageSize, (offset, length));

        page.DeleteTuple(0).Should().BeTrue();
        page.TryGetTupleBytes(0, out _).Should().BeFalse();
    }

    [Fact]
    public void UpdateTuple_OfSlotWithZeroLength_ShouldNotBeRejectedAsDeleted()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, PageSize, (4000, 0));

        page.TryUpdateTuple(0, new byte[] { 9 }).Should().BeTrue();

        page.TryGetTupleBytes(0, out var bytes).Should().BeTrue();
        bytes.Length.Should().Be(1);
        bytes[0].Should().Be(9);
    }

    // ---------- TryGetTupleBytes: межі ----------

    [Fact]
    public void GetTupleBytes_OfSlotWithZeroOffsetButNonZeroLength_ShouldThrowCorruptedPage()
    {
        Action act = () =>
        {
            byte[] raw = new byte[PageSize];
            var page = SlottedPage.Initialize(raw, pageId: 1);
            Patch(raw, 1, PageSize, (0, 5));
            page.TryGetTupleBytes(0, out _);
        };

        act.Should().ThrowExactly<CorruptedPageException>().WithMessage("*outside valid data region*");
    }

    [Theory]
    [InlineData(3999, 1)]  // починається перед FreeSpacePointer
    [InlineData(4090, 10)] // закінчується за межею сторінки
    public void GetTupleBytes_OfOutOfBoundsSlot_ShouldThrowCorruptedPage(int offset, int length)
    {
        Action act = () =>
        {
            byte[] raw = new byte[PageSize];
            var page = SlottedPage.Initialize(raw, pageId: 1);
            Patch(raw, 1, 4000, (offset, length));
            page.TryGetTupleBytes(0, out _);
        };

        act.Should().ThrowExactly<CorruptedPageException>().WithMessage("*outside valid data region*");
    }

    [Fact]
    public void GetTupleBytes_OfSlotEndingExactlyAtPageEnd_ShouldSucceed()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, 4000, (4000, 96));

        page.TryGetTupleBytes(0, out var bytes).Should().BeTrue();
        bytes.Length.Should().Be(96);
    }

    // ---------- Insert / Update: межі уплотнення ----------

    [Fact]
    public void Insert_WhenContiguousSpaceFitsExactly_ShouldNotCompact()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple(new byte[1000], out ushort first).Should().BeTrue();
        page.TryInsertTuple(new byte[1000], out _).Should().BeTrue();
        page.TryInsertTuple(new byte[1000], out _).Should().BeTrue();
        page.DeleteTuple(first).Should().BeTrue();

        page.ContiguousFreeSpace.Should().Be(1068); // 1096 - (16 + 3 * 4)

        page.TryInsertTuple(new byte[1068], out ushort reused).Should().BeTrue();

        reused.Should().Be(first);
        page.FreeSpacePointer.Should().Be(28); // без ущільнення новий запис лягає прямо перед старими
    }

    [Fact]
    public void Update_WhenContiguousSpaceFitsExactly_ShouldRelocateWithoutCompacting()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple(new byte[1000], out ushort first).Should().BeTrue();
        page.TryInsertTuple(new byte[1000], out ushort second).Should().BeTrue();
        page.TryInsertTuple(new byte[1000], out _).Should().BeTrue();
        page.DeleteTuple(first).Should().BeTrue();

        page.TryUpdateTuple(second, new byte[1068]).Should().BeTrue();

        page.FreeSpacePointer.Should().Be(28);
    }

    [Fact]
    public void Update_WithSameLength_ShouldUpdateInPlace()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        page.TryInsertTuple(new byte[] { 1, 2, 3, 4 }, out ushort slot).Should().BeTrue();
        ushort freeBefore = page.FreeSpacePointer;

        page.TryUpdateTuple(slot, new byte[] { 9, 9, 9, 9 }).Should().BeTrue();

        page.FreeSpacePointer.Should().Be(freeBefore);
        page.GetTupleBytes(slot).ToArray().Should().Equal(new byte[] { 9, 9, 9, 9 });
    }

    // ---------- Compact ----------

    [Fact]
    public void Compact_OfCompletelyFullPage_ShouldSucceedAndKeepTuple()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        page.TryInsertTuple(new byte[SlottedPage.MaxTupleSize], out ushort slot).Should().BeTrue();

        page.Compact();

        page.FreeSpacePointer.Should().Be(SlottedPage.HeaderSize + SlottedPage.SlotSize);
        page.GetTupleBytes(slot).Length.Should().Be(SlottedPage.MaxTupleSize);
    }

    [Fact]
    public void Compact_WhenLiveSlotsOverlapAndExceedSpace_ShouldThrowCorruptedPage()
    {
        Action act = () =>
        {
            byte[] raw = new byte[PageSize];
            var page = SlottedPage.Initialize(raw, pageId: 1);
            Patch(raw, 2, 1000, (1000, 3000), (1000, 3000));
            page.Compact();
        };

        act.Should().ThrowExactly<CorruptedPageException>().WithMessage("*compaction overflow*");
    }

    [Fact]
    public void Compact_ShouldZeroTheFreeSpaceLeftBehind()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        page.TryInsertTuple(Enumerable.Repeat((byte)0xAA, 100).ToArray(), out ushort first).Should().BeTrue();
        page.TryInsertTuple(Enumerable.Repeat((byte)0xBB, 100).ToArray(), out ushort second).Should().BeTrue();
        page.DeleteTuple(first).Should().BeTrue();

        page.Compact();

        raw.AsSpan(page.DirectoryEnd, page.FreeSpacePointer - page.DirectoryEnd).ToArray()
            .Should().OnlyContain(x => x == 0);
        page.GetTupleBytes(second).ToArray().Should().OnlyContain(x => x == 0xBB);
    }

    [Fact]
    public void Compact_ShouldTreatSlotWithZeroOffsetAndNonZeroLengthAsLive()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, PageSize, (0, 5));

        page.Compact();

        page.IsSlotOccupied(0).Should().BeTrue();
        page.FreeSpacePointer.Should().Be(PageSize - 5);
    }

    // ---------- Load: кожна умова валідації окремо ----------

    [Fact]
    public void Load_WithWrongPageType_ShouldThrowCorruptedPage()
    {
        byte[] raw = BuildRaw(0, PageSize);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(12), 0);

        LoadOf(raw).Should().ThrowExactly<CorruptedPageException>().WithMessage("*Invalid page type*");
    }

    [Theory]
    [InlineData(15)]
    [InlineData(4097)]
    public void Load_WithFreeSpacePointerOutsideValidRange_ShouldThrowCorruptedPage(int freePointer)
    {
        LoadOf(BuildRaw(0, freePointer))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*Corrupted FreeSpacePointer*");
    }

    [Theory]
    [InlineData(16)]
    [InlineData(4096)]
    public void Load_WithFreeSpacePointerAtBoundary_ShouldAccept(int freePointer)
    {
        LoadOf(BuildRaw(0, freePointer)).Should().NotThrow();
    }

    [Fact]
    public void Load_WhenSlotDirectoryOverlapsFreeSpacePointer_ShouldThrowButAcceptExactTouch()
    {
        LoadOf(BuildRaw(10, 30))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*slot directory end*");

        LoadOf(BuildRaw(1, 20, (0, 0))).Should().NotThrow(); // directory end == FreeSpacePointer
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(4000, 0)]
    public void Load_WithPartialTombstone_ShouldThrowCorruptedPage(int offset, int length)
    {
        LoadOf(BuildRaw(1, 4000, (offset, length)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*partial tombstone*");
    }

    [Fact]
    public void Load_WithSlotOutsideDataRegion_ShouldReportItsBounds()
    {
        LoadOf(BuildRaw(1, 4000, (4090, 10)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*[4090..4100)*");
    }

    [Fact]
    public void Load_WhenLiveLengthsExceedOccupiedRegion_ShouldThrowButAcceptExactFit()
    {
        LoadOf(BuildRaw(2, 4000, (4000, 90), (4000, 90)))
            .Should().ThrowExactly<CorruptedPageException>()
            .WithMessage("*total live slot lengths (180) exceed occupied data region (96)*");

        LoadOf(BuildRaw(2, 4000, (4000, 60), (4060, 36))).Should().NotThrow(); // 60 + 36 == 96
    }

    [Fact]
    public void Insert_ShouldCountPartialTombstoneAsNeitherLiveNorFreeWhenCheckingSpace()
    {
        // Слот 0 (4000, 0): "напівтумбстоун", не рахується живим.
        // Вставка на повну сторінку не має вважати його даними й мусить успішно вміститись.
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        Patch(raw, 1, PageSize, (4000, 0));

        page.TryInsertTuple(new byte[SlottedPage.MaxTupleSize - SlottedPage.SlotSize], out _)
            .Should().BeTrue();
    }

    [Fact]
    public void Insert_ShouldIgnoreGarbageInDirectoryBytesBeyondSlotCount()
    {
        byte[] raw = new byte[PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        page.TryInsertTuple(new byte[10], out _).Should().BeTrue();

        // Байти слота 1 за межею SlotCount заповнені сміттям: вони не мають вплинути на розрахунок місця
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(SlottedPage.HeaderSize + SlottedPage.SlotSize), 4000);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(SlottedPage.HeaderSize + SlottedPage.SlotSize + 2), 4000);

        page.TryInsertTuple(new byte[SlottedPage.MaxTupleSize - 10 - SlottedPage.SlotSize], out _)
            .Should().BeTrue();
    }

    [Fact]
    public void Load_WithOverlappingLiveSlots_ShouldThrowEvenWhenTotalLengthFits()
    {
        // 40 + 40 = 80 <= 96, але байти [4020..4040) належать обом слотам
        LoadOf(BuildRaw(2, 4000, (4000, 40), (4020, 40)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*overlap*");
    }

    [Fact]
    public void Load_WithSlotsTouchingAcrossA64ByteBoundary_ShouldAccept()
    {
        // Межа 64-бітного слова бітової карти (4032) лежить усередині першого слота
        LoadOf(BuildRaw(2, 4000, (4000, 64), (4064, 32))).Should().NotThrow();
    }

    [Fact]
    public void Load_WithOverlapOfOneByteAcrossWordBoundary_ShouldThrow()
    {
        // Другий слот заходить на останній байт першого: 4063
        LoadOf(BuildRaw(2, 4000, (4000, 64), (4063, 2)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*overlap*");
    }

    [Fact]
    public void Compact_WhenItThrows_ShouldLeaveThePageBytesUntouched()
    {
        byte[] raw = new byte[PageSize];
        byte[] before = [];

        Action act = () =>
        {
            var page = SlottedPage.Initialize(raw, pageId: 1);
            Patch(raw, 2, 1000, (1000, 3000), (1000, 3000));
            before = (byte[])raw.Clone();
            page.Compact();
        };

        act.Should().ThrowExactly<CorruptedPageException>().WithMessage("*compaction overflow*");
        raw.Should().Equal(before);
    }

    [Fact]
    public void Load_WithOverlapInsideWholeWordsOfALongSlot_ShouldThrow()
    {
        LoadOf(BuildRaw(2, 3000, (3000, 200), (3100, 10)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*overlap*");
    }

    [Fact]
    public void Load_WithOverlapInMiddleWordAboveLastWordBits_ShouldThrow()
    {
        LoadOf(BuildRaw(2, 3000, (3000, 170), (3110, 5)))
            .Should().ThrowExactly<CorruptedPageException>().WithMessage("*overlap*");
    }
}
