using System.Buffers.Binary;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

/// <summary>
/// Обгортка над 4096-байтним буфером сторінки формату Slotted Page без алокацій у Heap.
/// Структура:
/// [ Header: 16 байт ] [ Slot Directory -> ... вільний простір ... <- Tuple Payloads ]
/// </summary>
public readonly ref struct SlottedPage
{
    public const int HeaderSize = 16;
    public const int SlotSize = 4; // ushort Offset (2) + ushort Length (2)
    public const ushort DataPageType = 1;
    public const int MaxTupleSize = EngineConstants.PageSize - HeaderSize - SlotSize; // 4076 байт

    private const int PageIdOffset = 0;
    private const int NextPageIdOffset = 4;
    private const int SlotCountOffset = 8;
    private const int FreeSpacePointerOffset = 10;
    private const int PageTypeOffset = 12;
    private const int ReservedOffset = 14;

    private readonly Span<byte> _data;

    private SlottedPage(Span<byte> data)
    {
        _data = data;
    }

    public static SlottedPage Initialize(Span<byte> buffer, uint pageId)
    {
        if (buffer.Length != EngineConstants.PageSize)
        {
            throw new ArgumentException($"Page buffer must be exactly {EngineConstants.PageSize} bytes.", nameof(buffer));
        }

        buffer.Clear();
        var page = new SlottedPage(buffer);
        page.PageId = pageId;
        page.NextPageId = EngineConstants.InvalidPageId;
        page.SlotCount = 0;
        page.FreeSpacePointer = EngineConstants.PageSize;
        page.PageType = DataPageType;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[ReservedOffset..], 0);
        return page;
    }

    public static SlottedPage Load(Span<byte> buffer)
    {
        if (buffer.Length != EngineConstants.PageSize)
        {
            throw new CorruptedPageException(
                $"Invalid page buffer size: expected {EngineConstants.PageSize}, got {buffer.Length}.");
        }

        var page = new SlottedPage(buffer);
        page.ValidateIntegrity();
        return page;
    }

    public uint PageId
    {
        get => BinaryPrimitives.ReadUInt32LittleEndian(_data[PageIdOffset..]);
        private set => BinaryPrimitives.WriteUInt32LittleEndian(_data[PageIdOffset..], value);
    }

    public uint NextPageId
    {
        get => BinaryPrimitives.ReadUInt32LittleEndian(_data[NextPageIdOffset..]);
        set => BinaryPrimitives.WriteUInt32LittleEndian(_data[NextPageIdOffset..], value);
    }

    public ushort SlotCount
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_data[SlotCountOffset..]);
        private set => BinaryPrimitives.WriteUInt16LittleEndian(_data[SlotCountOffset..], value);
    }

    public ushort FreeSpacePointer
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_data[FreeSpacePointerOffset..]);
        private set => BinaryPrimitives.WriteUInt16LittleEndian(_data[FreeSpacePointerOffset..], value);
    }

    public ushort PageType
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(_data[PageTypeOffset..]);
        private set => BinaryPrimitives.WriteUInt16LittleEndian(_data[PageTypeOffset..], value);
    }

    public int DirectoryEnd => HeaderSize + SlotCount * SlotSize;
    public int ContiguousFreeSpace => FreeSpacePointer - DirectoryEnd;

    internal int LiveTupleCount
    {
        get
        {
            int live = 0;
            ushort count = SlotCount;
            for (ushort i = 0; i < count; i++)
            {
                if (IsSlotOccupied(i))
                {
                    live++;
                }
            }
            return live;
        }
    }

    public bool IsSlotOccupied(ushort slotId)
    {
        if (slotId >= SlotCount)
        {
            return false;
        }

        ReadSlot(slotId, out ushort offset, out ushort length);
        return offset != 0 && length != 0;
    }

    public bool TryInsertTuple(ReadOnlySpan<byte> tupleBytes, out ushort slotId)
    {
        if (tupleBytes.IsEmpty)
        {
            throw new ArgumentException("Tuple payload cannot be empty.", nameof(tupleBytes));
        }

        if (tupleBytes.Length > MaxTupleSize)
        {
            slotId = 0;
            return false;
        }

        int reusableSlot = FindDeletedSlot();
        int directoryBytesNeeded = reusableSlot == -1 ? SlotSize : 0;
        int requiredContiguous = tupleBytes.Length + directoryBytesNeeded;

        if (ContiguousFreeSpace < requiredContiguous)
        {
            int totalFreeAfterCompact = EngineConstants.PageSize - DirectoryEnd - CalculateLiveDataBytes();
            if (totalFreeAfterCompact < requiredContiguous)
            {
                slotId = 0;
                return false;
            }

            Compact();
        }

        ushort newOffset = (ushort)(FreeSpacePointer - tupleBytes.Length);
        tupleBytes.CopyTo(_data.Slice(newOffset, tupleBytes.Length));
        FreeSpacePointer = newOffset;

        if (reusableSlot != -1)
        {
            slotId = (ushort)reusableSlot;
        }
        else
        {
            slotId = SlotCount;
            SlotCount = (ushort)(slotId + 1);
        }

        WriteSlot(slotId, newOffset, (ushort)tupleBytes.Length);
        return true;
    }

    public bool TryGetTupleBytes(ushort slotId, out ReadOnlySpan<byte> tupleBytes)
    {
        if (slotId >= SlotCount)
        {
            tupleBytes = default;
            return false;
        }

        ReadSlot(slotId, out ushort offset, out ushort length);
        if (offset == 0 && length == 0)
        {
            tupleBytes = default;
            return false;
        }

        if (offset < FreeSpacePointer || offset + length > EngineConstants.PageSize)
        {
            throw new CorruptedPageException(
                $"Slot {slotId} points outside valid data region (Offset={offset}, Length={length}, FreeSpacePointer={FreeSpacePointer}).");
        }

        tupleBytes = _data.Slice(offset, length);
        return true;
    }

    internal ReadOnlySpan<byte> GetTupleBytes(ushort slotId)
    {
        if (!TryGetTupleBytes(slotId, out var bytes))
        {
            throw new StorageException($"Slot {slotId} on page {PageId} is empty or out of range.");
        }

        return bytes;
    }

    public bool DeleteTuple(ushort slotId)
    {
        if (slotId >= SlotCount)
        {
            return false;
        }

        ReadSlot(slotId, out ushort offset, out ushort length);
        if (offset == 0 && length == 0)
        {
            return false;
        }

        // Позначаємо слот як tombstone (Offset = 0, Length = 0), не ламаючи SlotId інших рядків
        WriteSlot(slotId, 0, 0);
        return true;
    }

    public bool TryUpdateTuple(ushort slotId, ReadOnlySpan<byte> newTupleBytes)
    {
        if (newTupleBytes.IsEmpty)
        {
            throw new ArgumentException("Tuple payload cannot be empty.", nameof(newTupleBytes));
        }

        if (slotId >= SlotCount)
        {
            throw new StorageException($"Slot {slotId} is out of range on page {PageId}.");
        }

        ReadSlot(slotId, out ushort oldOffset, out ushort oldLength);
        if (oldOffset == 0 && oldLength == 0)
        {
            throw new StorageException($"Cannot update deleted slot {slotId} on page {PageId}.");
        }

        // Швидкий шлях: новий кортеж менший або рівний старому -> оновлюємо на місці (in-place)
        if (newTupleBytes.Length <= oldLength)
        {
            newTupleBytes.CopyTo(_data.Slice(oldOffset, newTupleBytes.Length));
            WriteSlot(slotId, oldOffset, (ushort)newTupleBytes.Length);
            return true;
        }

        // Перевіряємо, чи вистачить сумарного місця на сторінці без старого кортежу
        int otherLiveBytes = CalculateLiveDataBytes() - oldLength;
        int availableAfterCompact = EngineConstants.PageSize - DirectoryEnd - otherLiveBytes;
        if (availableAfterCompact < newTupleBytes.Length)
        {
            return false;
        }

        if (ContiguousFreeSpace < newTupleBytes.Length)
        {
            // Прибираємо стару версію перед компакцією, щоб звільнити її місце
            WriteSlot(slotId, 0, 0);
            Compact();
        }

        ushort newOffset = (ushort)(FreeSpacePointer - newTupleBytes.Length);
        newTupleBytes.CopyTo(_data.Slice(newOffset, newTupleBytes.Length));
        FreeSpacePointer = newOffset;
        WriteSlot(slotId, newOffset, (ushort)newTupleBytes.Length);
        return true;
    }

    public void Compact()
    {
        int dirEnd = DirectoryEnd;

        // Спершу перевіряємо місце, нічого не змінюючи: збій не має лишати сторінку напівущільненою
        if (EngineConstants.PageSize - CalculateLiveDataBytes() < dirEnd)
        {
            throw new CorruptedPageException(
                $"Page {PageId} compaction overflow: live slots overlap and exceed available space.");
        }

        Span<byte> tempBuffer = stackalloc byte[EngineConstants.PageSize];
        int writeCursor = EngineConstants.PageSize;
        ushort count = SlotCount;

        for (ushort i = 0; i < count; i++)
        {
            ReadSlot(i, out ushort offset, out ushort length);
            if (offset == 0 && length == 0)
            {
                continue;
            }

            writeCursor -= length;
            _data.Slice(offset, length).CopyTo(tempBuffer.Slice(writeCursor, length));
            WriteSlot(i, (ushort)writeCursor, length);
        }

        // Зануляємо вільний простір між каталогом слотів та новими даними і копіюємо ущільнений блок
        _data.Slice(dirEnd, writeCursor - dirEnd).Clear();
        tempBuffer[writeCursor..].CopyTo(_data[writeCursor..]);
        FreeSpacePointer = (ushort)writeCursor;
    }

    private void ValidateIntegrity()
    {
        if (PageType != DataPageType)
        {
            throw new CorruptedPageException(
                $"Invalid page type: expected {DataPageType}, got {PageType}.");
        }

        ushort freePtr = FreeSpacePointer;
        if (freePtr < HeaderSize || freePtr > EngineConstants.PageSize)
        {
            throw new CorruptedPageException(
                $"Corrupted FreeSpacePointer ({freePtr}): must be between {HeaderSize} and {EngineConstants.PageSize}.");
        }

        int dirEnd = DirectoryEnd;
        if (dirEnd > freePtr)
        {
            throw new CorruptedPageException(
                $"Corrupted page layout: slot directory end ({dirEnd}) overlaps FreeSpacePointer ({freePtr}).");
        }

        int totalLiveBytes = 0;
        ushort count = SlotCount;
        Span<ulong> occupied = stackalloc ulong[EngineConstants.PageSize / 64]; // по біту на кожен байт сторінки
        int overlappingSlot = -1;

        for (ushort i = 0; i < count; i++)
        {
            ReadSlot(i, out ushort offset, out ushort length);

            if (offset == 0 && length == 0)
            {
                continue; // Валідний tombstone
            }

            if (offset == 0 || length == 0)
            {
                throw new CorruptedPageException(
                    $"Corrupted slot {i}: partial tombstone (Offset={offset}, Length={length}).");
            }

            if (offset < freePtr || offset + length > EngineConstants.PageSize)
            {
                throw new CorruptedPageException(
                    $"Corrupted slot {i}: bounds [{offset}..{offset + length}) are outside valid data region [{freePtr}..{EngineConstants.PageSize}).");
            }

            totalLiveBytes += length;

            if (overlappingSlot < 0 && !TryMarkRange(occupied, offset, offset + length))
            {
                overlappingSlot = i;
            }
        }

        if (totalLiveBytes > EngineConstants.PageSize - freePtr)
        {
            throw new CorruptedPageException(
                $"Corrupted page: total live slot lengths ({totalLiveBytes}) exceed occupied data region ({EngineConstants.PageSize - freePtr}).");
        }

        // Перевірка перетину стоїть після перевірки суми: так повідомлення старих тестів не змінюються
        if (overlappingSlot >= 0)
        {
            ReadSlot((ushort)overlappingSlot, out ushort badOffset, out ushort badLength);
            throw new CorruptedPageException(
                $"Corrupted slot {overlappingSlot}: bytes [{badOffset}..{badOffset + badLength}) overlap another live slot.");
        }
    }

    /// <summary>Позначає байти [start, end) у бітовій карті. false, якщо хоч один із них уже позначено.</summary>
    private static bool TryMarkRange(Span<ulong> bits, int start, int end)
    {
        int firstWord = start >> 6;
        int lastWord = (end - 1) >> 6;

        for (int word = firstWord; word <= lastWord; word++)
        {
            int low = word == firstWord ? start & 63 : 0;
            int high = word == lastWord ? (end - 1) & 63 : 63;
            ulong upTo = high == 63 ? ulong.MaxValue : (1UL << (high + 1)) - 1;
            ulong mask = upTo & (ulong.MaxValue << low);

            if ((bits[word] & mask) != 0)
            {
                return false;
            }

            bits[word] |= mask;
        }

        return true;
    }

    private int FindDeletedSlot()
    {
        ushort count = SlotCount;
        for (ushort i = 0; i < count; i++)
        {
            ReadSlot(i, out ushort offset, out ushort length);
            if (offset == 0 && length == 0)
            {
                return i;
            }
        }
        return -1;
    }

    private int CalculateLiveDataBytes()
    {
        // Надгробок (0, 0) має довжину 0, тож умова не потрібна. Так само рахує й Compact().
        int total = 0;
        ushort count = SlotCount;
        for (ushort i = 0; i < count; i++)
        {
            ReadSlot(i, out _, out ushort length);
            total += length;
        }
        return total;
    }

    private void ReadSlot(ushort slotId, out ushort offset, out ushort length)
    {
        int pos = HeaderSize + slotId * SlotSize;
        offset = BinaryPrimitives.ReadUInt16LittleEndian(_data[pos..]);
        length = BinaryPrimitives.ReadUInt16LittleEndian(_data[(pos + 2)..]);
    }

    private void WriteSlot(ushort slotId, ushort offset, ushort length)
    {
        int pos = HeaderSize + slotId * SlotSize;
        BinaryPrimitives.WriteUInt16LittleEndian(_data[pos..], offset);
        BinaryPrimitives.WriteUInt16LittleEndian(_data[(pos + 2)..], length);
    }
}
