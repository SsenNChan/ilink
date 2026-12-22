#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# The project version is a floor. CI runs never reserve a version number.
$version = [version]([xml](Get-Content App/PokeDesk.csproj -Raw)).Project.PropertyGroup.Version
$latest = git tag --merged HEAD --list 'v*' |
    Where-Object { $_ -cmatch '^v\d+\.\d+\.\d+$' } |
    ForEach-Object { [version]$_.Substring(1) } |
    Sort-Object -Descending | Select-Object -First 1

$changed = $true
if ($latest) {
    # Compare the whole release range, including changes from earlier failed builds.
    $files = git diff --name-only "v$latest" HEAD -- App Client Installer Directory.Build.props global.json
    $changed = [bool]$files
    if ($version -le $latest) {
        $version = $latest
        if ($changed) {
            $version = [version]::new($latest.Major, $latest.Minor, $latest.Build + 1)
        }
    }
}
if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -lt 0 -or $version.Build -gt 65535) {
    throw "Invalid MSI version $version"
}
"version=$version"
"changed=$($changed.ToString().ToLowerInvariant())"
