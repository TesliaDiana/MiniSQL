# Друкує рядки коду, до яких не дійшов жоден тест, за файлами.
# Спершу зробіть покриття:
#   dotnet test MiniSQL.Tests --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults
$file = Get-ChildItem TestResults -Recurse -Filter coverage.cobertura.xml |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $file) { Write-Host "coverage.cobertura.xml not found under TestResults"; exit 1 }

[xml]$xml = Get-Content $file.FullName
$lines = foreach ($class in $xml.coverage.packages.package.classes.class) {
    $zero = @($class.lines.line | Where-Object { $_.hits -eq '0' })
    if ($zero.Count -gt 0) {
        '{0}: {1}' -f $class.filename, (($zero | ForEach-Object { [int]$_.number } | Sort-Object) -join ',')
    }
}
$lines | Sort-Object -Unique
