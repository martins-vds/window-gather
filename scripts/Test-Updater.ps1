$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$temporary = Join-Path $root ('artifacts\updater-contract-' + [guid]::NewGuid().ToString('N'))
$global:WindowGatherUpdaterCalls = [Collections.Generic.List[object]]::new()
$global:WindowGatherUpdaterExit = 0
New-Item -ItemType Directory -Path $temporary | Out-Null
'Synthetic, never executed.' | Set-Content -LiteralPath (Join-Path $temporary 'WindowGather.WinUI.exe')
function dotnet {
    $global:WindowGatherUpdaterCalls.Add(@($args))
    $global:LASTEXITCODE = $global:WindowGatherUpdaterExit
}
try {
    foreach ($runtime in @('win-x64', 'win-arm64')) {
        $global:WindowGatherUpdaterCalls.Clear()
        & (Join-Path $PSScriptRoot 'Pack-Updater.ps1') -Tag v3.4.5 -Runtime $runtime `
            -PublishDirectory $temporary -OutputDirectory (Join-Path $temporary $runtime)
        $calls = $global:WindowGatherUpdaterCalls
        if ($calls.Count -ne 1 -or $calls[0][0] -ne 'vpk' -or $calls[0][1] -ne 'pack') {
            throw 'Updater packaging must use the pinned local Velopack CLI.'
        }
        $call = $calls[0]
        foreach ($pair in @(@('--packId', 'WindowGather.Desktop'), @('--packVersion', '3.4.5'),
            @('--mainExe', 'WindowGather.WinUI.exe'), @('--runtime', $runtime), @('--channel', $runtime))) {
            $index = [Array]::IndexOf($call, $pair[0])
            if ($index -lt 0 -or $call[$index + 1] -cne $pair[1]) { throw "Incorrect updater argument: $($pair[0])" }
        }
        if ($call -notcontains '--noPortable' -or $call -contains '--skipVeloAppCheck') {
            throw 'Keep standalone portable archives and require the Velopack startup hook check.'
        }
    }
    $global:WindowGatherUpdaterExit = 1
    $failed = $false
    try {
        & (Join-Path $PSScriptRoot 'Pack-Updater.ps1') -Tag v3.4.5 -Runtime win-x64 `
            -PublishDirectory $temporary -OutputDirectory (Join-Path $temporary 'failure')
    }
    catch { $failed = $true }
    if (-not $failed) { throw 'A failed Velopack command must fail packaging.' }
    . (Join-Path $PSScriptRoot 'Release.Common.ps1')
    foreach ($runtime in @('win-x64', 'win-arm64')) {
        $directory = Join-Path $temporary $runtime
        $payload = Join-Path $directory 'payload'
        $app = Join-Path $payload 'lib\app'
        New-Item -ItemType Directory -Path $app -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $temporary 'WindowGather.WinUI.exe') -Destination $app
        $manifest = "<package><metadata><id>WindowGather.Desktop</id><version>3.4.5</version><channel>$runtime</channel><rid>$runtime</rid><mainExe>WindowGather.WinUI.exe</mainExe></metadata></package>"
        $manifest | Set-Content -LiteralPath (Join-Path $payload 'WindowGather.Desktop.nuspec')
        $manifest | Set-Content -LiteralPath (Join-Path $app 'sq.version')
        $packageName = "WindowGather.Desktop-3.4.5-$runtime-full.nupkg"
        $package = Join-Path $directory $packageName
        New-ReleaseZip $payload $package ([DateTimeOffset]'2026-01-01T00:00:00Z')
        'Synthetic installer, never executed.' |
            Set-Content -LiteralPath (Join-Path $directory "WindowGather.Desktop-$runtime-Setup.exe")
        $feed = @{ Assets = @(@{
            PackageId = 'WindowGather.Desktop'; Version = '3.4.5'; Type = 'Full'; FileName = $packageName
            SHA256 = Get-ReleaseHash $package; Size = (Get-Item -LiteralPath $package).Length
        }) }
        $feedPath = Join-Path $directory "releases.$runtime.json"
        $feed | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $feedPath
        $hash = Get-ReleaseHash (Join-Path $temporary 'WindowGather.WinUI.exe')
        $assets = @(Assert-UpdaterAssets $directory (Get-ReleaseVersion v3.4.5) $runtime $hash)
        if ($assets.Count -ne 3) { throw 'Updater publication requires exactly installer, full package and architecture feed.' }
        foreach ($reject in @(
            { Assert-UpdaterAssets $directory (Get-ReleaseVersion v3.4.5) $runtime ('0' * 64) },
            { Assert-UpdaterAssets $directory (Get-ReleaseVersion v3.4.6) $runtime $hash }
        )) {
            $failed = $false
            try { & $reject | Out-Null } catch { $failed = $true }
            if (-not $failed) { throw 'Updater publication accepted different executable bytes or release identity.' }
        }
        $feed.Assets[0].SHA256 = '0' * 64
        $feed | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $feedPath
        $failed = $false
        try { Assert-UpdaterAssets $directory (Get-ReleaseVersion v3.4.5) $runtime $hash | Out-Null }
        catch { $failed = $true }
        if (-not $failed) { throw 'Updater publication accepted a corrupt package checksum.' }
    }
    Write-Output 'PASS updater packaging architecture, version, data-directory isolation, portable and failure contracts.'
}
finally {
    Remove-Item Function:\dotnet
    Remove-Variable WindowGatherUpdaterCalls, WindowGatherUpdaterExit -Scope Global
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
