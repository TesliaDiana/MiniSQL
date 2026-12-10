using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using Xunit;
using System.Buffers.Binary;

namespace MiniSQL.Tests.Storage;

public class PageAndHeapEdgeTests
{
    private static Tuple T(params DataValue[] values) => new(values);

    private static readonly Schema OneStringSchema = new([new ColumnDef("s", DataType.String, IsNullable: false)]);

    // ---------- SlottedPage ----------

    [Fact]
    public void SlottedPage_WrongBufferSize_ShouldBeRejected()
    {
        Action init = () => SlottedPage.Initialize(new byte[100], 1);
        Action load = () => SlottedPage.Load(new byte[100]);

        init.Should().Throw<ArgumentException>().WithMessage("*exactly 4096 bytes*");
        load.Should().Throw<CorruptedPageException>().WithMessage("*Invalid page buffer size*");
    }

    [Fact]
    public void SlottedPage_FreshPage_ShouldExposeInitialLayout()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 9);

        page.PageId.Should().Be(9);
        page.PageType.Should().Be(SlottedPage.DataPageType);
        page.SlotCount.Should().Be(0);
        page.FreeSpacePointer.Should().Be(EngineConstants.PageSize);
        page.DirectoryEnd.Should().Be(SlottedPage.DataPageHeaderSize);
        page.ContiguousFreeSpace.Should().Be(EngineConstants.PageSize - SlottedPage.DataPageHeaderSize);
        page.IsSlotOccupied(0).Should().BeFalse();
    }

    [Fact]
    public void SlottedPage_Insert_ShouldMoveFreeSpacePointerAndDirectory()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple(new byte[10], out ushort slot).Should().BeTrue();

        slot.Should().Be(0);
        page.FreeSpacePointer.Should().Be(EngineConstants.PageSize - 10);
        page.DirectoryEnd.Should().Be(SlottedPage.DataPageHeaderSize + SlottedPage.SlotSize);
        page.ContiguousFreeSpace.Should().Be(EngineConstants.PageSize - 10 - SlottedPage.DataPageHeaderSize - SlottedPage.SlotSize);
        page.IsSlotOccupied(0).Should().BeTrue();
        page.IsSlotOccupied(1).Should().BeFalse();
    }

    [Fact]
    public void SlottedPage_Insert_ExactlyMaxTupleSize_ShouldFillPageCompletely()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple(new byte[SlottedPage.MaxTupleSize], out _).Should().BeTrue();
        page.ContiguousFreeSpace.Should().Be(0);
        page.TryInsertTuple(new byte[1], out _).Should().BeFalse();

        byte[] other = new byte[EngineConstants.PageSize];
        var fresh = SlottedPage.Initialize(other, pageId: 2);
        fresh.TryInsertTuple(new byte[SlottedPage.MaxTupleSize + 1], out _).Should().BeFalse();
    }

    [Fact]
    public void SlottedPage_DeletedSlot_ShouldBeReusedByNextInsert()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple(new byte[] { 1 }, out _).Should().BeTrue();
        page.TryInsertTuple(new byte[] { 2 }, out ushort middle).Should().BeTrue();
        page.TryInsertTuple(new byte[] { 3 }, out _).Should().BeTrue();

        page.DeleteTuple(middle).Should().BeTrue();
        page.TryInsertTuple(new byte[] { 9, 9 }, out ushort reused).Should().BeTrue();

        reused.Should().Be(middle);
        page.SlotCount.Should().Be(3);
        page.GetTupleBytes(reused).ToArray().Should().Equal(new byte[] { 9, 9 });
    }

    [Fact]
    public void SlottedPage_DeletedOrMissingSlots_ShouldBehaveConsistently()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        {
            var setup = SlottedPage.Initialize(raw, pageId: 1);
            setup.TryInsertTuple(new byte[] { 1, 2, 3 }, out _).Should().BeTrue();
            setup.DeleteTuple(0).Should().BeTrue();
        }

        var page = SlottedPage.Load(raw);
        page.IsSlotOccupied(0).Should().BeFalse();
        page.TryGetTupleBytes(0, out _).Should().BeFalse();
        page.TryGetTupleBytes(5, out _).Should().BeFalse();
        page.DeleteTuple(5).Should().BeFalse();

        Action getDeleted = () => { _ = SlottedPage.Load(raw).GetTupleBytes(0); };
        Action updateDeleted = () => SlottedPage.Load(raw).TryUpdateTuple(0, new byte[] { 1 });
        Action updateMissing = () => SlottedPage.Load(raw).TryUpdateTuple(5, new byte[] { 1 });
        Action updateEmpty = () => SlottedPage.Load(raw).TryUpdateTuple(0, Array.Empty<byte>());
        Action insertEmpty = () => SlottedPage.Load(raw).TryInsertTuple(Array.Empty<byte>(), out _);

        getDeleted.Should().Throw<StorageException>().WithMessage("*empty or out of range*");
        updateDeleted.Should().Throw<StorageException>().WithMessage("*deleted slot*");
        updateMissing.Should().Throw<StorageException>().WithMessage("*out of range*");
        updateEmpty.Should().Throw<ArgumentException>().WithMessage("*cannot be empty*");
        insertEmpty.Should().Throw<ArgumentException>().WithMessage("*cannot be empty*");
    }

    // ---------- TupleSerializer ----------

    [Fact]
    public void Serializer_ToTooSmallBuffer_ShouldThrowStorageException()
    {
        var schema = new Schema([new ColumnDef("id", DataType.Int32, IsNullable: false)]);

        Action act = () => TupleSerializer.Serialize(T(1), schema, new byte[2]);

        act.Should().Throw<StorageException>().WithMessage("*too small*");
    }

    [Fact]
    public void Serializer_StringAtAndBeyondTwoByteLengthLimit_ShouldBehaveCorrectly()
    {
        var atLimit = T(new string('x', ushort.MaxValue));
        var beyondLimit = T(new string('x', ushort.MaxValue + 1));

        int size = TupleSerializer.CalculateSerializedSize(atLimit, OneStringSchema);
        size.Should().Be(1 + 2 + ushort.MaxValue);

        byte[] buffer = new byte[size];
        TupleSerializer.Serialize(atLimit, OneStringSchema, buffer);
        TupleSerializer.Deserialize(buffer, OneStringSchema).Should().Be(atLimit);

        Action tooLong = () => TupleSerializer.CalculateSerializedSize(beyondLimit, OneStringSchema);
        tooLong.Should().Throw<StorageException>().WithMessage("*exceeds maximum*");
    }

    [Fact]
    public void Serializer_ShouldRejectMismatchedColumnCountNullBitForNotNullColumnAndNullArguments()
    {
        var twoColumns = new Schema([
            new ColumnDef("a", DataType.Int32, IsNullable: false),
            new ColumnDef("b", DataType.Int32, IsNullable: false)
        ]);
        var oneColumn = new Schema([new ColumnDef("id", DataType.Int32, IsNullable: false)]);

        Action mismatch = () => TupleSerializer.CalculateSerializedSize(T(1), twoColumns);
        Action nullBit = () => TupleSerializer.Deserialize(new byte[] { 0x01 }, oneColumn);
        Action nullTuple = () => TupleSerializer.CalculateSerializedSize(null!, oneColumn);
        Action nullSchema = () => TupleSerializer.Deserialize(new byte[] { 0x00 }, null!);

        mismatch.Should().Throw<ExecutionException>().WithMessage("*does not match*");
        nullBit.Should().Throw<CorruptedPageException>().WithMessage("*NOT NULL*");
        nullTuple.Should().Throw<ArgumentNullException>();
        nullSchema.Should().Throw<ArgumentNullException>();
    }

    // ---------- TableHeap ----------

    [Fact]
    public void Heap_UpdateWithNullTuple_ShouldRejectItWithItsOwnParameterName()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 2);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), OneStringSchema);

        Action act = () => heap.UpdateTuple(new RecordId(1, 0), null!);

        act.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "newTuple");
    }

    [Fact]
    public void Heap_Constructor_ShouldRejectInvalidArguments()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 2);

        Action nullPool = () => new TableHeap(null!, 1, OneStringSchema);
        Action nullSchema = () => new TableHeap(pool, 1, null!);
        Action invalidPage = () => new TableHeap(pool, EngineConstants.InvalidPageId, OneStringSchema);

        nullPool.Should().Throw<ArgumentNullException>();
        nullSchema.Should().Throw<ArgumentNullException>();
        invalidPage.Should().Throw<ArgumentException>().WithMessage("*InvalidPageId*");
    }

    [Fact]
    public void Heap_TupleSizeLimit_ShouldAcceptMaximumAndRejectOneByteMore()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 3);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), OneStringSchema);

        // Розмір запису: 1 байт bitmap + 2 байти довжини + текст
        var maximum = T(new string('x', SlottedPage.MaxTupleSize - 3));
        var tooLarge = T(new string('x', SlottedPage.MaxTupleSize - 2));

        var rid = heap.InsertTuple(maximum);
        heap.GetTuple(rid).Should().Be(maximum);

        Action insert = () => heap.InsertTuple(tooLarge);
        Action update = () => heap.UpdateTuple(rid, tooLarge);

        insert.Should().Throw<StorageException>().WithMessage("*exceeds maximum slotted page capacity*");
        update.Should().Throw<StorageException>().WithMessage("*exceeds maximum slotted page capacity*");
        heap.GetTuple(rid).Should().Be(maximum);
    }

    [Fact]
    public void Heap_DeletedTuple_ShouldBeInvisibleToPointLookups()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 3);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), OneStringSchema);

        var rid = heap.InsertTuple(T("x"));
        heap.DeleteTuple(rid).Should().BeTrue();

        heap.TryGetTuple(rid, out var tuple).Should().BeFalse();
        tuple.Should().BeNull();

        Action get = () => heap.GetTuple(rid);
        get.Should().Throw<StorageException>().WithMessage("*does not exist*");
    }

    [Fact]
    public void Heap_PageWithForeignHeader_ShouldThrowCorruptedPage()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), OneStringSchema);
        var rid = heap.InsertTuple(T("x"));

        var frame = pool.FetchPage(rid.PageId);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Data.AsSpan(0), rid.PageId + 5);
        pool.UnpinPage(rid.PageId, isDirty: true);

        Action act = () => heap.GetTuple(rid);

        act.Should().Throw<CorruptedPageException>().WithMessage("*header of page*");
    }

    [Fact]
    public void Heap_Scan_OnCircularPageChain_ShouldThrowCorruptedPageException()
    {
        using var pool = new BufferPoolManager(new InMemoryDiskManager(), poolSize: 4);
        var heap = new TableHeap(pool, TableHeap.CreateFirstPage(pool), OneStringSchema);

        // ~1500 байт на запис: два на сторінку, тож третій потрапляє на другу сторінку
        string big = new('x', 1500);
        RecordId last = default;
        for (int i = 0; i < 3; i++)
        {
            last = heap.InsertTuple(T(big));
        }

        last.PageId.Should().NotBe(heap.FirstPageId);

        // Замикаємо ланцюжок: друга сторінка вказує назад на першу
        var frame = pool.FetchPage(last.PageId);
        var page = SlottedPage.Load(frame.Data);
        page.NextPageId = heap.FirstPageId;
        pool.UnpinPage(last.PageId, isDirty: true);

        Action scan = () => heap.Scan().ToList();

        scan.Should().Throw<CorruptedPageException>().WithMessage("*Circular*");
    }
}
