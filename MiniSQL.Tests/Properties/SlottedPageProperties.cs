using FluentAssertions;
using FsCheck.Xunit;
using MiniSQL.Core;
using MiniSQL.Core.Storage;

namespace MiniSQL.Tests.Properties;

public class SlottedPageProperties
{
    // Вільне місце на сторінці після ідеальної дефрагментації (без урахування нового слота)
    private static int FreeAfterCompaction(SlottedPage page, Dictionary<ushort, byte[]> model)
    {
        int live = 0;
        foreach (var tuple in model.Values)
        {
            live += tuple.Length;
        }

        return EngineConstants.PageSize - page.DirectoryEnd - live;
    }

    [Property(MaxTest = 200, QuietOnSuccess = true)]
    public void RandomOperations_AlwaysMatchDictionaryModel(int a, int b, int c)
    {
        var rng = RandomData.CreateRng(a, b, c);
        byte[] raw = new byte[EngineConstants.PageSize];
        var page = SlottedPage.Initialize(raw, pageId: 1);
        var model = new Dictionary<ushort, byte[]>();

        for (int step = 0; step < 300; step++)
        {
            string context = $"(a={a}, b={b}, c={c}) step {step}";

            switch (rng.Next(4))
            {
                case 0:
                case 1: // вставка (двічі частіше, щоб сторінка заповнювалась)
                    {
                        byte[] data = RandomData.RandomBytes(rng, rng.Next(1, 700));
                        bool hasDeletedSlot = page.SlotCount > model.Count;
                        int needed = data.Length + (hasDeletedSlot ? 0 : SlottedPage.SlotSize);
                        bool shouldFit = FreeAfterCompaction(page, model) >= needed;

                        bool inserted = page.TryInsertTuple(data, out ushort slot);

                        inserted.Should().Be(shouldFit, context);
                        if (inserted)
                        {
                            model.ContainsKey(slot).Should().BeFalse(context);
                            model[slot] = data;
                        }

                        break;
                    }

                case 2: // видалення
                    {
                        if (model.Count > 0 && rng.Next(4) != 0)
                        {
                            ushort victim = model.Keys.ElementAt(rng.Next(model.Count));
                            page.DeleteTuple(victim).Should().BeTrue(context);
                            model.Remove(victim);
                        }
                        else
                        {
                            // Видалення неіснуючого або вже видаленого слота має повертати false
                            ushort ghost = (ushort)rng.Next(0, page.SlotCount + 3);
                            if (!model.ContainsKey(ghost))
                            {
                                page.DeleteTuple(ghost).Should().BeFalse(context);
                            }
                        }

                        break;
                    }

                default: // оновлення
                    {
                        if (model.Count == 0)
                        {
                            break;
                        }

                        ushort target = model.Keys.ElementAt(rng.Next(model.Count));
                        byte[] data = RandomData.RandomBytes(rng, rng.Next(1, 1200));
                        int oldLength = model[target].Length;
                        int availableWithoutOld = FreeAfterCompaction(page, model) + oldLength;
                        bool shouldFit = data.Length <= oldLength || availableWithoutOld >= data.Length;

                        bool updated = page.TryUpdateTuple(target, data);

                        updated.Should().Be(shouldFit, context);
                        if (updated)
                        {
                            model[target] = data;
                        }

                        break;
                    }
            }

            // Після кожного кроку сторінка й модель мають збігатися, а структура сторінки залишатися валідною
            page.LiveTupleCount.Should().Be(model.Count, context);

            foreach (var (slotId, expected) in model)
            {
                page.TryGetTupleBytes(slotId, out var actual).Should().BeTrue($"{context}, slot {slotId}");
                actual.SequenceEqual(expected).Should().BeTrue($"{context}, slot {slotId} content");
            }

            _ = SlottedPage.Load(raw); // перевіряє ValidateIntegrity; кидає CorruptedPageException при порушенні
        }
    }
}
