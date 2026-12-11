# Prepare signed assets locally by default; -Publish uploads them using the developer's gh login.
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security,System.IO.Compression,System.IO.Compression.FileSystem
Push-Location $PSScriptRoot
try {
    $repo = 'arturcarletto/UniFiles'
    $project = [xml](Get-Content -Raw -LiteralPath 'src/UniFiles/UniFiles.csproj')
    $version = [string](@($project.Project.PropertyGroup.Version | Where-Object { $_ })[0])
    if ($version -notmatch '^(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})$') { throw 'Versao invalida.' }
    $tag = "v$version"
    $archive = (Resolve-Path -LiteralPath 'UniFiles-Windows.zip').Path
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ((Get-Content -LiteralPath "$archive.sha256") -ne "$hash  UniFiles-Windows.zip") { throw 'SHA-256 divergente.' }
    foreach ($log in @('Smoke-zip.txt','Interface-Reducao.txt','Apresentacao.txt')) {
        if ("ZIP SHA-256 $hash" -notin (Get-Content -LiteralPath (Join-Path 'test-results' $log))) { throw "Validacao ausente ou divergente: $log" }
    }
    if (-not (Get-Content -LiteralPath 'test-results/Smoke-zip.txt' | Where-Object { $_ -match '^Total PASS [1-9]\d*$' })) { throw 'Suite nao concluida.' }
    $public = (Resolve-Path -LiteralPath 'src/UniFiles/UpdatePublicKey.xml').Path
    $keyId = (Get-FileHash -LiteralPath $public -Algorithm SHA256).Hash
    $private = Join-Path $env:LOCALAPPDATA 'UniFilesPublisher\release-key.dpapi'
    $utf8 = [Text.UTF8Encoding]::new($false)
    $rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(3072, [Security.Cryptography.CspParameters]::new(24))
    $rsa.PersistKeyInCsp = $false
    $scratch = Join-Path ([IO.Path]::GetTempPath()) ('UniFiles-sign-' + [guid]::NewGuid().ToString('N'))
    [void](New-Item -Path $scratch -ItemType Directory)
    try {
        $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($private), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try { $rsa.FromXmlString($utf8.GetString($raw)) } finally { [Array]::Clear($raw,0,$raw.Length) }
        if ($rsa.KeySize -ne 3072 -or $rsa.ToXmlString($false) -cne [IO.File]::ReadAllText($public)) { throw 'Chave de assinatura divergente.' }
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        $exe = Join-Path $scratch 'UniFiles.exe'
        try {
            $entry = $zip.GetEntry('UniFiles.exe')
            if (-not $entry) { throw 'Executavel ausente.' }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $exe)
        } finally { $zip.Dispose() }
        if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne $version) { throw 'Versao do ZIP divergente do projeto.' }
        $inventory = Get-Content -Raw -LiteralPath 'SBOM.cdx.json' | ConvertFrom-Json
        if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $inventory.metadata.component.hashes[0].content) { throw 'Executavel difere do SBOM.' }
        $start = [Diagnostics.ProcessStartInfo]::new($exe, '--update-key-id')
        $start.UseShellExecute = $false; $start.RedirectStandardOutput = $true; $start.CreateNoWindow = $true
        $probe = [Diagnostics.Process]::Start($start)
        try {
            if (-not $probe.WaitForExit(30000)) { $probe.Kill(); throw 'Falha ao validar chave incorporada.' }
            if ($probe.ExitCode -ne 0 -or $probe.StandardOutput.ReadToEnd().Trim() -ne $keyId) { throw 'Chave incorporada divergente. Recompile antes de assinar.' }
        } finally { $probe.Dispose() }
        $length = (Get-Item -LiteralPath $archive).Length
        if ($length -gt 268435456) { throw 'Pacote excede limite do atualizador.' }
        $manifest = [ordered]@{schema=1;repository=$repo;asset='UniFiles-Windows.zip';version=$version;length=$length;sha256=$hash}
        $bytes = $utf8.GetBytes(($manifest | ConvertTo-Json -Compress))
        $signature = $rsa.SignData($bytes, [Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'))
        if (-not $rsa.VerifyData($bytes, [Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'), $signature)) { throw 'Falha na verificacao da assinatura.' }
        [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'UniFiles-update.json'), $bytes)
        [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'UniFiles-update.sig'), $signature)
    } finally { $rsa.Dispose(); Remove-Item -LiteralPath $scratch -Recurse -Force }
    Write-Host "Assets assinados para ${tag}: UniFiles-Windows.zip, UniFiles-update.json, UniFiles-update.sig" -ForegroundColor Green
    if ($Publish) {
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'Instale GitHub CLI na maquina de desenvolvimento ou publique os tres assets manualmente.' }
        $visibility = & gh repo view $repo --json visibility --jq '.visibility'
        if ($LASTEXITCODE -ne 0 -or $visibility -ne 'PUBLIC') { throw 'O repositorio precisa ser publico e aprovado para downloads anonimos. Nenhuma release foi publicada.' }
        & gh release create $tag 'UniFiles-Windows.zip' 'UniFiles-update.json' 'UniFiles-update.sig' 'UniFiles-Windows.zip.sha256' --repo $repo --verify-tag --title "UniFiles $version" --notes 'Atualizacao do UniFiles. Processamento documental local.' --latest
        if ($LASTEXITCODE -ne 0) { throw 'Publicacao GitHub falhou. Nao substitua assets de uma release existente.' }
    }
} finally { Pop-Location }
