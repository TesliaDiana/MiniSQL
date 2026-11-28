using System.Text;
using MiniSQL.Core.Common;

namespace MiniSQL.Tests.Properties;

/// <summary>
/// Генератори випадкових даних. Усе будується з детермінованого Random, тому будь-який збій
/// відтворюється за трійкою чисел (a, b, c), яку друкує FsCheck.
/// </summary>
internal static class RandomData
{
    private static readonly double[] SpecialDoubles =
    [
        0.0, -0.0, 1.0, -1.0, double.MaxValue, double.MinValue,
        double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity
    ];

    private static readonly int[] SpecialInts = [0, -1, 1, int.MinValue, int.MaxValue];

    public static Random CreateRng(int a, int b, int c) =>
        new(unchecked(a * 73856093 ^ b * 19349663 ^ c * 83492791));

    public static int RandomInt(Random rng) =>
        rng.Next(4) == 0 ? SpecialInts[rng.Next(SpecialInts.Length)] : rng.Next(int.MinValue, int.MaxValue);

    public static double RandomDouble(Random rng) =>
        rng.Next(4) == 0
            ? SpecialDoubles[rng.Next(SpecialDoubles.Length)]
            : (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-5, 15));

    /// <summary>
    /// Рядок із ASCII, кирилиці, CJK, емодзі (сурогатні пари в UTF-16) та керівних символів.
    /// Одиночних сурогатів немає: вони не є валідним UTF-8.
    /// </summary>
    public static string RandomString(Random rng, int maxChars)
    {
        int length = rng.Next(0, maxChars + 1);
        var sb = new StringBuilder(length);

        for (int i = 0; i < length; i++)
        {
            int codePoint = rng.Next(10) switch
            {
                < 5 => rng.Next(0x20, 0x7F),
                < 7 => rng.Next(0x0400, 0x0500),
                < 8 => rng.Next(0x4E00, 0x4F00),
                < 9 => rng.Next(0x1F300, 0x1F650),
                _ => rng.Next(0x00, 0x20)
            };

            sb.Append(char.ConvertFromUtf32(codePoint));
        }

        return sb.ToString();
    }

    public static byte[] RandomBytes(Random rng, int length)
    {
        byte[] bytes = new byte[length];
        rng.NextBytes(bytes);
        return bytes;
    }

    /// <summary>1..19 колонок: понад 8 колонок NullBitmap займає кілька байтів.</summary>
    public static Schema RandomSchema(Random rng)
    {
        int count = rng.Next(1, 20);
        var columns = new ColumnDef[count];

        for (int i = 0; i < count; i++)
        {
            var type = (DataType)rng.Next(1, 5); // Int32 = 1 ... Double = 4
            columns[i] = new ColumnDef($"c{i}", type, IsNullable: rng.Next(2) == 0);
        }

        return new Schema(columns);
    }

    public static Tuple RandomTuple(Schema schema, Random rng, int maxStringChars)
    {
        var values = new DataValue[schema.Count];

        for (int i = 0; i < values.Length; i++)
        {
            var column = schema[i];

            if (column.IsNullable && rng.Next(4) == 0)
            {
                values[i] = DataValue.Null;
                continue;
            }

            values[i] = column.Type switch
            {
                DataType.Int32 => DataValue.FromInt32(RandomInt(rng)),
                DataType.Double => DataValue.FromDouble(RandomDouble(rng)),
                DataType.Boolean => DataValue.FromBoolean(rng.Next(2) == 0),
                DataType.String => DataValue.FromString(RandomString(rng, maxStringChars)),
                _ => throw new InvalidOperationException($"Unexpected type {column.Type}.")
            };
        }

        return new Tuple(values);
    }
}
