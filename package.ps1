param([switch]$SkipPublish, [switch]$ValidationBuild, [string]$PublishedDirectory)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$projectFile = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'src/UniFiles/UniFiles.csproj'))
if (-not $PublishedDirectory) {
    $version = [version](@($projectFile.Project.PropertyGroup.Version | Where-Object { $_ })[0])
    $PublishedDirectory = Join-Path $PSScriptRoot ("app/" + $version.ToString())
}
$PublishedDirectory = [IO.Path]::GetFullPath($PublishedDirectory)
if (-not $SkipPublish) {
    $previousPublishDirectory = $env:UNIFILES_PUBLISH_DIR
    try {
        $env:UNIFILES_PUBLISH_DIR = $PublishedDirectory
        & (Join-Path $PSScriptRoot 'publish.cmd')
        if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar o UniFiles.' }
    } finally { $env:UNIFILES_PUBLISH_DIR = $previousPublishDirectory }
}

$app = Join-Path $PublishedDirectory 'UniFiles.exe'
$depsFile = Join-Path $PSScriptRoot 'src/UniFiles/bin/Release/net10.0-windows10.0.19041.0/win-x64/UniFiles.deps.json'
$deps = Get-Content -Raw -LiteralPath $depsFile | ConvertFrom-Json
$names = @($deps.libraries.PSObject.Properties.Name)
$core = @($names -like 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/*')
$desktop = @($names -like 'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/*')
$project = @($names -like 'UniFiles/*')
if ($core.Length -ne 1 -or $desktop.Length -ne 1 -or $project.Length -ne 1) {
    throw 'Metadados incompletos do build autossuficiente x64.'
}
$runtime = [version]($core[0].Split('/')[1])
if ($desktop[0].Split('/')[1] -ne $runtime.ToString()) { throw 'Versões de runtime divergentes.' }
$product = (Get-Item -LiteralPath $app).VersionInfo.ProductVersion
if ($product -ne $project[0].Split('/')[1]) { throw 'O executável e os metadados são de versões diferentes.' }
$minimum = [version]'10.0.16'
if ($runtime -lt $minimum -and -not $ValidationBuild) {
    throw "Runtime $runtime abaixo do mínimo $minimum. Use a versão corrigida para a distribuição institucional."
}
$startup = [Diagnostics.ProcessStartInfo]::new($app, '--build-info')
$startup.UseShellExecute = $false
$startup.CreateNoWindow = $true
$startup.RedirectStandardOutput = $true
$probe = [Diagnostics.Process]::Start($startup)
try {
    if (-not $probe.WaitForExit(15000)) { $probe.Kill(); throw 'O executável não informou o runtime.' }
    $embedded = $probe.StandardOutput.ReadToEnd().Trim()
    if ($probe.ExitCode -ne 0 -or $embedded -ne $runtime.ToString()) {
        throw "O runtime do executável ($embedded) diverge dos metadados ($runtime)."
    }
} finally { $probe.Dispose() }

$license = @{
    'PdfPig' = @{ id = 'Apache-2.0' }
    'PDFsharp' = @{ id = 'MIT' }
    'Microsoft.Extensions.DependencyInjection.Abstractions' = @{ id = 'MIT' }
    'Microsoft.Extensions.Logging.Abstractions' = @{ id = 'MIT' }
    'Microsoft.NETCore.App.Runtime.win-x64' = @{ id = 'MIT' }
    'Microsoft.WindowsDesktop.App.Runtime.win-x64' = @{ id = 'MIT' }
    'Microsoft.Windows.SDK.NET.Ref' = @{ name = 'Termos do Microsoft Windows SDK e avisos de CsWinRT' }
}
$components = foreach ($entry in $names | Where-Object { $_ -ne $project[0] }) {
    $name, $version = ($entry -replace '^runtimepack\.', '').Split('/')
    if (-not $license.ContainsKey($name)) { throw "Componente sem licença inventariada no pacote ($name)." }
    $package = $deps.libraries.PSObject.Properties[$entry].Value
    $component = [ordered]@{
        type = 'library'
        'bom-ref' = $entry
        name = $name
        version = $version
        purl = "pkg:nuget/$name@$version"
        licenses = @(@{ license = $license[$name] })
    }
    if ($package.sha512 -match '^sha512-(.+)$') {
        $digest = [BitConverter]::ToString([Convert]::FromBase64String($Matches[1])).Replace('-', '')
        $component.hashes = @(@{ alg = 'SHA-512'; content = $digest })
    }
    $component
}
$graph = $deps.targets.PSObject.Properties[$deps.runtimeTarget.name].Value
$dependencies = foreach ($entry in $names) {
    $edges = @()
    $node = $graph.PSObject.Properties[$entry]
    if ($node -and $node.Value.dependencies) {
        $edges = @($node.Value.dependencies.PSObject.Properties | ForEach-Object { "$($_.Name)/$($_.Value)" } |
            Where-Object { $_ -in $names })
    }
    if ($entry -eq $project[0]) { $edges = @($components | ForEach-Object { $_['bom-ref'] }) }
    @{ ref = $entry; dependsOn = $edges }
}
$sbom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.5'
    serialNumber = "urn:uuid:$([guid]::NewGuid())"
    version = 1
    metadata = @{
        timestamp = [DateTime]::UtcNow.ToString('o')
        component = @{
            type = 'application'; name = 'UniFiles'; version = $product; 'bom-ref' = $project[0]
            hashes = @(@{ alg = 'SHA-256'; content = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash })
        }
        properties = @(
            @{ name = 'unifiles:runtime'; value = $runtime.ToString() },
            @{ name = 'unifiles:platform'; value = 'Windows x64 (Windows.Data.Pdf, GDI+, WinForms)' },
            @{ name = 'unifiles:word'; value = 'Conversao DOCX desabilitada na distribuicao portatil' }
        )
    }
    components = @($components)
    dependencies = @($dependencies)
}
$sbomFile = Join-Path $PSScriptRoot 'SBOM.cdx.json'
$sbom | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $sbomFile -Encoding UTF8
$releaseFile = Join-Path $PSScriptRoot 'ESTADO-DA-DISTRIBUICAO.txt'
$state = if ($ValidationBuild) {
    'VALIDACAO SINTETICA. Uso institucional bloqueado. Consulte o relatorio de seguranca e o checklist.'
} else {
    'Build tecnico. A liberacao para uso institucional depende da homologacao da Univille.'
}
@("UniFiles $product | Windows x64 | .NET $runtime", $state) | Set-Content -LiteralPath $releaseFile -Encoding UTF8

$files = [ordered]@{
    'UniFiles.exe' = $app
    'LEIA-ME.txt' = Join-Path $PSScriptRoot 'LEIA-ME.txt'
}
foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'licenses') -File | Sort-Object Name)) {
    $files["licenses/$($file.Name)"] = $file.FullName
}

$output = Join-Path $PSScriptRoot 'UniFiles-Windows.zip'
$temp = Join-Path $PSScriptRoot ("UniFiles-{0:N}.tmp" -f [guid]::NewGuid())
try {
    $zip = [IO.Compression.ZipFile]::Open($temp,'Create')
    try {
        foreach ($name in $files.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$name],$name)
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        if ($zip.Entries.Count -ne $files.Count) { throw 'Entradas inesperadas no ZIP.' }
        foreach ($name in $files.Keys) {
            $stream = $zip.GetEntry($name).Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $files[$name] -Algorithm SHA256).Hash) { throw "Falha ao conferir $name." }
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($output)) {
        $backup = "$temp.bak"
        [IO.File]::Replace($temp,$output,$backup)
        [IO.File]::Delete($backup)
    }
    else { [IO.File]::Move($temp,$output) }
    $hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  UniFiles-Windows.zip" | Set-Content -LiteralPath "$output.sha256" -Encoding ASCII
    Get-Item -LiteralPath $output | Select-Object FullName,Length
} finally { [IO.File]::Delete($temp) }


