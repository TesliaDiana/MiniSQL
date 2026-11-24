using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public class SlottedPageTests
{
    [Fact]
    public void InsertGetAndDelete_ShouldManageVariableLengthPayloads()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 7);

        page.PageId.Should().Be(7);
        page.NextPageId.Should().Be(EngineConstants.InvalidPageId);
        page.SlotCount.Should().Be(0);

        byte[] t0 = [1, 2, 3, 4];
        byte[] t1 = [10, 20, 30, 40, 50, 60];

        page.TryInsertTuple(t0, out ushort s0).Should().BeTrue();
        page.TryInsertTuple(t1, out ushort s1).Should().BeTrue();

        s0.Should().Be(0);
        s1.Should().Be(1);
        page.LiveTupleCount.Should().Be(2);

        page.GetTupleBytes(s0).ToArray().Should().Equal(t0);
        page.GetTupleBytes(s1).ToArray().Should().Equal(t1);

        page.DeleteTuple(s0).Should().BeTrue();
        page.DeleteTuple(s0).Should().BeFalse(); // Повторне видалення повертає false
        page.LiveTupleCount.Should().Be(1);
        page.TryGetTupleBytes(s0, out _).Should().BeFalse();

        // Живий слот 1 має залишитися недоторканим
        page.GetTupleBytes(s1).ToArray().Should().Equal(t1);
    }

    [Fact]
    public void InsertAfterDeletes_ShouldTriggerCompactionAndPreserveLiveSlotIds()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 0);

        // Заповнюємо сторінку 4 кортежами по 1000 байт (сумарно 4000 байт даних + 16 header + 16 slots = 4032 байт)
        byte[] chunkA = Enumerable.Repeat((byte)0xAA, 1000).ToArray();
        byte[] chunkB = Enumerable.Repeat((byte)0xBB, 1000).ToArray();
        byte[] chunkC = Enumerable.Repeat((byte)0xCC, 1000).ToArray();
        byte[] chunkD = Enumerable.Repeat((byte)0xDD, 1000).ToArray();

        page.TryInsertTuple(chunkA, out ushort sA).Should().BeTrue();
        page.TryInsertTuple(chunkB, out ushort sB).Should().BeTrue();
        page.TryInsertTuple(chunkC, out ushort sC).Should().BeTrue();
        page.TryInsertTuple(chunkD, out ushort sD).Should().BeTrue();

        // Видаляємо 0-й та 2-й кортежі -> утворюється фрагментація (2000 байт дірок, але ContiguousFreeSpace лише 64 байти)
        page.DeleteTuple(sA).Should().BeTrue();
        page.DeleteTuple(sC).Should().BeTrue();
        page.ContiguousFreeSpace.Should().BeLessThan(1500);

        // Вставка кортежу на 1800 байт повинна автоматично викликати Compact() і перевикористати видалений слот
        byte[] bigChunk = Enumerable.Repeat((byte)0xEE, 1800).ToArray();
        page.TryInsertTuple(bigChunk, out ushort sBig).Should().BeTrue();

        // Перевіряємо, що живі слоти зберегли свої SlotId і дані не пошкодились
        page.GetTupleBytes(sB).ToArray().Should().Equal(chunkB);
        page.GetTupleBytes(sD).ToArray().Should().Equal(chunkD);
        page.GetTupleBytes(sBig).ToArray().Should().Equal(bigChunk);
    }

    [Fact]
    public void TryUpdateTuple_ShouldHandleInPlaceAndRelocatingUpdates()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);

        page.TryInsertTuple([1, 2, 3, 4, 5], out ushort slot).Should().BeTrue();

        // Зменшення розміру -> in-place
        page.TryUpdateTuple(slot, [9, 8]).Should().BeTrue();
        page.GetTupleBytes(slot).ToArray().Should().Equal([9, 8]);

        // Збільшення розміру -> переміщення з ущільненням за потреби
        byte[] grown = Enumerable.Repeat((byte)0x55, 2000).ToArray();
        page.TryUpdateTuple(slot, grown).Should().BeTrue();
        page.GetTupleBytes(slot).ToArray().Should().Equal(grown);

        // Занадто великий кортеж -> false, старі дані не зіпсовані
        byte[] tooBig = new byte[SlottedPage.MaxTupleSize + 1];
        page.TryUpdateTuple(slot, tooBig).Should().BeFalse();
        page.GetTupleBytes(slot).ToArray().Should().Equal(grown);
    }

    [Fact]
    public void ReloadingFromRawBytes_ShouldPreserveAllPageState()
    {
        byte[] raw = new byte[EngineConstants.PageSize];
        {
            var page = SlottedPage.Initialize(raw, pageId: 3);
            page.NextPageId = 4;
            page.TryInsertTuple([0xDE, 0xAD, 0xBE, 0xEF], out _).Should().BeTrue();
        }

        var reloaded = SlottedPage.Load(raw);
        reloaded.PageId.Should().Be(3);
        reloaded.NextPageId.Should().Be(4);
        reloaded.SlotCount.Should().Be(1);
        reloaded.GetTupleBytes(0).ToArray().Should().Equal([0xDE, 0xAD, 0xBE, 0xEF]);
    }
}
