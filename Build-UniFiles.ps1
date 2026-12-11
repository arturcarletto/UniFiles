# Execute only on the Windows development workstation. End users only receive the operational ZIP.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not [Environment]::Is64BitOperatingSystem -or $env:OS -ne 'Windows_NT') {
        throw 'Esta build exige Windows x64.'
    }
    if (-not (Test-Path -LiteralPath '.\src\UniFiles\UpdatePublicKey.xml' -PathType Leaf)) {
        throw 'Execute .\Initialize-UpdateKey.ps1 uma vez na estacao publicadora antes da build.'
    }
    $key = [xml](Get-Content -Raw -LiteralPath '.\src\UniFiles\UpdatePublicKey.xml')
    if ($key.DocumentElement.Name -ne 'RSAKeyValue' -or $key.DocumentElement.ChildNodes.Count -ne 2 -or
        -not $key.RSAKeyValue.Modulus -or -not $key.RSAKeyValue.Exponent) { throw 'O recurso deve conter somente a chave publica RSA.' }
    $version = '10.0.16'
    $feed = (Resolve-Path -LiteralPath '.\nuget-offline').Path
    $packages = @('microsoft.netcore.app.runtime.win-x64',
                  'microsoft.windowsdesktop.app.runtime.win-x64',
                  'microsoft.aspnetcore.app.runtime.win-x64',
                  'microsoft.net.illink.tasks')
    foreach ($id in $packages) {
        $file = Join-Path $feed "$id.$version.nupkg"
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Pacote NuGet oficial ausente: $file"
        }
    }
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'app\.dotnet-build-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:NUGET_PACKAGES = Join-Path $PSScriptRoot 'app\.nuget-build'
    $env:RestoreSources = "$feed;$env:USERPROFILE\.nuget\packages"
    $env:UNIFILES_RUNTIME_VERSION = $version
    $env:UNIFILES_QPDF_BENCHMARK = $null
    $env:UNIFILES_V04_BASELINE = $null

    Write-Host '1/4 Compilando os testes...' -ForegroundColor Cyan
    dotnet build .\tests\Smoke\Smoke.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar os testes.' }

    Write-Host '2/4 Publicando o executavel portatil...' -ForegroundColor Cyan
    & .\package.ps1

    # Keep old package-specific evidence separate; don't mistake it for the current validation.
    $evidence = (New-Item -Path .\test-results -ItemType Directory -Force).FullName
    $previous = @('Smoke-zip.txt','Interface-Reducao.txt','Apresentacao.txt') |
        ForEach-Object { Join-Path $evidence $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    if ($previous) {
        $history = (New-Item -Path (Join-Path $evidence ('historico-' + [guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
        foreach ($file in $previous) { Move-Item -LiteralPath $file -Destination $history }
    }
    Write-Host '3/4 Validando o ZIP e a interface (use uma sessao Windows interativa)...' -ForegroundColor Cyan
    & .\tests\Validate-Portable.ps1
    & powershell.exe -NoProfile -File .\tests\Validate-ReductionUi.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Falha na validacao da interface.' }

    $archive = Join-Path $PSScriptRoot 'UniFiles-Windows.zip'
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    foreach ($log in @('Smoke-zip.txt','Interface-Reducao.txt','Apresentacao.txt')) {
        if ("ZIP SHA-256 $hash" -notin (Get-Content -LiteralPath (Join-Path $evidence $log))) {
            throw "Relatorio $log nao corresponde ao ZIP atual."
        }
    }
    Write-Host '4/4 Gerando o pacote tecnico...' -ForegroundColor Cyan
    & .\package-technical.ps1
    Write-Host 'Build e testes locais concluidos. Homologacao institucional ainda necessaria.' -ForegroundColor Green
    Get-Item -LiteralPath $archive,(Join-Path $PSScriptRoot 'UniFiles-Tecnico.zip') | Select-Object FullName,Length
} finally {
    Pop-Location
}
