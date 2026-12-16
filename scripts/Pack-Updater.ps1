param(
    [Parameter(Mandatory)][string]$Tag,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Release.Common.ps1')
$version = Get-ReleaseVersion $Tag
if (-not (Test-Path -LiteralPath (Join-Path $PublishDirectory 'WindowGather.WinUI.exe') -PathType Leaf)) {
    throw 'Updater packaging requires the verified application executable.'
}
# The installer root must not own the existing WindowGather recovery/settings directory.
& dotnet vpk pack --packId WindowGather.Desktop --packTitle 'Window Gather' --packVersion $version.Version `
    --packDir $PublishDirectory --mainExe WindowGather.WinUI.exe --runtime $Runtime --channel $Runtime `
    --noPortable --outputDir $OutputDirectory --yes
if ($LASTEXITCODE -ne 0) { throw "Velopack packaging failed with exit code $LASTEXITCODE." }
