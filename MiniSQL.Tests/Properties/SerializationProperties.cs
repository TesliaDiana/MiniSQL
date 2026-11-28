using System.Numerics;
using FluentAssertions;
using FsCheck.Xunit;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Tests.Properties;

public class SerializationProperties
{
    private static byte[] Serialize(Tuple tuple, Schema schema)
    {
        byte[] buffer = new byte[TupleSerializer.CalculateSerializedSize(tuple, schema)];
        TupleSerializer.Serialize(tuple, schema, buffer).Should().Be(buffer.Length);
        return buffer;
    }

    /// <summary>Інваріант з дизайн-документа: Decode(Encode(t)) == t.</summary>
    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void TupleSerializer_RoundTrip_ReturnsExactCopy(int a, int b, int c)
    {
        var rng = RandomData.CreateRng(a, b, c);
        var schema = RandomData.RandomSchema(rng);
        var tuple = RandomData.RandomTuple(schema, rng, maxStringChars: 1500);

        byte[] bytes = Serialize(tuple, schema);

        TupleSerializer.Deserialize(bytes, schema).Should().Be(tuple);
    }

    /// <summary>
    /// Будь-яке обрізання або доповнення валідного запису має давати CorruptedPageException:
    /// префікс однозначно визначає ті самі довжини полів, тому він ніколи не збігається з повним розміром.
    /// </summary>
    [Property(MaxTest = 200, QuietOnSuccess = true)]
    public void TupleSerializer_TruncatedOrExtendedPayload_AlwaysThrowsCorruptedPage(int a, int b, int c)
    {
        var rng = RandomData.CreateRng(a, b, c);
        var schema = RandomData.RandomSchema(rng);
        var tuple = RandomData.RandomTuple(schema, rng, maxStringChars: 100);
        byte[] valid = Serialize(tuple, schema);

        int cut = rng.Next(1, Math.Min(valid.Length, 8) + 1);
        byte[] truncated = valid[..^cut];
        byte[] extended = [.. valid, (byte)rng.Next(256)];

        Action truncatedAct = () => TupleSerializer.Deserialize(truncated, schema);
        Action extendedAct = () => TupleSerializer.Deserialize(extended, schema);

        truncatedAct.Should().Throw<CorruptedPageException>();
        extendedAct.Should().Throw<CorruptedPageException>();
    }

    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void NullBitmap_SetAndRead_RoundTripsEveryBitAndLeavesPaddingZero(bool[] flags)
    {
        byte[] bitmap = new byte[NullBitmap.GetByteLength(flags.Length)];

        for (int i = 0; i < flags.Length; i++)
        {
            NullBitmap.SetNull(bitmap, i, flags[i]);
        }

        for (int i = 0; i < flags.Length; i++)
        {
            NullBitmap.IsNull(bitmap, i).Should().Be(flags[i], $"column {i}");
        }

        // Біти після останньої колонки лишаються нульовими: кількість одиниць дорівнює кількості NULL
        int setBits = bitmap.Sum(x => BitOperations.PopCount((uint)x));
        setBits.Should().Be(flags.Count(f => f));
    }
}
