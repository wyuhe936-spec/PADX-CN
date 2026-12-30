# Run under PowerShell 7 on the release account. The private key stays in Windows CNG.
param([string]$Folder = "$PSScriptRoot/artifacts", [string]$Notes = '')
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content "$PSScriptRoot/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$package = Get-Item -LiteralPath "$Folder/PADX-CN-Setup-v$version-win-x64.exe"
if ($package.VersionInfo.ProductVersion.Trim() -ne $version -or $Notes.Length -gt 16000) { throw 'Invalid release version or notes' }
$key = [Security.Cryptography.CngKey]::Open('PADX-CN-Update-v1')
$signer = [Security.Cryptography.ECDsaCng]::new($key)
try {
    $pub = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
    if (!(Get-Content "$PSScriptRoot/src/Paddock.Core/Services/UpdateManifest.cs" -Raw).Contains($pub)) { throw 'Wrong signing key' }
    $data = @{ Version=$version; Notes=$Notes; Size=$package.Length; Sha256=(Get-FileHash -LiteralPath $package.FullName).Hash }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($data | ConvertTo-Json -Compress))
    $signature = $signer.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256)
    @{ payload=[Convert]::ToBase64String($bytes); signature=[Convert]::ToBase64String($signature) } |
        ConvertTo-Json -Compress | Set-Content -Encoding utf8NoBOM "$Folder/update.json"
} finally { $signer.Dispose(); $key.Dispose() }
