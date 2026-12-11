# Запуск з кореня репозиторію:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run-sabotages.ps1
# Один саботаж:  ... -File scripts/run-sabotages.ps1 -Only S03
param([string]$Only = "")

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
    ) }
)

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