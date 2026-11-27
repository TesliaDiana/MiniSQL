using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Common;

public static class NullBitmap
{
    public static int GetByteLength(int columnCount)
    {
        if (columnCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(columnCount), "Column count cannot be negative.");
        }

        return (columnCount + 7) / 8;
    }

    public static void SetNull(Span<byte> bitmap, int columnIndex, bool isNull)
    {
        if (columnIndex < 0 || (columnIndex / 8) >= bitmap.Length)
        {
            throw new CorruptedPageException($"Column index {columnIndex} is out of range for NullBitmap of length {bitmap.Length}.");
        }

        int byteIndex = columnIndex / 8;
        int bitMask = 1 << (columnIndex % 8);

        if (isNull)
        {
            bitmap[byteIndex] |= (byte)bitMask;
        }
        else
        {
            bitmap[byteIndex] &= (byte)~bitMask;
        }
    }

    public static bool IsNull(ReadOnlySpan<byte> bitmap, int columnIndex)
    {
        if (columnIndex < 0 || (columnIndex / 8) >= bitmap.Length)
        {
            throw new CorruptedPageException(
                $"Column index {columnIndex} is out of range for NullBitmap of length {bitmap.Length}.");
        }

        int byteIndex = columnIndex / 8;
        int bitMask = 1 << (columnIndex % 8);

        return (bitmap[byteIndex] & bitMask) != 0;
    }

    public static byte[] FromValues(ReadOnlySpan<DataValue> values)
    {
        byte[] bitmap = new byte[GetByteLength(values.Length)];

        for (int i = 0; i < values.Length; i++)
        {
            if (values[i].IsNull)
            {
                SetNull(bitmap, i, true);
            }
        }

        return bitmap;
    }
}
