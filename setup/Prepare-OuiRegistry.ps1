param(
    [Parameter(Mandatory = $true)]
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
$sourceUri = 'https://standards-oui.ieee.org/oui/oui.csv'
$expectedColumns = @('Registry', 'Assignment', 'Organization Name', 'Organization Address')
$resolvedOutput = [System.IO.Path]::GetFullPath($OutputPath)
$outputDirectory = [System.IO.Path]::GetDirectoryName($resolvedOutput)
$temporaryPath = "$resolvedOutput.download"

[System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
try {
    & curl.exe --fail --location --retry 3 --retry-all-errors --connect-timeout 30 `
        --user-agent 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) CiscoTopology-Release' `
        --header 'Accept: text/csv,application/octet-stream;q=0.9,*/*;q=0.8' `
        --output $temporaryPath $sourceUri
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to download the IEEE OUI registry from $sourceUri (curl exit code $LASTEXITCODE)."
    }
    $download = Get-Item -LiteralPath $temporaryPath
    if ($download.Length -lt 1000000) {
        throw "The downloaded IEEE OUI registry is unexpectedly small: $($download.Length) bytes."
    }

    $header = Get-Content -LiteralPath $temporaryPath -TotalCount 1
    $headerColumns = @($header -split ',' | ForEach-Object { $_.Trim().Trim('"') })
    foreach ($column in $expectedColumns) {
        if ($headerColumns -notcontains $column) {
            throw "The IEEE OUI registry is missing the expected '$column' column."
        }
    }

    $rows = @(Import-Csv -LiteralPath $temporaryPath)
    if ($rows.Count -lt 1000) {
        throw "The IEEE OUI registry contains too few records: $($rows.Count)."
    }
    $validRows = @($rows | Where-Object {
        $_.Registry -eq 'MA-L' -and $_.Assignment -match '^[0-9A-Fa-f]{6}$' -and
        -not [string]::IsNullOrWhiteSpace($_.'Organization Name')
    })
    if ($validRows.Count -lt 1000) {
        throw "The IEEE OUI registry does not contain enough valid MA-L assignments."
    }

    Move-Item -LiteralPath $temporaryPath -Destination $resolvedOutput -Force
    $stream = [System.IO.File]::OpenRead($resolvedOutput)
    try {
        $sha256 = [System.Security.Cryptography.SHA256]::Create()
        try { $hash = ([BitConverter]::ToString($sha256.ComputeHash($stream))).Replace('-', '') }
        finally { $sha256.Dispose() }
    }
    finally { $stream.Dispose() }
    Write-Host "Validated IEEE OUI registry: $($rows.Count) records, $($download.Length) bytes, SHA-256 $hash"
}
finally {
    if (Test-Path -LiteralPath $temporaryPath) {
        Remove-Item -LiteralPath $temporaryPath -Force
    }
}
