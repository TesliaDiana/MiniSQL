using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;

namespace MiniSQL.Core.Storage;

/// <summary>
/// Керує системним каталогом БД на Page 0.
/// Бінарний формат заголовка Page 0 (16 байт):
/// [0..4]   Magic ("MSQL")
/// [4..6]   ushort FormatVersion (1)
/// [6..8]   ushort PageType (0 = Catalog)
/// [8..10]  ushort TableCount
/// [10..12] ushort PayloadLength
/// [12..16] uint   Reserved (0)
/// Далі йдуть послідовно серіалізовані метадані таблиць та їхніх схем.
/// </summary>
public sealed class CatalogManager : ITableCatalog
{
    public const uint CatalogPageId = 0;
    public const ushort FormatVersion = 1;
    public const ushort CatalogPageType = 0;
    public const int HeaderSize = 16;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(EngineConstants.MagicSignature);

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly BufferPoolManager _bufferPool;
    private readonly Dictionary<string, TableMetadata> _tables = new(StringComparer.OrdinalIgnoreCase);
    
    // Ключ: FirstPageId таблиці. Сторінки не перевикористовуються, тож після DROP і CREATE ключ не збігається
    private readonly Dictionary<uint, TailHint> _tailHints = new();

    private CatalogManager(BufferPoolManager bufferPool)
    {
        _bufferPool = bufferPool;
    }

    /// <summary>
    /// Ініціалізує порожній каталог на Page 0 для щойно створеного файлу БД.
    /// </summary>
    public static CatalogManager CreateNew(BufferPoolManager bufferPool)
    {
        ArgumentNullException.ThrowIfNull(bufferPool);

        var catalog = new CatalogManager(bufferPool);
        var frame = bufferPool.NewPage();
        uint pageId = frame.PageId;
        bool isDirty = false;

        try
        {
            if (pageId != CatalogPageId)
            {
                throw new StorageException(
                    $"Catalog must be allocated on page {CatalogPageId}, but received page {pageId}.");
            }

            catalog.WriteCatalogToBuffer(frame.Data);
            isDirty = true;
            return catalog;
        }
        finally
        {
            bufferPool.UnpinPage(pageId, isDirty);
        }
    }

    /// <summary>
    /// Завантажує та валідує існуючий системний каталог із Page 0.
    /// </summary>
    public static CatalogManager LoadExisting(BufferPoolManager bufferPool)
    {
        ArgumentNullException.ThrowIfNull(bufferPool);

        var catalog = new CatalogManager(bufferPool);
        var frame = bufferPool.FetchPage(CatalogPageId);

        try
        {
            catalog.LoadCatalogFromBuffer(frame.Data);
            return catalog;
        }
        finally
        {
            bufferPool.UnpinPage(CatalogPageId, isDirty: false);
        }
    }

    public bool TableExists(string tableName)
    {
        return !string.IsNullOrWhiteSpace(tableName) && _tables.ContainsKey(tableName);
    }

    public bool TryGetTable(string tableName, [NotNullWhen(true)] out TableMetadata? metadata)
    {
        if (string.IsNullOrWhiteSpace(tableName))
        {
            metadata = null;
            return false;
        }

        return _tables.TryGetValue(tableName, out metadata);
    }

    public TableMetadata GetTable(string tableName)
    {
        if (!TryGetTable(tableName, out var metadata))
        {
            throw new ExecutionException($"Table '{tableName}' does not exist.");
        }

        return metadata;
    }

    public IReadOnlyCollection<TableMetadata> GetAllTables() => _tables.Values.ToList().AsReadOnly();

    public TableMetadata CreateTable(string tableName, Schema schema)
    {
        if (string.IsNullOrWhiteSpace(tableName))
        {
            throw new ExecutionException("Table name cannot be empty.");
        }

        ArgumentNullException.ThrowIfNull(schema);
        if (schema.Count == 0)
        {
            throw new ExecutionException($"Table '{tableName}' must have at least one column.");
        }

        if (_tables.ContainsKey(tableName))
        {
            throw new ExecutionException($"Table '{tableName}' already exists.");
        }

        // Спочатку перевіряємо, чи поміститься оновлений каталог на Page 0, ще до виділення нової сторінки даних
        var placeholder = new TableMetadata(tableName, FirstPageId: 1, schema);
        _tables.Add(tableName, placeholder);
        try
        {
            Span<byte> dryRun = stackalloc byte[EngineConstants.PageSize];
            WriteCatalogToBuffer(dryRun);
        }
        catch
        {
            _tables.Remove(tableName);
            throw;
        }

        // Виділяємо реальну першу сторінку таблиці та зберігаємо оновлений Page 0
        uint firstPageId;
        try
        {
            firstPageId = TableHeap.CreateFirstPage(_bufferPool);
        }
        catch
        {
            _tables.Remove(tableName);
            throw;
        }
        var metadata = new TableMetadata(tableName, firstPageId, schema);
        _tables[tableName] = metadata;

        try
        {
            PersistToDisk();
            return metadata;
        }
        catch
        {
            _tables.Remove(tableName);
            throw;
        }
    }

    public void DropTable(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName) || !_tables.TryGetValue(tableName, out var existing))
        {
            throw new ExecutionException($"Table '{tableName}' does not exist.");
        }

        _tables.Remove(tableName);
        try
        {
            PersistToDisk();
        }
        catch
        {
            _tables[existing.Name] = existing;
            throw;
        }

        _tailHints.Remove(existing.FirstPageId); // сторінки не перевикористовуються, запис більше не потрібен
    }

    public TableHeap OpenTableHeap(string tableName)
    {
        var metadata = GetTable(tableName);
        if (!_tailHints.TryGetValue(metadata.FirstPageId, out var hint))
        {
            hint = new TailHint();
            _tailHints[metadata.FirstPageId] = hint;
        }

        return new TableHeap(_bufferPool, metadata.FirstPageId, metadata.Schema, hint);
    }

    private void PersistToDisk()
    {
        // Серіалізуємо спочатку в тимчасовий буфер на стеку, щоб не пошкодити Page 0 у разі переповнення
        Span<byte> staging = stackalloc byte[EngineConstants.PageSize];
        WriteCatalogToBuffer(staging);

        var frame = _bufferPool.FetchPage(CatalogPageId);
        bool isDirty = false;

        try
        {
            staging.CopyTo(frame.Data);
            isDirty = true;
        }
        finally
        {
            _bufferPool.UnpinPage(CatalogPageId, isDirty);
        }
    }

    private void WriteCatalogToBuffer(Span<byte> destination)
    {
        if (destination.Length != EngineConstants.PageSize)
        {
            throw new ArgumentException($"Catalog buffer must be {EngineConstants.PageSize} bytes.", nameof(destination));
        }

        destination.Clear();
        int offset = HeaderSize;

        foreach (var table in _tables.Values)
        {
            WriteString(destination, ref offset, table.Name);
            EnsureCapacity(offset, sizeof(uint) + sizeof(ushort));

            BinaryPrimitives.WriteUInt32LittleEndian(destination[offset..], table.FirstPageId);
            offset += sizeof(uint);

            if (table.Schema.Count > ushort.MaxValue)
            {
                throw new StorageException(
                    $"Table '{table.Name}' has too many columns ({table.Schema.Count}).");
            }

            BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)table.Schema.Count);
            offset += sizeof(ushort);

            for (int i = 0; i < table.Schema.Count; i++)
            {
                var col = table.Schema[i];
                WriteString(destination, ref offset, col.Name);
                EnsureCapacity(offset, 2);

                destination[offset++] = (byte)col.Type;
                destination[offset++] = (byte)(col.IsNullable ? 1 : 0);
            }
        }

        ushort payloadLength = checked((ushort)(offset - HeaderSize));

        MagicBytes.AsSpan().CopyTo(destination[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[6..], CatalogPageType);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], checked((ushort)_tables.Count));
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], payloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], 0);
    }

    private void LoadCatalogFromBuffer(ReadOnlySpan<byte> source)
    {
        if (source.Length != EngineConstants.PageSize)
        {
            throw new CorruptedPageException(
                $"Invalid catalog page size: expected {EngineConstants.PageSize}, got {source.Length}.");
        }

        if (!source[..4].SequenceEqual(MagicBytes.AsSpan()))
        {
            throw new CorruptedPageException("Corrupted Page 0: invalid database magic header.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(source[4..]);
        if (version != FormatVersion)
        {
            throw new CorruptedPageException(
                $"Unsupported catalog format version: expected {FormatVersion}, got {version}.");
        }

        ushort pageType = BinaryPrimitives.ReadUInt16LittleEndian(source[6..]);
        if (pageType != CatalogPageType)
        {
            throw new CorruptedPageException(
                $"Corrupted Page 0: expected page type {CatalogPageType}, got {pageType}.");
        }

        ushort tableCount = BinaryPrimitives.ReadUInt16LittleEndian(source[8..]);
        ushort payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(source[10..]);
        int endOffset = HeaderSize + payloadLength;

        if (endOffset > EngineConstants.PageSize)
        {
            throw new CorruptedPageException(
                $"Corrupted Page 0: payload length ({payloadLength}) exceeds page boundary.");
        }

        _tables.Clear();
        int offset = HeaderSize;
        var seenFirstPages = new HashSet<uint>();

        for (int t = 0; t < tableCount; t++)
        {
            string tableName = ReadString(source, ref offset, endOffset, "table name");
            if (string.IsNullOrWhiteSpace(tableName))
            {
                throw new CorruptedPageException("Corrupted Page 0: table name is blank.");
            }
            EnsureReadable(offset, sizeof(uint) + sizeof(ushort), endOffset, "table metadata");

            uint firstPageId = BinaryPrimitives.ReadUInt32LittleEndian(source[offset..]);
            offset += sizeof(uint);

            if (firstPageId == CatalogPageId || firstPageId == EngineConstants.InvalidPageId)
            {
                throw new CorruptedPageException(
                    $"Corrupted Page 0: invalid FirstPageId ({firstPageId}) for table '{tableName}'.");
            }

            
            if (!seenFirstPages.Add(firstPageId))
            {
                throw new CorruptedPageException(
                    $"Corrupted Page 0: duplicate FirstPageId ({firstPageId}) for table '{tableName}'.");
            }

            ushort colCount = BinaryPrimitives.ReadUInt16LittleEndian(source[offset..]);
            offset += sizeof(ushort);

            if (colCount == 0)
            {
                throw new CorruptedPageException(
                    $"Corrupted Page 0: table '{tableName}' has zero columns.");
            }

            var columns = new ColumnDef[colCount];
            for (int c = 0; c < colCount; c++)
            {
                string colName = ReadString(source, ref offset, endOffset, "column name");
                EnsureReadable(offset, 2, endOffset, "column flags");

                var dataType = (DataType)source[offset++];
                if (!Enum.IsDefined(dataType))
                {
                    throw new CorruptedPageException(
                        $"Corrupted Page 0: unknown DataType ({(byte)dataType}) in column '{colName}'.");
                }

                byte flags = source[offset++];
                if ((flags & ~1) != 0)
                {
                    throw new CorruptedPageException(
                        $"Corrupted Page 0: invalid flags byte (0x{flags:X2}) in column '{colName}'.");
                }

                try
                {
                    columns[c] = new ColumnDef(colName, dataType, IsNullable: (flags & 1) != 0);
                }
                catch (ArgumentException ex)
                {
                    throw new CorruptedPageException(
                        $"Corrupted Page 0: invalid column definition '{colName}' in table '{tableName}'.", ex);
                }
            }

            Schema schema;
            try
            {
                schema = new Schema([.. columns]);
            }
            catch (Exception ex) when (ex is ArgumentException or ExecutionException)
            {
                throw new CorruptedPageException(
                    $"Corrupted Page 0: invalid schema definition for table '{tableName}'.", ex);
            }

            var metadata = new TableMetadata(tableName, firstPageId, schema);
            if (!_tables.TryAdd(tableName, metadata))
            {
                throw new CorruptedPageException(
                    $"Corrupted Page 0: duplicate table entry '{tableName}'.");
            }
        }

        if (offset != endOffset)
        {
            throw new CorruptedPageException(
                $"Corrupted Page 0: {endOffset - offset} unexpected trailing bytes in catalog payload.");
        }
    }

    private static void WriteString(Span<byte> destination, ref int offset, string text)
    {
        int byteCount = StrictUtf8.GetByteCount(text);
        if (byteCount == 0 || byteCount > ushort.MaxValue)
        {
            throw new StorageException($"Invalid catalog identifier length ({byteCount} bytes).");
        }

        EnsureCapacity(offset, sizeof(ushort) + byteCount);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)byteCount);
        offset += sizeof(ushort);

        offset += StrictUtf8.GetBytes(text.AsSpan(), destination.Slice(offset, byteCount));
    }

    private static string ReadString(ReadOnlySpan<byte> source, ref int offset, int endOffset, string fieldLabel)
    {
        EnsureReadable(offset, sizeof(ushort), endOffset, fieldLabel);
        ushort byteCount = BinaryPrimitives.ReadUInt16LittleEndian(source[offset..]);
        offset += sizeof(ushort);

        if (byteCount == 0)
        {
            throw new CorruptedPageException($"Corrupted Page 0: empty {fieldLabel}.");
        }

        EnsureReadable(offset, byteCount, endOffset, fieldLabel);
        try
        {
            string value = StrictUtf8.GetString(source.Slice(offset, byteCount));
            offset += byteCount;
            return value;
        }
        catch (DecoderFallbackException ex)
        {
            throw new CorruptedPageException($"Corrupted Page 0: invalid UTF-8 in {fieldLabel}.", ex);
        }
    }

    private static void EnsureCapacity(int offset, int requiredBytes)
    {
        if (offset + requiredBytes > EngineConstants.PageSize)
        {
            throw new StorageException(
                $"System catalog exceeds maximum Page 0 capacity ({EngineConstants.PageSize} bytes).");
        }
    }

    private static void EnsureReadable(int offset, int requiredBytes, int endOffset, string fieldLabel)
    {
        if (offset + requiredBytes > endOffset)
        {
            throw new CorruptedPageException(
                $"Corrupted Page 0: unexpected end of catalog while reading {fieldLabel}.");
        }
    }
}
