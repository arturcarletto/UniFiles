$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem

$operational = Join-Path $PSScriptRoot 'UniFiles-Windows.zip'
$digest = (Get-FileHash -LiteralPath $operational -Algorithm SHA256).Hash.ToLowerInvariant()
$sidecar = Join-Path $PSScriptRoot 'UniFiles-Windows.zip.sha256'
$report = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'test-results/Smoke-zip.txt')
if ((Get-Content -LiteralPath $sidecar) -ne "$digest  UniFiles-Windows.zip" -or
    "ZIP SHA-256 $digest" -notin $report -or -not ($report -match '^Total PASS [1-9]\d*$')) {
    throw 'O pacote operacional precisa de validação concluída e SHA-256 correspondente.'
}

$files = [ordered]@{}
foreach ($name in @('README.md', 'SBOM.cdx.json', 'ESTADO-DA-DISTRIBUICAO.txt', 'UniFiles-Windows.zip.sha256')) {
    $files[$name] = Join-Path $PSScriptRoot $name
}
foreach ($folder in @('docs', 'exemplos', 'licenses', 'test-results')) {
    foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $folder) -File | Sort-Object Name)) {
        $files["$folder/$($file.Name)"] = $file.FullName
    }
}

$output = Join-Path $PSScriptRoot 'UniFiles-Tecnico.zip'
$temp = Join-Path $PSScriptRoot ("UniFiles-Tecnico-{0:N}.tmp" -f [guid]::NewGuid())
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
    try {
        foreach ($name in $files.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $files[$name], $name)
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        if ($zip.Entries.Count -ne $files.Count) { throw 'Entradas técnicas inesperadas.' }
        foreach ($name in $files.Keys) {
            $stream = $zip.GetEntry($name).Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $files[$name] -Algorithm SHA256).Hash) { throw "Falha ao conferir $name." }
        }
    } finally { $zip.Dispose() }

    if ([IO.File]::Exists($output)) {
        $backup = "$temp.bak"
        [IO.File]::Replace($temp, $output, $backup)
        [IO.File]::Delete($backup)
    } else { [IO.File]::Move($temp, $output) }
    $hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  UniFiles-Tecnico.zip" | Set-Content -LiteralPath "$output.sha256" -Encoding ASCII
    Get-Item -LiteralPath $output | Select-Object FullName, Length
} finally { [IO.File]::Delete($temp) }
