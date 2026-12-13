using System.Buffers.Binary;
using System.Text;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

public static class TupleSerializer
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int CalculateSerializedSize(Tuple tuple, Schema schema)
    {
        ArgumentNullException.ThrowIfNull(tuple);
        ArgumentNullException.ThrowIfNull(schema);

        ValidateTupleAgainstSchema(tuple, schema);

        int size = NullBitmap.GetByteLength(schema.Count);

        for (int i = 0; i < schema.Count; i++)
        {
            var value = tuple[i];
            if (value.IsNull)
            {
                continue;
            }

            size += schema[i].Type switch
            {
                DataType.Int32 => sizeof(int),
                DataType.Double => sizeof(double),
                DataType.Boolean => sizeof(byte),
                DataType.String => sizeof(ushort) + GetValidatedUtf8ByteCount(value.AsString)
            };
        }

        return size;
    }

    public static int Serialize(Tuple tuple, Schema schema, Span<byte> destination)
    {
        int requiredSize = CalculateSerializedSize(tuple, schema);
        if (destination.Length < requiredSize)
        {
            throw new StorageException(
                $"Destination buffer too small for tuple serialization: required {requiredSize} bytes, got {destination.Length}.");
        }

        int bitmapLength = NullBitmap.GetByteLength(schema.Count);
        Span<byte> bitmapSpan = destination[..bitmapLength];
        bitmapSpan.Clear();

        int offset = bitmapLength;

        for (int i = 0; i < schema.Count; i++)
        {
            var value = tuple[i];
            if (value.IsNull)
            {
                NullBitmap.SetNull(bitmapSpan, i, true);
                continue;
            }

            switch (schema[i].Type)
            {
                case DataType.Int32:
                    BinaryPrimitives.WriteInt32LittleEndian(destination[offset..], value.AsInt32);
                    offset += sizeof(int);
                    break;

                case DataType.Double:
                    BinaryPrimitives.WriteDoubleLittleEndian(destination[offset..], value.AsDouble);
                    offset += sizeof(double);
                    break;

                case DataType.Boolean:
                    destination[offset++] = value.AsBoolean ? (byte)1 : (byte)0;
                    break;

                case DataType.String:
                    string text = value.AsString;
                    int byteCount = GetValidatedUtf8ByteCount(text);
                    BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)byteCount);
                    offset += sizeof(ushort);

                    int written = StrictUtf8.GetBytes(text.AsSpan(), destination.Slice(offset, byteCount));
                    offset += written;
                    break;

                default:
                    throw new ExecutionException($"Unsupported column type: {schema[i].Type}.");
            }
        }

        return offset;
    }

    public static Tuple Deserialize(ReadOnlySpan<byte> source, Schema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        int bitmapLength = NullBitmap.GetByteLength(schema.Count);
        if (source.Length < bitmapLength)
        {
            throw new CorruptedPageException(
                $"Serialized tuple is truncated: expected at least {bitmapLength} bytes for NullBitmap, got {source.Length}.");
        }

        ReadOnlySpan<byte> bitmapSpan = source[..bitmapLength];

        // Біти після останньої колонки завжди нульові (так пише Serialize): ненульові означають пошкодження
        int usedBitsInLastByte = schema.Count % 8;
        if (usedBitsInLastByte != 0 && (bitmapSpan[bitmapLength - 1] >> usedBitsInLastByte) != 0)
        {
            throw new CorruptedPageException(
                $"Corrupted tuple: NullBitmap has bits set beyond the last column ({schema.Count} columns).");
        }

        var values = new DataValue[schema.Count];
        int offset = bitmapLength;

        for (int i = 0; i < schema.Count; i++)
        {
            if (NullBitmap.IsNull(bitmapSpan, i))
            {
                if (!schema[i].IsNullable)
                {
                    throw new CorruptedPageException(
                        $"Corrupted tuple: NULL bit is set for NOT NULL column '{schema[i].Name}'.");
                }

                values[i] = DataValue.Null;
                continue;
            }

            switch (schema[i].Type)
            {
                case DataType.Int32:
                    if (offset + sizeof(int) > source.Length)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: unexpected end of data while reading Int32 column '{schema[i].Name}'.");
                    }

                    int intVal = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(offset, sizeof(int)));
                    offset += sizeof(int);
                    values[i] = DataValue.FromInt32(intVal);
                    break;

                case DataType.Double:
                    if (offset + sizeof(double) > source.Length)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: unexpected end of data while reading Double column '{schema[i].Name}'.");
                    }

                    double doubleVal = BinaryPrimitives.ReadDoubleLittleEndian(source.Slice(offset, sizeof(double)));
                    offset += sizeof(double);
                    values[i] = DataValue.FromDouble(doubleVal);
                    break;

                case DataType.Boolean:
                    if (offset + sizeof(byte) > source.Length)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: unexpected end of data while reading Boolean column '{schema[i].Name}'.");
                    }

                    byte boolByte = source[offset++];
                    if (boolByte > 1)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: invalid Boolean byte (0x{boolByte:X2}) in column '{schema[i].Name}'.");
                    }

                    values[i] = DataValue.FromBoolean(boolByte == 1);
                    break;

                case DataType.String:
                    if (offset + sizeof(ushort) > source.Length)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: unexpected end of data while reading String length for column '{schema[i].Name}'.");
                    }

                    ushort strByteLength = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(offset, sizeof(ushort)));
                    offset += sizeof(ushort);

                    if (offset + strByteLength > source.Length)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: String length ({strByteLength} bytes) exceeds remaining tuple payload ({source.Length - offset} bytes).");
                    }

                    try
                    {
                        string strVal = StrictUtf8.GetString(source.Slice(offset, strByteLength));
                        offset += strByteLength;
                        values[i] = DataValue.FromString(strVal);
                    }
                    catch (DecoderFallbackException ex)
                    {
                        throw new CorruptedPageException(
                            $"Corrupted tuple: invalid UTF-8 byte sequence in column '{schema[i].Name}'.", ex);
                    }

                    break;

                default:
                    throw new CorruptedPageException($"Unsupported column type {schema[i].Type} in schema.");
            }
        }

        if (offset != source.Length)
        {
            throw new CorruptedPageException(
                $"Corrupted tuple: payload contains {source.Length - offset} unexpected trailing bytes.");
        }

        return new Tuple(values);
    }

    private static void ValidateTupleAgainstSchema(Tuple tuple, Schema schema)
    {
        if (tuple.Length != schema.Count)
        {
            throw new ExecutionException(
                $"Tuple column count ({tuple.Length}) does not match schema column count ({schema.Count}).");
        }

        for (int i = 0; i < schema.Count; i++)
        {
            var value = tuple[i];
            var col = schema[i];

            if (value.IsNull)
            {
                if (!col.IsNullable)
                {
                    throw new ExecutionException($"Column '{col.Name}' cannot be NULL.");
                }
            }
            else if (value.Type != col.Type)
            {
                throw new ExecutionException(
                    $"Type mismatch for column '{col.Name}': expected {col.Type}, got {value.Type}.");
            }
        }
    }

    private static int GetValidatedUtf8ByteCount(string text)
    {
        int byteCount = CountUtf8Bytes(text);
        if (byteCount > ushort.MaxValue)
        {
            throw new StorageException($"String length ({byteCount} bytes) exceeds maximum allowed length ({ushort.MaxValue} bytes).");
        }

        return byteCount;
    }

    private static int CountUtf8Bytes(string text)
    {
        try
        {
            return StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException)
        {
            throw new ExecutionException("String contains an unpaired surrogate and cannot be stored as UTF-8.");
        }
    }
}
