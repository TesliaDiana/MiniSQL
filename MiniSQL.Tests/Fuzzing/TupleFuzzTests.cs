using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Properties;
using Xunit;

namespace MiniSQL.Tests.Fuzzing;

public class TupleFuzzTests
{
    private static byte[] Encode(Tuple tuple, Schema schema)
    {
        byte[] buffer = new byte[TupleSerializer.CalculateSerializedSize(tuple, schema)];
        TupleSerializer.Serialize(tuple, schema, buffer);
        return buffer;
    }

    private static byte[] Mutate(byte[] valid, Random rng)
    {
        var bytes = new List<byte>(valid);

        switch (rng.Next(6))
        {
            case 0: // перевертаємо 1-3 біти
                for (int i = rng.Next(1, 4); i > 0; i--)
                {
                    bytes[rng.Next(bytes.Count)] ^= (byte)(1 << rng.Next(8));
                }

                break;

            case 1: // перезаписуємо 1-4 байти
                for (int i = rng.Next(1, 5); i > 0; i--)
                {
                    bytes[rng.Next(bytes.Count)] = (byte)rng.Next(256);
                }

                break;

            case 2: // обрізаємо кінець (можливо, повністю)
            {
                int cut = rng.Next(1, bytes.Count + 1);
                bytes.RemoveRange(bytes.Count - cut, cut);
                break;
            }

            case 3: // додаємо зайві байти
                for (int i = rng.Next(1, 9); i > 0; i--)
                {
                    bytes.Add((byte)rng.Next(256));
                }

                break;

            case 4:
                bytes.Insert(rng.Next(bytes.Count + 1), (byte)rng.Next(256));
                break;

            default:
                bytes.RemoveAt(rng.Next(bytes.Count));
                break;
        }

        return bytes.ToArray();
    }

    [Fact]
    public void Fuzzing_MutatedValidTuples_ShouldOnlyThrowCorruptedPage_AndReEncodeIdentically()
    {
        var rng = new Random(777);
        int accepted = 0;
        int rejected = 0;

        for (int i = 0; i < 20000; i++)
        {
            var schema = RandomData.RandomSchema(rng);
            var tuple = RandomData.RandomTuple(schema, rng, maxStringChars: 40);
            byte[] mutated = Mutate(Encode(tuple, schema), rng);

            Tuple decoded;
            try
            {
                decoded = TupleSerializer.Deserialize(mutated, schema);
            }
            catch (CorruptedPageException)
            {
                rejected++;
                continue;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Iteration {i}: unexpected {ex.GetType().Name}: {ex.Message}");
                return;
            }

            accepted++;
            TupleSerializer.Deserialize(Encode(decoded, schema), schema).Should().Be(decoded);
        }

        accepted.Should().BeGreaterThan(500);
        rejected.Should().BeGreaterThan(500);
    }

    [Fact]
    public void Fuzzing_PureRandomBytesAgainstRandomSchemas_ShouldOnlyThrowCorruptedPage()
    {
        var rng = new Random(4711);

        for (int i = 0; i < 10000; i++)
        {
            var schema = RandomData.RandomSchema(rng);
            byte[] bytes = RandomData.RandomBytes(rng, rng.Next(0, 65));

            try
            {
                _ = TupleSerializer.Deserialize(bytes, schema);
            }
            catch (CorruptedPageException)
            {
                // Очікувана реакція на сміття
            }
            catch (Exception ex)
            {
                Assert.Fail($"Iteration {i}: unexpected {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
