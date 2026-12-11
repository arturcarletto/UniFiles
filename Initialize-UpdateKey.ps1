# Run once on the authorized Windows publisher workstation, not on user PCs.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$directory = Join-Path $env:LOCALAPPDATA 'UniFilesPublisher'
$private = Join-Path $directory 'release-key.dpapi'
$public = Join-Path $PSScriptRoot 'src\UniFiles\UpdatePublicKey.xml'
$utf8 = [Text.UTF8Encoding]::new($false)
[void](New-Item -ItemType Directory -Force -Path $directory)
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(3072, [Security.Cryptography.CspParameters]::new(24))
$rsa.PersistKeyInCsp = $false
try {
    if (Test-Path -LiteralPath $private -PathType Leaf) {
        $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($private), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try { $rsa.FromXmlString($utf8.GetString($raw)) } finally { [Array]::Clear($raw,0,$raw.Length) }
    } else {
        if (Test-Path -LiteralPath $public) { throw 'Chave publica existente sem chave privada local. Nao gere outra chave: recupere a chave original com a TI.' }
        $raw = $utf8.GetBytes($rsa.ToXmlString($true))
        try {
            $protected = [Security.Cryptography.ProtectedData]::Protect($raw, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
            $file = [IO.File]::Open($private, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $file.Write($protected,0,$protected.Length) } finally { $file.Dispose() }
        } finally { [Array]::Clear($raw,0,$raw.Length) }
    }
    if ($rsa.KeySize -ne 3072) { throw 'Chave RSA incompativel.' }
    $xml = $rsa.ToXmlString($false)
    if (Test-Path -LiteralPath $public) {
        if ([IO.File]::ReadAllText($public) -cne $xml) { throw 'A chave privada local nao corresponde a chave publica existente. Nao substitua a chave.' }
    } else { [IO.File]::WriteAllText($public, $xml, $utf8) }
    Write-Host 'Chave publica de atualizacao pronta. A chave privada esta protegida por DPAPI e permanece fora do repositorio.' -ForegroundColor Green
    Write-Host 'Preserve a conta e o perfil Windows do publicador; estabeleca recuperacao institucional antes de distribuir.'
    Get-FileHash -LiteralPath $public -Algorithm SHA256
} finally { $rsa.Dispose() }
