param(
    [string]$SmokeDirectory = (Join-Path $PSScriptRoot 'Smoke/bin/Release/net10.0-windows10.0.19041.0'),
    [string]$EvidenceDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'test-results')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$archive = Join-Path $root 'UniFiles-Windows.zip'
$expected = ((Get-Content -LiteralPath "$archive.sha256") -split '\s+')[0]
$sha = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($sha -ne $expected) { throw 'SHA-256 do arquivo ZIP divergente.' }
$evidence = (New-Item -Path $EvidenceDirectory -ItemType Directory -Force).FullName
$target = (New-Item -Path (Join-Path $evidence ("portable-" + [guid]::NewGuid().ToString("N"))) -ItemType Directory).FullName
$log = Join-Path $evidence 'Smoke-zip.txt'
$oldPath = $env:Path
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $expectedEntries = @('UniFiles.exe', 'LEIA-ME.txt') + @(Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File |
            ForEach-Object { "licenses/$($_.Name)" })
        if ($zip.Entries.Count -ne $expectedEntries.Count -or
            (Compare-Object ($expectedEntries | Sort-Object) ($zip.Entries.FullName | Sort-Object) -CaseSensitive)) {
            throw 'Conteúdo inesperado no ZIP operacional.'
        }
    } finally { $zip.Dispose() }
    Expand-Archive -LiteralPath $archive -DestinationPath $target
    $exe = Join-Path $target 'UniFiles.exe'
    $appHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $inventory = Get-Content -Raw -LiteralPath (Join-Path $root 'SBOM.cdx.json') | ConvertFrom-Json
    if ($inventory.metadata.component.hashes[0].content -ne $appHash) { throw 'Hash do executável difere do SBOM.' }
    $stream = [IO.File]::OpenRead($exe)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        $stream.Position = 0x3c
        $stream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Executável não é PE x64.' }
    } finally { $stream.Dispose() }

    $admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    $elevated = $admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $os = [Environment]::OSVersion.Version.ToString()
    @("ZIP SHA-256 $sha", "EXE SHA-256 $appHash", "PE x64 | Windows $os | administrador $elevated") |
        Set-Content -LiteralPath $log -Encoding UTF8
    $env:Path = [Environment]::SystemDirectory
    $startup = [Diagnostics.ProcessStartInfo]::new($exe, '--build-info')
    $startup.UseShellExecute = $false
    $startup.CreateNoWindow = $true
    $startup.RedirectStandardOutput = $true
    $probe = [Diagnostics.Process]::Start($startup)
    try {
        if (-not $probe.WaitForExit(15000)) { $probe.Kill(); throw 'O executável extraído não iniciou.' }
        $runtime = $probe.StandardOutput.ReadToEnd().Trim()
        if ($probe.ExitCode -ne 0 -or $runtime -ne ($inventory.metadata.properties |
            Where-Object name -EQ 'unifiles:runtime').value) { throw 'Runtime em execução difere do SBOM.' }
        "EXE extraído executado diretamente com PATH restrito a System32 | runtime $runtime" |
            Add-Content -LiteralPath $log -Encoding UTF8
    } finally { $probe.Dispose() }

    Get-ChildItem -LiteralPath $SmokeDirectory |
        Where-Object Name -NE 'UniFiles.exe' |
        Copy-Item -Destination $target -Recurse
    $env:UNIFILES_V04_ARTIFACTS = $null
    $env:UNIFILES_V05_ARTIFACTS = $evidence
    & (Join-Path $target 'Smoke.exe') | Tee-Object -FilePath (Join-Path $target 'smoke-out.txt')
    $code = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $target 'smoke-out.txt') | Add-Content -LiteralPath $log -Encoding UTF8
    if ($code -ne 0) { throw "Teste do ZIP falhou ($code)." }
    if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $appHash) { throw 'Executável alterado no teste.' }
    $passes = @(Select-String -LiteralPath $log -Pattern '^PASS ').Count
    'Conteúdo do ZIP conferido: UniFiles.exe, LEIA-ME.txt e licenses/.' | Add-Content -LiteralPath $log -Encoding UTF8
    "Total PASS $passes" | Add-Content -LiteralPath $log -Encoding UTF8
    Get-Content -LiteralPath $log -Tail 3
} finally {
    $env:Path = $oldPath
    $resolved = (Resolve-Path -LiteralPath $target).Path
    if ($resolved.StartsWith("$evidence\", [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolved) -match '^portable-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
