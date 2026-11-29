param([string]$ReportDir = "MiniSQL.Tests/StrykerOutput")

$report = Get-ChildItem -Path $ReportDir -Recurse -Filter "mutation-report.json" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

if (-not $report) {
    Write-Error "mutation-report.json not found under $ReportDir. Run 'dotnet stryker' in MiniSQL.Tests first."
    exit 1
}

$json = Get-Content -Path $report.FullName -Raw -Encoding UTF8 | ConvertFrom-Json

foreach ($file in $json.files.PSObject.Properties) {
    $lines = $file.Value.source -split "`r?`n"
    $survivors = $file.Value.mutants | Where-Object { $_.status -eq 'Survived' -or $_.status -eq 'NoCoverage' }

    foreach ($m in $survivors) {
        $line = $m.location.start.line
        $code = if ($line -le $lines.Count) { $lines[$line - 1].Trim() } else { '' }
        '{0}:{1} [{2}] {3} => {4}    | {5}' -f (Split-Path $file.Name -Leaf), $line, $m.status, $m.mutatorName, $m.replacement, $code
    }
}
