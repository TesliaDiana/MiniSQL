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
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_hint.PageId = currentPageId;'; New = '/* sabotage: hint not updated */' }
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
        @{ File = "$core/Storage/TableHeap.cs"; Old = '_hint.PageId = newPageId;'; New = '/* hint not updated */' }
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
                $names = [regex]::Matches($out, '\]\s+(\S+) \[FAIL\]') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique -First 3
                $verdict = "CAUGHT"; $details = ($names -join "; ")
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