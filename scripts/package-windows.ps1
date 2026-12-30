# Requires PowerShell 7, .NET 10 SDK and WiX 5 (dotnet tool install wix --version 5.0.2).
param([string]$Wix = 'wix')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $version = ([xml](Get-Content EveMultiPreview.csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    $out = "bin/packages/$version"
    $name = "EVE.MultiPreview-$version-win-x64"
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    dotnet publish EveMultiPreview.csproj -c Release -r win-x64 --self-contained true -p:BaseOutputPath=bin/Packaging/ -o bin/Packaging/publish
    if ($LASTEXITCODE) { throw 'Publish failed' }
    Copy-Item -LiteralPath 'bin/Packaging/publish/EVE MultiPreview.exe' -Destination "$out/$name.exe"
    Copy-Item -LiteralPath LICENSE -Destination "$out/LICENSE.txt"
    & $Wix build scripts/windows-installer.wxs -arch x64 -d "Version=$version" -d "AppFile=$out/$name.exe" -pdbtype none -o "$out/$name.msi"
    if ($LASTEXITCODE) { throw 'Installer build failed' }
    Get-FileHash -Algorithm SHA256 -LiteralPath "$out/$name.exe","$out/$name.msi" |
        ForEach-Object { "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)" } |
        Set-Content -Encoding ascii -LiteralPath "$out/SHA256SUMS.txt"
    Get-ChildItem $out
} finally {
    Pop-Location
}
