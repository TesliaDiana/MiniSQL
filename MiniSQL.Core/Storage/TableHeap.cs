using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace MiniSQL.Core.Storage;

/// <summary>
/// Керує ланцюжком SlottedPage, що належать одній таблиці.
/// Гарантує відсутність витоків пінів: у будь-який момент утримує запіненою не більше 1 сторінки.
/// </summary>
public sealed class TableHeap
{
    private readonly BufferPoolManager _bufferPool;

    // Остання сторінка, на яку вдало вставляли рядок: наступна вставка починається з неї, а не з FirstPageId
    private readonly LastInsertPage _lastInsert;

    public uint FirstPageId { get; }
    public Schema Schema { get; }

    public TableHeap(BufferPoolManager bufferPool, uint firstPageId, Schema schema, LastInsertPage? lastInsert  = null)
    {
        ArgumentNullException.ThrowIfNull(bufferPool);
        ArgumentNullException.ThrowIfNull(schema);

        if (firstPageId == EngineConstants.InvalidPageId)
        {
            throw new ArgumentException("FirstPageId cannot be InvalidPageId.", nameof(firstPageId));
        }

        _bufferPool = bufferPool;
        FirstPageId = firstPageId;
        Schema = schema;
        _lastInsert = lastInsert  ?? new LastInsertPage();
    }

    /// <summary>
    /// Виділяє та ініціалізує першу сторінку даних для нової таблиці.
    /// </summary>
    public static uint CreateFirstPage(BufferPoolManager bufferPool)
    {
        ArgumentNullException.ThrowIfNull(bufferPool);

        var frame = bufferPool.NewPage();
        uint pageId = frame.PageId;
        bool isDirty = false;

        try
        {
            SlottedPage.Initialize(frame.Data, pageId);
            isDirty = true;
            return pageId;
        }
        finally
        {
            bufferPool.UnpinPage(pageId, isDirty);
        }
    }

    public RecordId InsertTuple(Tuple tuple)
    {
        ArgumentNullException.ThrowIfNull(tuple);

        int size = TupleSerializer.CalculateSerializedSize(tuple, Schema);
        if (size > SlottedPage.MaxTupleSize)
        {
            throw new StorageException(
                $"Serialized tuple size ({size} bytes) exceeds maximum slotted page capacity ({SlottedPage.MaxTupleSize} bytes).");
        }

        Span<byte> buffer = stackalloc byte[size];
        TupleSerializer.Serialize(tuple, Schema, buffer);

        return InsertSerializedTuple(buffer);
    }

    internal bool TryGetTuple(RecordId rid, [NotNullWhen(true)] out Tuple? tuple)
    {
        var frame = _bufferPool.FetchPage(rid.PageId);
        try
        {
            var page = LoadPage(frame, rid.PageId);
            if (!page.TryGetTupleBytes(rid.SlotId, out var bytes))
            {
                tuple = null;
                return false;
            }

            tuple = TupleSerializer.Deserialize(bytes, Schema);
            return true;
        }
        finally
        {
            _bufferPool.UnpinPage(rid.PageId, isDirty: false);
        }
    }

    internal Tuple GetTuple(RecordId rid)
    {
        if (!TryGetTuple(rid, out var tuple))
        {
            throw new StorageException($"Tuple at {rid} does not exist or was deleted.");
        }

        return tuple;
    }

    public bool DeleteTuple(RecordId rid)
    {
        var frame = _bufferPool.FetchPage(rid.PageId);
        bool deleted = false;

        try
        {
            var page = LoadPage(frame, rid.PageId);
            deleted = page.DeleteTuple(rid.SlotId);
            return deleted;
        }
        finally
        {
            _bufferPool.UnpinPage(rid.PageId, isDirty: deleted);
        }
    }

    /// <summary>
    /// Оновлює рядок. Якщо новий кортеж уміщається на тій самій сторінці — зберігає старий RID.
    /// Якщо рядок виріс і не поміщається — видаляє старий слот і переносить рядок на іншу сторінку.
    /// </summary>
    public RecordId UpdateTuple(RecordId rid, Tuple newTuple)
    {
        ArgumentNullException.ThrowIfNull(newTuple);

        int size = TupleSerializer.CalculateSerializedSize(newTuple, Schema);
        if (size > SlottedPage.MaxTupleSize)
        {
            throw new StorageException(
                $"Serialized tuple size ({size} bytes) exceeds maximum slotted page capacity ({SlottedPage.MaxTupleSize} bytes).");
        }

        Span<byte> serialized = stackalloc byte[size];
        TupleSerializer.Serialize(newTuple, Schema, serialized);

        var frame = _bufferPool.FetchPage(rid.PageId);
        bool isDirty = false;
        bool updatedInSamePage = false;

        try
        {
            var page = LoadPage(frame, rid.PageId);
            if (page.TryUpdateTuple(rid.SlotId, serialized))
            {
                isDirty = true;
                updatedInSamePage = true;
            }
        }
        finally
        {
            _bufferPool.UnpinPage(rid.PageId, isDirty);
        }

        if (updatedInSamePage)
        {
            return rid;
        }

        // Не помістився на поточну сторінку: спочатку вставляємо нову копію й лише потім видаляємо стару.
        // Якщо вставка впаде, старий рядок лишається на місці.
        var newRid = InsertSerializedTuple(serialized);
        DeleteTuple(rid);
        return newRid;
    }

    /// <summary>
    /// Послідовно сканує всі живі рядки таблиці.
    /// Вичитує батч поточної сторінки й одразу відпінює її до yield return,
    /// щоб не блокувати буферний пул під час вкладених операцій або дострокового виходу (LIMIT).
    /// </summary>
    public IEnumerable<(RecordId Rid, Tuple Tuple)> Scan()
    {
        uint currentPageId = FirstPageId;
        var visitedPages = new HashSet<uint>();

        while (currentPageId != EngineConstants.InvalidPageId)
        {
            if (!visitedPages.Add(currentPageId))
            {
                throw new CorruptedPageException(
                    $"Circular page chain detected while scanning table at page {currentPageId}.");
            }

            var pageBatch = new List<(RecordId Rid, Tuple Tuple)>();
            uint nextPageId;

            var frame = _bufferPool.FetchPage(currentPageId);
            try
            {
                var page = LoadPage(frame, currentPageId);
                nextPageId = page.NextPageId;
                ushort slotCount = page.SlotCount;

                for (ushort slotId = 0; slotId < slotCount; slotId++)
                {
                    if (page.TryGetTupleBytes(slotId, out var bytes))
                    {
                        var tuple = TupleSerializer.Deserialize(bytes, Schema);
                        pageBatch.Add((new RecordId(currentPageId, slotId), tuple));
                    }
                }
            }
            finally
            {
                _bufferPool.UnpinPage(currentPageId, isDirty: false);
            }

            foreach (var entry in pageBatch)
            {
                yield return entry;
            }

            currentPageId = nextPageId;
        }
    }

    private static SlottedPage LoadPage(BufferFrame frame, uint expectedPageId)
    {
        var page = SlottedPage.Load(frame.Data);
        if (page.PageId != expectedPageId)
        {
            throw new CorruptedPageException(
                $"Page {expectedPageId} contains the header of page {page.PageId}.");
        }

        return page;
    }

    private RecordId InsertSerializedTuple(ReadOnlySpan<byte> serialized)
    {
        // Починаємо з останньої відомої сторінки з вільним місцем, а не з початку ланцюжка.
        // Рух уперед по NextPageId дійде до справжнього хвоста, навіть якщо інший екземпляр додав сторінки.
        uint currentPageId = _lastInsert.PageId != EngineConstants.InvalidPageId ? _lastInsert.PageId : FirstPageId;
        HashSet<uint>? visitedPages = null; // створюється лише тоді, коли доводиться переходити на наступну сторінку

        while (true)
        {
            if (visitedPages is not null && visitedPages.Contains(currentPageId))
            {
                throw new CorruptedPageException(
                    $"Circular page chain detected during insert at page {currentPageId}.");
            }

            uint nextPageId;
            var frame = _bufferPool.FetchPage(currentPageId);
            bool isDirty = false;

            try
            {
                var page = LoadPage(frame, currentPageId);
                if (page.TryInsertTuple(serialized, out ushort slotId))
                {
                    isDirty = true;
                    _lastInsert.PageId = currentPageId;
                    return new RecordId(currentPageId, slotId);
                }

                nextPageId = page.NextPageId;
            }
            finally
            {
                _bufferPool.UnpinPage(currentPageId, isDirty);
            }

            if (nextPageId != EngineConstants.InvalidPageId)
            {
                (visitedPages ??= new HashSet<uint>()).Add(currentPageId);
                currentPageId = nextPageId;
                continue;
            }

            // Хвостова сторінка заповнена: відпінили її вище, тепер виділяємо нову
            var newFrame = _bufferPool.NewPage();
            uint newPageId = newFrame.PageId;
            ushort newSlotId;
            bool newPageDirty = false;

            try
            {
                var newPage = SlottedPage.Initialize(newFrame.Data, newPageId);
                if (!newPage.TryInsertTuple(serialized, out newSlotId))
                {
                    throw new StorageException(
                        $"Failed to insert {serialized.Length}-byte tuple into freshly allocated page {newPageId}.");
                }

                newPageDirty = true;
            }
            finally
            {
                _bufferPool.UnpinPage(newPageId, newPageDirty);
            }

            // Прив'язуємо нову сторінку до NextPageId попередньої хвостової сторінки
            var tailFrame = _bufferPool.FetchPage(currentPageId);
            bool tailDirty = false;

            try
            {
                var tailPage = LoadPage(tailFrame, currentPageId);
                tailPage.NextPageId = newPageId;
                tailDirty = true;
            }
            finally
            {
                _bufferPool.UnpinPage(currentPageId, tailDirty);
            }

            _lastInsert.PageId = newPageId;
            return new RecordId(newPageId, newSlotId);
        }
    }
}
