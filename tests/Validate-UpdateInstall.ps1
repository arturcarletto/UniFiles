# Integration test using TWO locally built, signed releases. No GitHub or documents needed.
param(
    [Parameter(Mandatory=$true)][string]$OldZip,
    [Parameter(Mandatory=$true)][string]$NewZip,
    [Parameter(Mandatory=$true)][string]$Manifest,
    [Parameter(Mandatory=$true)][string]$Signature
)
$ErrorActionPreference = 'Stop'
$OldZip = (Resolve-Path -LiteralPath $OldZip).Path
$NewZip = (Resolve-Path -LiteralPath $NewZip).Path
$Manifest = (Resolve-Path -LiteralPath $Manifest).Path
$Signature = (Resolve-Path -LiteralPath $Signature).Path
# OldZip must be the locally built and validated previous release, not an untrusted download.
$expectedOld = ((Get-Content -LiteralPath "$OldZip.sha256") -split '\s+')[0]
if ((Get-FileHash -LiteralPath $OldZip -Algorithm SHA256).Hash -ne $expectedOld) { throw 'ZIP anterior diverge do hash validado.' }
$root = Join-Path ([IO.Path]::GetTempPath()) ('UniFiles-update-test-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -Path $root -ItemType Directory)
$old = $null; $helper = $null; $success = $false
try {
    Expand-Archive -LiteralPath $OldZip -DestinationPath $root
    $target = Join-Path $root 'UniFiles.exe'
    $oldVersion = (Get-Item -LiteralPath $target).VersionInfo.ProductVersion
    $version = (Get-Content -Raw -LiteralPath $Manifest | ConvertFrom-Json).version
    if ([version]$version -le [version]$oldVersion) { throw 'Use duas versoes crescentes.' }
    $stage = Join-Path $root ('.unifiles-update-' + [guid]::NewGuid().ToString('N'))
    [void](New-Item -Path $stage -ItemType Directory)
    Set-Content -LiteralPath (Join-Path $stage 'unifiles-stage.marker') -Value 'UniFiles update staging v1'
    Copy-Item -LiteralPath $target -Destination (Join-Path $stage 'UniFiles.exe')
    Copy-Item -LiteralPath $NewZip -Destination (Join-Path $stage 'UniFiles-Windows.zip')
    Copy-Item -LiteralPath $Manifest -Destination (Join-Path $stage 'UniFiles-update.json')
    Copy-Item -LiteralPath $Signature -Destination (Join-Path $stage 'UniFiles-update.sig')
    Set-Content -LiteralPath (Join-Path $root 'unrelated.txt') -Value 'must remain unchanged'
    $before = (Get-FileHash -LiteralPath (Join-Path $root 'unrelated.txt')).Hash
    $old = Start-Process -FilePath $target -WorkingDirectory $root -PassThru
    if (-not $old.WaitForInputIdle(15000)) { throw 'Aplicativo anterior nao abriu.' }
    $ticks = $old.StartTime.ToUniversalTime().Ticks
    $helper = Start-Process -FilePath (Join-Path $stage 'UniFiles.exe') -WorkingDirectory $stage -ArgumentList @('--apply-update', "$($old.Id)", "$ticks") -PassThru
    if (-not $old.CloseMainWindow() -or -not $old.WaitForExit(15000)) { throw 'Aplicativo anterior nao fechou.' }
    if (-not $helper.WaitForExit(90000) -or $helper.ExitCode -ne 0) { throw 'Helper falhou ou excedeu o prazo. Confira a janela do teste.' }
    if ((Get-Item -LiteralPath $target).VersionInfo.ProductVersion -ne $version) { throw 'Versao instalada divergente.' }
    $newProcess = @(Get-Process -Name UniFiles -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $target } catch { $false } })
    if ($newProcess.Count -ne 1 -or -not $newProcess[0].MainWindowHandle) { throw 'Janela da nova versao nao localizada.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($NewZip)
    try {
        $stream = $zip.GetEntry('UniFiles.exe').Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
    if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw 'EXE instalado diverge do pacote novo.' }
    if ((Get-FileHash -LiteralPath (Join-Path $root 'unrelated.txt')).Hash -ne $before) { throw 'Arquivo alheio alterado.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    while ((Test-Path -LiteralPath $stage) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
    if (Test-Path -LiteralPath $stage) { throw 'Area de atualizacao nao foi limpa.' }
    [void]$newProcess[0].CloseMainWindow()
    [void]$newProcess[0].WaitForExit(15000)
    $success = $true
    Write-Host "PASS atualizacao real $oldVersion -> $version, janela reaberta, hash correto, arquivo alheio preservado e limpeza concluida."
} finally {
    if ($old -and -not $old.HasExited) { $old.Kill(); $old.WaitForExit() }
    if ($helper -and -not $helper.HasExited) { $helper.Kill(); $helper.WaitForExit() }
    if ($success) { Remove-Item -LiteralPath $root -Recurse -Force }
    else { Write-Warning "Teste nao concluido; pasta descartavel preservada em $root" }
}
