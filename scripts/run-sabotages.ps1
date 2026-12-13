# Запуск з кореня репозиторію:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run-sabotages.ps1
# Один саботаж:  ... -File scripts/run-sabotages.ps1 -Only S03
param([string]$Only = "", [string]$Extra = "", [switch]$ExtraOnly)

if (git status --porcelain --untracked-files=no) {
    Write-Host "Uncommitted changes in tracked files. Commit or stash them first."
    exit 1
}

$core = "MiniSQL.Core"
$sabotages = @(
    @{ Id = "S01"; Title = "Double stored big-endian (writer and reader)"; Edits = @(
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'BinaryPrimitives.WriteDoubleLittleEndian(destination[offset..], value.AsDouble)'; New = 'BinaryPrimitives.WriteDoubleBigEndian(destination[offset..], value.AsDouble)' },
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'BinaryPrimitives.ReadDoubleLittleEndian(source.Slice(offset, sizeof(double)))'; New = 'BinaryPrimitives.ReadDoubleBigEndian(source.Slice(offset, sizeof(double)))' }
    ) },
    @{ Id = "S02"; Title = "Boolean stored inverted (true=0, false=1) in writer and reader"; Edits = @(
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'destination[offset++] = value.AsBoolean ? (byte)1 : (byte)0;'; New = 'destination[offset++] = value.AsBoolean ? (byte)0 : (byte)1;' },
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'values[i] = DataValue.FromBoolean(boolByte == 1);'; New = 'values[i] = DataValue.FromBoolean(boolByte == 0);' }
    ) },
    @{ Id = "S03"; Title = "Page header NextPageId big-endian"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'BinaryPrimitives.ReadUInt32LittleEndian(_data[NextPageIdOffset..])'; New = 'BinaryPrimitives.ReadUInt32BigEndian(_data[NextPageIdOffset..])' },
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'BinaryPrimitives.WriteUInt32LittleEndian(_data[NextPageIdOffset..], value)'; New = 'BinaryPrimitives.WriteUInt32BigEndian(_data[NextPageIdOffset..], value)' }
    ) },
    @{ Id = "S04"; Title = "Page header PageId big-endian"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'BinaryPrimitives.ReadUInt32LittleEndian(_data[PageIdOffset..])'; New = 'BinaryPrimitives.ReadUInt32BigEndian(_data[PageIdOffset..])' },
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'BinaryPrimitives.WriteUInt32LittleEndian(_data[PageIdOffset..], value)'; New = 'BinaryPrimitives.WriteUInt32BigEndian(_data[PageIdOffset..], value)' }
    ) },
    @{ Id = "S05"; Title = "Catalog name-length prefix big-endian"; Edits = @(
        @{ File = "$core/Storage/CatalogManager.cs"; Old = 'BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)byteCount);'; New = 'BinaryPrimitives.WriteUInt16BigEndian(destination[offset..], (ushort)byteCount);' },
        @{ File = "$core/Storage/CatalogManager.cs"; Old = 'ushort byteCount = BinaryPrimitives.ReadUInt16LittleEndian(source[offset..]);'; New = 'ushort byteCount = BinaryPrimitives.ReadUInt16BigEndian(source[offset..]);' }
    ) },
    @{ Id = "S06"; Title = "A file with only the catalog page is treated as a new database"; Edits = @(
        @{ File = "$core/Engine/DatabaseEngine.cs"; Old = 'bool isNew = disk.PageCount == 0;'; New = 'bool isNew = disk.PageCount <= 1;' }
    ) },
    @{ Id = "S07"; Title = "Tail hint is not updated after a successful insert into an existing page"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_lastInsert.PageId = currentPageId;'; New = '/* sabotage: hint not updated */' }
    ) },
    @{ Id = "S08"; Title = "Unary minus binds looser than + and *"; Edits = @(
        @{ File = "$core/Parsing/Parser.cs"; Old = 'private const int BpUnary = 13;'; New = 'private const int BpUnary = 8;' }
    ) },
    @{ Id = "S09"; Title = "CONTROL: ORDER BY removed from the plan"; Edits = @(
        @{ File = "$core/Execution/SelectPlanner.cs"; Old = 'plan = new SortOperator(plan, statement.OrderBy);'; New = '/* sort removed */' }
    ) },
    @{ Id = "S10"; Title = "CONTROL: database file opened with FileShare.ReadWrite"; Edits = @(
        @{ File = "$core/Storage/DiskStorageManager.cs"; Old = 'FileShare.None,'; New = 'FileShare.ReadWrite,' }
    ) },
    @{ Id = "S11"; Title = "CONTROL: moving UPDATE deletes the old row before inserting the copy"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = 'DeleteTuple(rid);'; New = '/* moved above */' },
        @{ File = "$core/Storage/TableHeap.cs"; Old = 'var newRid = InsertSerializedTuple(serialized);'; New = 'DeleteTuple(rid); var newRid = InsertSerializedTuple(serialized);' }
    ) },
    @{ Id = "S12"; Title = "LRU evicts the MOST recently used page"; Edits = @(
        @{ File = "$core/Storage/LruReplacer.cs"; Old = 'var victimNode = _lruList.First;'; New = 'var victimNode = _lruList.Last;' },
        @{ File = "$core/Storage/LruReplacer.cs"; Old = '_lruList.RemoveFirst();'; New = '_lruList.RemoveLast();' }
    ) },
    @{ Id = "S13"; Title = "A page with one pin left becomes evictable"; Edits = @(
        @{ File = "$core/Storage/BufferPoolManager.cs"; Old = 'if (frame.PinCount == 0)'; New = 'if (frame.PinCount <= 1)' }
    ) },
    @{ Id = "S14"; Title = "Buffer pool holds one frame more than its size"; Edits = @(
        @{ File = "$core/Storage/BufferPoolManager.cs"; Old = 'if (_pageTable.Count < _poolSize)'; New = 'if (_pageTable.Count <= _poolSize)' }
    ) },
    @{ Id = "S15"; Title = "Compaction leaves the freed space unzeroed"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = '_data.Slice(dirEnd, writeCursor - dirEnd).Clear();'; New = '/* not cleared */' }
    ) },
    @{ Id = "S16"; Title = "Growing update forgets that the old row frees its own space"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'int otherLiveBytes = CalculateLiveDataBytes() - oldLength;'; New = 'int otherLiveBytes = CalculateLiveDataBytes();' }
    ) },
    @{ Id = "S17"; Title = "Insert thinks one byte less is free after compaction"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'int totalFreeAfterCompact = EngineConstants.PageSize - DirectoryEnd - CalculateLiveDataBytes();'; New = 'int totalFreeAfterCompact = EngineConstants.PageSize - DirectoryEnd - CalculateLiveDataBytes() - 1;' }
    ) },
    @{ Id = "S18"; Title = "New page is not linked to the previous tail"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = 'tailPage.NextPageId = newPageId;'; New = '/* not linked */' }
    ) },
    @{ Id = "S19"; Title = "Tail hint is not updated when a new page is allocated"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_lastInsert.PageId = newPageId;'; New = '/* hint not updated */' }
    ) },
    @{ Id = "S20"; Title = "ORDER BY 0 is accepted as a position"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'if (position < 1 || position > boundColumns.Count)'; New = 'if (position < 0 || position > boundColumns.Count)' }
    ) },
    @{ Id = "S21"; Title = "Qualified star over a join uses wrong column offsets"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'columnOffset += scopeTable.Schema.Count;'; New = '/* offset not advanced */' }
    ) },
    @{ Id = "S22"; Title = "Binary operators become right-associative"; Edits = @(
        @{ File = "$core/Parsing/Parser.cs"; Old = 'var right = ParseBindingPower(bp + 1);'; New = 'var right = ParseBindingPower(bp);' }
    ) },
    @{ Id = "S23"; Title = "NOT binds tighter than comparisons"; Edits = @(
        @{ File = "$core/Parsing/Parser.cs"; Old = 'private const int BpNot = 5;'; New = 'private const int BpNot = 8;' }
    ) },
    @{ Id = "S24"; Title = "OR binds tighter than AND"; Edits = @(
        @{ File = "$core/Parsing/Parser.cs"; Old = 'private const int BpOr = 1;'; New = 'private const int BpOr = 4;' }
    ) },
    @{ Id = "S25"; Title = "A NULL predicate passes WHERE"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'return !result.IsNull && result.AsBoolean;'; New = 'return result.IsNull || result.AsBoolean;' }
    ) },
    @{ Id = "S26"; Title = "AND no longer short-circuits on FALSE"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'if (!left.IsNull && !left.AsBoolean)'; New = 'if (false)' }
    ) },
    @{ Id = "S27"; Title = "ORDER BY ... DESC is ignored"; Edits = @(
        @{ File = "$core/Execution/SortOperator.cs"; Old = 'return _orderBy[i].IsDescending ? -cmp : cmp;'; New = 'return cmp;' }
    ) },
    @{ Id = "S28"; Title = "Identifiers cannot start with an underscore"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'if (char.IsLetter(ch) || ch == ''_'')'; New = 'if (char.IsLetter(ch))' }
    ) },
    @{ Id = "S29"; Title = "TableFormatter may cut an emoji in half"; Edits = @(
        @{ File = "MiniSQL.CLI/TableFormatter.cs"; Old = 'if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))'; New = 'if (false)' }
    ) },
    @{ Id = "S30"; Title = "Numbers are no longer right-aligned"; Edits = @(
        @{ File = "MiniSQL.CLI/TableFormatter.cs"; Old = 'rightAligned[i] = schema[i].Type is DataType.Int32 or DataType.Double;'; New = 'rightAligned[i] = false;' }
    ) },
    @{ Id = "S31"; Title = "INT is no longer widened to DOUBLE on INSERT"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'if (expr.ResultType == DataType.Int32 && column.Type == DataType.Double)'; New = 'if (expr.ResultType == DataType.Int32 && column.Type == DataType.Boolean)' }
    ) },
    @{ Id = "S32"; Title = "UPDATE assignments see already-updated values (a = b, b = a)"; Edits = @(
        @{ File = "$core/Execution/UpdateExecutor.cs"; Old = 'values[assignment.ColumnIndex] = ExpressionEvaluator.Evaluate(assignment.Value, tuple.Values);'; New = 'values[assignment.ColumnIndex] = ExpressionEvaluator.Evaluate(assignment.Value, values);' }
    ) },
    @{ Id = "S33"; Title = "String length prefix stored big-endian in tuples"; Edits = @(
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)byteCount);'; New = 'BinaryPrimitives.WriteUInt16BigEndian(destination[offset..], (ushort)byteCount);' },
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(offset, sizeof(ushort)))'; New = 'BinaryPrimitives.ReadUInt16BigEndian(source.Slice(offset, sizeof(ushort)))' }
    ) },
    @{ Id = "S34"; Title = "Identifiers cannot contain digits"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'while (!IsAtEnd && (char.IsLetterOrDigit(Current) || Current == ''_''))'; New = 'while (!IsAtEnd && (char.IsLetter(Current) || Current == ''_''))' }
    ) },
    @{ Id = "S35"; Title = "A bare NULL is rejected as a WHERE condition"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'if (bound.ResultType is not null && bound.ResultType != DataType.Boolean)'; New = 'if (bound.ResultType != DataType.Boolean)' }
    ) },
    @{ Id = "S36"; Title = "A failed eviction write makes the victim page unevictable"; Edits = @(
        @{ File = "$core/Storage/BufferPoolManager.cs"; Old = '_replacer.Unpin(victimPageId);'; New = '/* victim forgotten */' }
    ) },
    @{ Id = "S37"; Title = "CONTROL: failed DROP TABLE does not restore the table"; Edits = @(
        @{ File = "$core/Storage/CatalogManager.cs"; Old = '_tables[existing.Name] = existing;'; New = '/* not restored */' }
    ) },
    @{ Id = "S38"; Title = "CONTROL: unqualified column lookup after JOIN matches any suffix"; Edits = @(
        @{ File = "$core/Common/Schema.cs"; Old = 'string suffix = "." + columnName;'; New = 'string suffix = columnName;' }
    ) },
    @{ Id = "S39"; Title = "Off-by-one in tuple bounds check rejects a tuple ending exactly at page end"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'if (offset < FreeSpacePointer || offset + length > EngineConstants.PageSize)'; New = 'if (offset < FreeSpacePointer || offset + length >= EngineConstants.PageSize)' }
    ) },
    @{ Id = "S40"; Title = "Max tuple size comparison is off by one, so a maximum-size tuple is rejected"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'if (tupleBytes.Length > MaxTupleSize)'; New = 'if (tupleBytes.Length >= MaxTupleSize)' }
    ) },
    @{ Id = "S41"; Title = "Directory space requirement inverted: slot bytes counted only when reusing a slot"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'int directoryBytesNeeded = reusableSlot == -1 ? SlotSize : 0;'; New = 'int directoryBytesNeeded = reusableSlot == -1 ? 0 : SlotSize;' }
    ) },
    @{ Id = "S42"; Title = "New page free-space pointer initialized one byte short of page end"; Edits = @(
        @{ File = "$core/Storage/SlottedPage.cs"; Old = 'page.FreeSpacePointer = EngineConstants.PageSize;'; New = 'page.FreeSpacePointer = EngineConstants.PageSize - 1;' }
    ) },
    @{ Id = "S43"; Title = "Cache hit no longer removes the page from the replacer, so a pinned page can be evicted"; Edits = @(
        @{ File = "$core/Storage/BufferPoolManager.cs"; Old = '_replacer.Pin(pageId);'; New = '' }
    ) },
    @{ Id = "S44"; Title = "Re-unpinned page moved to LRU head instead of MRU tail"; Edits = @(
        @{ File = "$core/Storage/LruReplacer.cs"; Old = '_lruList.AddLast(existingNode);'; New = '_lruList.AddFirst(existingNode);' }
    ) },
    @{ Id = "S45"; Title = "AllocatePage returns an id one past the end, leaving a hole in the file"; Edits = @(
        @{ File = "$core/Storage/DiskStorageManager.cs"; Old = 'uint newPageId = PageCount;'; New = 'uint newPageId = PageCount + 1;' }
    ) },
    @{ Id = "S46"; Title = "DeleteTuple never marks the page dirty, so deletions can be lost on eviction"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_bufferPool.UnpinPage(rid.PageId, isDirty: deleted);'; New = '_bufferPool.UnpinPage(rid.PageId, isDirty: false);' }
    ) },
    @{ Id = "S47"; Title = "String length check uses >=, so an empty string at the end of a tuple is reported as corrupted"; Edits = @(
        @{ File = "$core/Storage/TupleSerializer.cs"; Old = 'if (offset + strByteLength > source.Length)'; New = 'if (offset + strByteLength >= source.Length)' }
    ) },
    @{ Id = "S48"; Title = "CRLF line break counted twice because the lookahead check is inverted"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'if (IsAtEnd || _source[_position] != ''\n'')'; New = 'if (IsAtEnd || _source[_position] == ''\n'')' }
    ) },
    @{ Id = "S49"; Title = "Decimal point no longer requires a following digit, so '1.' becomes a float"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'if (!IsAtEnd && Current == ''.'' && IsAsciiDigit(PeekNext()))'; New = 'if (!IsAtEnd && Current == ''.'')' }
    ) },
    @{ Id = "S50"; Title = "FLOAT keyword mapped to Int token instead of Double"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = '["FLOAT"] = TokenType.Double'; New = '["FLOAT"] = TokenType.Int' }
    ) },
    @{ Id = "S51"; Title = "Line comment detection uses || instead of &&, so a lone '-' starts a comment"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'if (Current == ''-'' && PeekNext() == ''-'')'; New = 'if (Current == ''-'' || PeekNext() == ''-'')' }
    ) },
    @{ Id = "S52"; Title = "'<' token produced as LessOrEqual"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = ': new Token(TokenType.Less, "<", startLine, startCol),'; New = ': new Token(TokenType.LessOrEqual, "<", startLine, startCol),' }
    ) },
    @{ Id = "S53"; Title = "'>=' token produced as Greater"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = '? new Token(TokenType.GreaterOrEqual, ">=", startLine, startCol)'; New = '? new Token(TokenType.Greater, ">=", startLine, startCol)' }
    ) },
    @{ Id = "S54"; Title = "Escaped quote check peeks one character too far, so '' inside a string ends the literal"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'if (!IsAtEnd && Current == ''\'''')'; New = 'if (!IsAtEnd && PeekNext() == ''\'''')' }
    ) },
    @{ Id = "S55"; Title = "PeekNext bounds check off by one, causing IndexOutOfRange on the last character"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = '_position + 1 < _source.Length'; New = '_position + 1 <= _source.Length' }
    ) },
    @{ Id = "S56"; Title = "NullBitmap byte length uses truncating division, so tables with fewer than 8 columns get a 0-byte bitmap"; Edits = @(
        @{ File = "$core/Common/NullBitmap.cs"; Old = 'return (columnCount + 7) / 8;'; New = 'return columnCount / 8;' }
    ) },
    @{ Id = "S57"; Title = "NullBitmap.IsNull comparison inverted"; Edits = @(
        @{ File = "$core/Common/NullBitmap.cs"; Old = 'return (bitmap[byteIndex] & bitMask) != 0;'; New = 'return (bitmap[byteIndex] & bitMask) == 0;' }
    ) },
    @{ Id = "S58"; Title = "Two NULLs compare as NULL < NULL instead of equal (CompareTo returns 1 for NULL vs NULL ordering side)"; Edits = @(
        @{ File = "$core/Common/DataValue.cs"; Old = 'return other.IsNull ? 0 : -1;'; New = 'return other.IsNull ? 0 : 1;' }
    ) },
    @{ Id = "S59"; Title = "Surrogate vs non-surrogate ordering reversed in code point comparison"; Edits = @(
        @{ File = "$core/Common/DataValue.cs"; Old = 'return xIsSurrogate ? 1 : -1;'; New = 'return xIsSurrogate ? -1 : 1;' }
    ) },
    @{ Id = "S60"; Title = "Double equality uses == instead of Equals, so NaN no longer equals NaN"; Edits = @(
        @{ File = "$core/Common/DataValue.cs"; Old = 'DataType.Double => _doubleValue.Equals(other._doubleValue)'; New = 'DataType.Double => _doubleValue == other._doubleValue' }
    ) },
    @{ Id = "S61"; Title = "Column name lookup made case-sensitive"; Edits = @(
        @{ File = "$core/Common/Schema.cs"; Old = '_nameToIndex = new Dictionary<string, int>(_columns.Length, StringComparer.OrdinalIgnoreCase);'; New = '_nameToIndex = new Dictionary<string, int>(_columns.Length, StringComparer.Ordinal);' }
    ) },
    @{ Id = "S62"; Title = "Schema.Combine concatenates columns in the wrong order"; Edits = @(
        @{ File = "$core/Common/Schema.cs"; Old = 'return new Schema(_columns.Concat(other._columns));'; New = 'return new Schema(other._columns.Concat(_columns));' }
    ) },
    @{ Id = "S63"; Title = "Tuple.Concat copies right values to index 0, overwriting the left part"; Edits = @(
        @{ File = "$core/Common/Tuple.cs"; Old = 'Array.Copy(right._values, 0, combined, left._values.Length, right._values.Length);'; New = 'Array.Copy(right._values, 0, combined, 0, right._values.Length);' }
    ) },
    @{ Id = "S64"; Title = "SELECT result reports returned row count as RowsAffected"; Edits = @(
        @{ File = "$core/Engine/QueryResult.cs"; Old = 'return new QueryResult(schema, rows, 0, $"{rows.Count} row(s) returned.");'; New = 'return new QueryResult(schema, rows, rows.Count, $"{rows.Count} row(s) returned.");' }
    ) },
    @{ Id = "S65"; Title = "New-database detection checks for exactly one page instead of an empty file"; Edits = @(
        @{ File = "$core/Engine/DatabaseEngine.cs"; Old = 'bool isNew = disk.PageCount == 0;'; New = 'bool isNew = disk.PageCount == 1;' }
    ) },
    @{ Id = "S66"; Title = "DELETE without a WHERE clause deletes nothing because the null check is inverted"; Edits = @(
        @{ File = "$core/Execution/DeleteExecutor.cs"; Old = 'if (statement.WhereClause is null ||'; New = 'if (statement.WhereClause is not null &&' }
    ) },
    @{ Id = "S67"; Title = "LIMIT/OFFSET placed before ORDER BY in the plan, so limiting happens on unsorted rows"; Edits = @(
        @{ File = "$core/Execution/SelectPlanner.cs"; Old = 'if (statement.OrderBy.Count > 0)'; New = 'if (statement.OrderBy.Count > 1)' }
    ) },
    @{ Id = "S68"; Title = "LIMIT check uses > instead of >=, returning one row too many"; Edits = @(
        @{ File = "$core/Execution/LimitOperator.cs"; Old = 'if (_limit.HasValue && _returned >= _limit.Value)'; New = 'if (_limit.HasValue && _returned > _limit.Value)' }
    ) },
    @{ Id = "S69"; Title = "OFFSET skip loop stops one row early"; Edits = @(
        @{ File = "$core/Execution/LimitOperator.cs"; Old = 'while (_skipped < _offset)'; New = 'while (_skipped < _offset - 1)' }
    ) },
    @{ Id = "S70"; Title = "AND treats a NULL right operand as FALSE (TRUE AND NULL gives FALSE)"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'if (!right.IsNull && !right.AsBoolean)'; New = 'if (right.IsNull || !right.AsBoolean)' }
    ) },
    @{ Id = "S71"; Title = "IS NULL / IS NOT NULL negation swapped"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'return DataValue.FromBoolean(expr.IsNegated ? !value.IsNull : value.IsNull);'; New = 'return DataValue.FromBoolean(expr.IsNegated ? value.IsNull : !value.IsNull);' }
    ) },
    @{ Id = "S72"; Title = "Division by zero check for Int32 ignored (divisor compared to 1 instead of 0)"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'if (op == BinaryOperator.Divide && b == 0)'; New = 'if (op == BinaryOperator.Divide && b == 1)' }
    ) },
    @{ Id = "S73"; Title = "JoinedRow indexer uses wrong boundary, so the first right-side column is read from the left row"; Edits = @(
        @{ File = "$core/Execution/NestedLoopJoinOperator.cs"; Old = 'index < _left.Count ? _left[index] : _right[index - _left.Count];'; New = 'index <= _left.Count ? _left[index] : _right[index - _left.Count];' }
    ) },
    @{ Id = "S74"; Title = "DESC sort direction not applied: comparison result is no longer negated"; Edits = @(
        @{ File = "$core/Execution/SortOperator.cs"; Old = 'return _orderBy[i].IsDescending ? -cmp : cmp;'; New = 'return _orderBy[i].IsDescending ? cmp : -cmp;' }
    ) },
    @{ Id = "S75"; Title = "OR treats a NULL left operand as TRUE (NULL OR FALSE gives TRUE)"; Edits = @(
        @{ File = "$core/Execution/ExpressionEvaluator.cs"; Old = 'if (!left.IsNull && left.AsBoolean)'; New = 'if (left.IsNull || left.AsBoolean)' }
    ) },
    @{ Id = "S76"; Title = "Line comment is not terminated by a lone CR"; Edits = @(
        @{ File = "$core/Parsing/Lexer.cs"; Old = 'while (!IsAtEnd && Current != ''\n'' && Current != ''\r'')'; New = 'while (!IsAtEnd && Current != ''\n'')' }
    ) },
    @{ Id = "S77"; Title = "Table qualifier lookup is case-sensitive"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase)'; New = 'string.Equals(t.Name, tableName, StringComparison.Ordinal)' }
    ) },
    @{ Id = "S78"; Title = "Qualified star table name is case-sensitive"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'string.Equals(star.TableName, scopeTable.Name, StringComparison.OrdinalIgnoreCase)'; New = 'string.Equals(star.TableName, scopeTable.Name, StringComparison.Ordinal)' }
    ) },
    @{ Id = "S79"; Title = "ORDER BY alias lookup is case-sensitive"; Edits = @(
        @{ File = "$core/Binding/Binder.cs"; Old = 'new Dictionary<string, List<BoundExpression>>(StringComparer.OrdinalIgnoreCase)'; New = 'new Dictionary<string, List<BoundExpression>>(StringComparer.Ordinal)' }
    ) },
    @{ Id = "S80"; Title = "Unqualified column lookup after JOIN is case-sensitive"; Edits = @(
        @{ File = "$core/Common/Schema.cs"; Old = '_columns[i].Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)'; New = '_columns[i].Name.EndsWith(suffix, StringComparison.Ordinal)' }
    ) },
    @{ Id = "S81"; Title = "Successful insert into an existing page does not mark it dirty"; Edits = @(
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_lastInsert.PageId = currentPageId;'; New = 'isDirty = false; _lastInsert.PageId = currentPageId;' }
    ) },
    @{ Id = "S82"; Title = "LimitOperator.Open does not reset its counters"; Edits = @(
        @{ File = "$core/Execution/LimitOperator.cs"; Old = '_child.Open();'; New = '_child.Open(); return;' }
    ) },
    @{ Id = "S83"; Title = "NestedLoopJoinOperator.Open does not reset its state"; Edits = @(
        @{ File = "$core/Execution/NestedLoopJoinOperator.cs"; Old = '_inner.Open();'; New = '_inner.Open(); return;' }
    ) },
    @{ Id = "S84"; Title = "SortOperator.Open keeps the previous sorted rows"; Edits = @(
        @{ File = "$core/Execution/SortOperator.cs"; Old = '_child.Open();'; New = '_child.Open(); return;' }
    ) },
    @{ Id = "S85"; Title = "IOException is wrapped into StorageException by the engine"; Edits = @(
        @{ File = "$core/Engine/DatabaseEngine.cs"; Old = 'return ExecuteStatement(Parser.Parse(sql));'; New = 'try { return ExecuteStatement(Parser.Parse(sql)); } catch (IOException ex) { throw new StorageException(ex.Message); }' }
    ) }
)

if ($Extra) {
    $loaded = @(Get-Content -Raw -Encoding UTF8 $Extra | ConvertFrom-Json)
    if ($ExtraOnly) { $sabotages = $loaded } else { $sabotages += $loaded }
}

$results = @()
try {
    foreach ($s in $sabotages) {
        if ($Only -and $s.Id -ne $Only) { continue }
        Write-Host "=== $($s.Id): $($s.Title)"

        $problem = $null
        foreach ($e in $s.Edits) {
            $path = Join-Path (Get-Location) $e.File
            $text = [System.IO.File]::ReadAllText($path)
            $count = ([regex]::Matches($text, [regex]::Escape($e.Old))).Count
            if ($count -ne 1) { $problem = "pattern found $count times in $($e.File)"; break }
            [System.IO.File]::WriteAllText($path, $text.Replace($e.Old, $e.New), (New-Object System.Text.UTF8Encoding($false)))
        }

        if ($problem) {
            $verdict = "NOT APPLIED"; $details = $problem
        } else {
            $out = dotnet test --nologo --blame-hang-timeout 90s 2>&1 | Out-String
            if ($out -match 'error CS\d+') {
                $verdict = "COMPILE ERROR"; $details = "sabotage does not compile (my mistake, ignore)"
            } elseif ($LASTEXITCODE -ne 0) {
                $names = @(
                    [regex]::Matches($out, '(?m)(?:\]\s+|^\s*Failed\s+)(.+?)\s+\[(?:FAIL|\d)') |
                        ForEach-Object { $_.Groups[1].Value.Trim() }
                )
                if (-not $names) {
                    $names = @(
                        [regex]::Matches($out, 'error TESTERROR:\s*\r?\n\s*([^\r\n(]+)') |
                            ForEach-Object { ($_.Groups[1].Value -replace '\s+', '').Trim() }
                    )
                }
                $names = $names | Select-Object -Unique -First 3
                $hasFailedSummary = $out -match 'Test summary:.*failed:\s*[1-9]\d*|Failed:\s*[1-9]\d*'
                if ($names -or $hasFailedSummary) {
                    $verdict = "CAUGHT"; $details = ($names -join "; ")
                } else {
                    $verdict = "UNCLEAR"; $details = "dotnet test failed but no failing test was reported (restore, host crash or hang?): check manually"
                }
            } else {
                $verdict = "SURVIVED"; $details = "all tests passed"
            }
        }

        git checkout -- . 2>&1 | Out-Null
        $results += [pscustomobject]@{ Id = $s.Id; Verdict = $verdict; Title = $s.Title; Details = $details }
        Write-Host "    -> $verdict"
    }
}
finally {
    git checkout -- . 2>&1 | Out-Null
}

$report = $results | Format-List Id, Verdict, Title, Details | Out-String
Write-Host $report
$report | Out-File -Encoding utf8 sabotage-results.txt