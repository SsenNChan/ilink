#requires -Version 7.0
param(
    [string]$Publish = (Join-Path $PSScriptRoot '..\publish'),
    [string]$Tools = (Join-Path $PSScriptRoot '..\obj\installer-tools'),
    [string]$Output = (Join-Path $PSScriptRoot '..\publish\iLink-x64.msi')
)
$ErrorActionPreference = 'Stop'
$wix = Join-Path $Tools 'wix.exe'
if (!(Test-Path -LiteralPath $wix)) {
    dotnet tool install wix --version 5.0.2 --tool-path $Tools
    if ($LASTEXITCODE) { throw 'WiX 安装失败' }
}
$exe = Get-Item -LiteralPath (Join-Path $Publish 'iLink.exe')
$version = [version]$exe.VersionInfo.FileVersion
$web = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\App\Web')).Path
& $wix build (Join-Path $PSScriptRoot 'iLink.wxs') -arch x64 -d "Version=$($version.ToString(3))" -d "Web=$web" -d "Publish=$($exe.DirectoryName)" -pdbtype none -o $Output
if ($LASTEXITCODE) { throw 'MSI 构建失败' }
Get-Item -LiteralPath $Output | Select-Object FullName,Length
