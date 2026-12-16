Set-StrictMode -Version Latest

function Get-ReleaseVersion([string]$Tag) {
    if ($Tag -cnotmatch '\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z') {
        throw "Release tag must be a stable vMAJOR.MINOR.PATCH without leading zeros: $Tag"
    }
    foreach ($part in $Tag.Substring(1).Split('.')) {
        [uint32]$number = 0
        if (-not [uint32]::TryParse($part, [ref]$number) -or $number -gt 65534) {
            throw "Assembly version components must be between 0 and 65534: $Tag"
        }
    }
    [pscustomobject]@{ Tag = $Tag; Version = $Tag.Substring(1); AssemblyVersion = "$($Tag.Substring(1)).0" }
}

function Get-SigningPolicy([string]$Mode, [string]$RepositoryEnabled = '') {
    if ($RepositoryEnabled -cnotin @('', 'true', 'false')) {
        throw 'AZURE_ARTIFACT_SIGNING_ENABLED must be unset, true or false.'
    }
    switch -CaseSensitive ($Mode) {
        'auto' { return $RepositoryEnabled -ceq 'true' }
        'enabled' { return $true }
        'disabled' {
            if ($RepositoryEnabled -ceq 'true') { throw 'Repository signing policy cannot be disabled for a release.' }
            return $false
        }
        default { throw 'Signing mode must be auto, enabled or disabled.' }
    }
}

function Invoke-ReleaseGit {
    $result = & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $args failed ($LASTEXITCODE)." }
    return $result
}

function Get-RemoteReleaseCommit([string]$Tag) {
    $null = Get-ReleaseVersion $Tag
    $ref = "refs/tags/$Tag"
    $remote = @(& git ls-remote --exit-code --refs origin $ref)
    if ($LASTEXITCODE -eq 2) { return $null }
    if ($LASTEXITCODE -ne 0) { throw "Cannot inspect remote release tag $Tag (git exit $LASTEXITCODE)." }
    if ($remote.Count -ne 1) { throw 'Unexpected remote tag response.' }
    $fields = $remote[0] -split '\s+'
    if ($fields.Count -ne 2 -or $fields[0] -cnotmatch '\A[0-9a-f]{40}\z' -or $fields[1] -cne $ref) {
        throw 'Invalid remote tag identity.'
    }
    Invoke-ReleaseGit fetch --no-tags origin "${ref}:refs/window-gather/release-source"
    if ((Invoke-ReleaseGit rev-parse 'refs/window-gather/release-source') -cne $fields[0]) {
        throw 'Release tag changed while resolving source.'
    }
    return Invoke-ReleaseGit rev-parse 'refs/window-gather/release-source^{commit}'
}

function Get-ReleaseSource([string]$Tag, [string]$EventName, [string]$EventSha) {
    if ($EventName -cnotin @('push', 'workflow_dispatch') -or $EventSha -cnotmatch '\A[0-9a-f]{40}\z') {
        throw 'Invalid release event/source identity.'
    }
    $commit = Get-RemoteReleaseCommit $Tag
    $newTag = $null -eq $commit
    if ($newTag) {
        if ($EventName -eq 'push') { throw 'Pushed release tag is missing from origin.' }
        $commit = Invoke-ReleaseGit rev-parse "$EventSha^{commit}"
    }
    if ($EventName -eq 'push' -and $commit -cne (Invoke-ReleaseGit rev-parse "$EventSha^{commit}")) {
        throw 'Push event and release tag identify different source.'
    }
    [pscustomobject]@{ Commit = $commit; NewTag = $newTag }
}

function Assert-AutomaticTagPermission([string]$Commit, [string]$DefaultBranch) {
    if ($Commit -cnotmatch '\A[0-9a-f]{40}\z' -or -not $DefaultBranch) {
        throw 'Automatic tag permission check requires source SHA and default branch.'
    }
    $ref = "refs/heads/$DefaultBranch"
    Invoke-ReleaseGit check-ref-format $ref
    Invoke-ReleaseGit fetch --no-tags origin "${ref}:refs/window-gather/default-release-source"
    & git diff --quiet $Commit 'refs/window-gather/default-release-source' -- .github/workflows
    if ($LASTEXITCODE -eq 1) {
        throw "GITHUB_TOKEN cannot create a new tag for $Commit because its workflow files differ from $DefaultBranch. Dispatch a new release from current $DefaultBranch, or have an authorized maintainer create the exact source tag. No tag/source substitution or permission escalation is attempted."
    }
    if ($LASTEXITCODE -ne 0) { throw "Automatic tag permission inspection failed (git exit $LASTEXITCODE)." }
}

function Get-ReleaseHash([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-UpdaterAssets([string]$Directory, $Version, [string]$Runtime,
    [string]$ExecutableHash, [switch]$SigningRequired) {
    if ($Runtime -cnotin @('win-x64', 'win-arm64')) { throw 'Unsupported updater RID.' }
    $packageName = "WindowGather.Desktop-$($Version.Version)-$Runtime-full.nupkg"
    $package = Get-Item -LiteralPath (Join-Path $Directory $packageName)
    $setup = Get-Item -LiteralPath (Join-Path $Directory "WindowGather.Desktop-$Runtime-Setup.exe")
    $feedFile = Get-Item -LiteralPath (Join-Path $Directory "releases.$Runtime.json")
    $assets = @((Get-Content -LiteralPath $feedFile.FullName -Raw | ConvertFrom-Json).Assets)
    if ($assets.Count -ne 1) { throw 'Updater feed must contain exactly the current full release.' }
    $asset = $assets[0]
    if ($asset.PackageId -cne 'WindowGather.Desktop' -or $asset.Version -cne $Version.Version -or
        $asset.Type -cne 'Full' -or $asset.FileName -cne $packageName -or
        $asset.Size -ne $package.Length -or $asset.SHA256 -ine (Get-ReleaseHash $package.FullName)) {
        throw 'Updater feed identity, size or package checksum mismatch.'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        foreach ($name in @('WindowGather.Desktop.nuspec', 'lib/app/sq.version', 'lib/app/WindowGather.WinUI.exe')) {
            if (@($zip.Entries | Where-Object { $_.FullName -ceq $name }).Count -ne 1) {
                throw "Missing/duplicate updater entry: $name"
            }
        }
        foreach ($name in @('WindowGather.Desktop.nuspec', 'lib/app/sq.version')) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($name).Open())
            try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $metadata = $manifest.package.metadata
            if ($metadata.id -cne 'WindowGather.Desktop' -or $metadata.version -cne $Version.Version -or
                $metadata.channel -cne $Runtime -or $metadata.rid -cne $Runtime -or
                $metadata.mainExe -cne 'WindowGather.WinUI.exe') {
                throw 'Updater package architecture/version identity mismatch.'
            }
        }
        $stream = $zip.GetEntry('lib/app/WindowGather.WinUI.exe').Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
        finally { $stream.Dispose() }
        if ($hash -cne $ExecutableHash) { throw 'Updater executable differs from the verified portable release.' }
    }
    finally { $zip.Dispose() }
    if ($SigningRequired) { Assert-TrustedSignature (Get-AuthenticodeSignature -LiteralPath $setup.FullName) }
    return @($setup, $package, $feedFile)
}

function Initialize-ReleaseInspection {
    if (-not ('WindowGather.ReleaseInspection' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'Release.Inspection.cs')
    }
}

function Assert-ReleaseMetadata([string]$Assembly, [string]$Executable, $Version, [string]$Commit, [string]$Runtime) {
    Initialize-ReleaseInspection
    $name = [Reflection.AssemblyName]::GetAssemblyName($Assembly)
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Assembly)
    if ($name.Version.ToString() -cne $Version.AssemblyVersion -or
        $info.FileVersion -cne $Version.AssemblyVersion -or $info.ProductVersion -cne $Version.Version) {
        throw "Managed assembly version mismatch: $Assembly"
    }
    $metadata = [WindowGather.ReleaseInspection]::AssemblyMetadata($Assembly)
    if ($metadata['RepositoryCommit'] -cne $Commit -or $metadata['ReleaseTag'] -cne $Version.Tag) {
        throw 'Managed assembly source identity differs from the release.'
    }
    Assert-ReleaseExecutable $Executable $Version $Runtime
}

function Assert-ReleaseExecutable([string]$Executable, $Version, [string]$Runtime) {
    Initialize-ReleaseInspection
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable)
    if ($info.FileVersion -cne $Version.AssemblyVersion -or $info.ProductVersion -cne $Version.Version) {
        throw 'Executable version mismatch.'
    }
    $machine = [WindowGather.ReleaseInspection]::Machine($Executable)
    $expectedMachine = switch ($Runtime) { 'win-x64' { 0x8664 }; 'win-arm64' { 0xAA64 }; default { throw 'Unsupported release RID.' } }
    if ($machine -ne $expectedMachine) { throw 'Executable architecture differs from its release RID.' }
    [xml]$manifest = [WindowGather.ReleaseInspection]::NativeManifest($Executable)
    if ($manifest.assembly.assemblyIdentity.version -cne $Version.AssemblyVersion -or
        $manifest.assembly.assemblyIdentity.name -cne 'WindowGather.WinUI') {
        throw 'Embedded native manifest differs from the release version.'
    }
    $level = $manifest.SelectSingleNode("//*[local-name()='requestedExecutionLevel']")
    if ($null -eq $level -or $level.level -cne 'asInvoker' -or $level.uiAccess -cne 'false') {
        throw 'Release executable must use asInvoker without UI access.'
    }
}

function Assert-ReleaseSignature([string]$Executable, [bool]$Required) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Executable
    if (-not $Required) {
        if ($signature.Status -ne 'NotSigned') { throw 'Unsigned mode received an unexpectedly signed or invalid executable.' }
        return
    }
    Assert-TrustedSignature $signature
    $tools = @(Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending)
    if ($tools.Count -eq 0) { throw 'SignTool is required to verify signed releases.' }
    & $tools[0].FullName verify /pa /all /v /tw $Executable
    if ($LASTEXITCODE -ne 0) { throw 'SignTool signature/timestamp verification failed.' }
}

function Assert-TrustedSignature($Signature) {
    if ($Signature.Status -ne 'Valid' -or $null -eq $Signature.TimeStamperCertificate) {
        throw 'Required Authenticode signature or timestamp is missing/invalid.'
    }
}

function New-ReleaseZip([string]$Directory, [string]$Destination, [DateTimeOffset]$Timestamp) {
    if (Test-Path -LiteralPath $Destination) { throw "Archive already exists: $Destination" }
    if ($Timestamp.Year -lt 1980 -or $Timestamp.Year -gt 2107) { throw 'Source timestamp cannot be represented in ZIP.' }
    $stream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew)
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $root = [IO.Path]::GetFullPath($Directory)
        foreach ($file in Get-ChildItem -LiteralPath $root -File -Recurse | Sort-Object FullName) {
            $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
            $entry = $zip.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $Timestamp
            $input = [IO.File]::OpenRead($file.FullName)
            $output = $entry.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
        }
    }
    finally { $zip.Dispose(); $stream.Dispose() }
}

function Assert-ReleaseArchive([string]$Archive, $Version, [string]$Commit, [string]$Runtime, [switch]$SigningRequired) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $names = @($zip.Entries | ForEach-Object FullName)
        foreach ($required in @('WindowGather.WinUI.exe', 'README.md', 'VERSION', 'release-manifest.json', 'SHA256SUMS.txt', 'source.zip')) {
            if (@($names | Where-Object { $_ -ceq $required }).Count -ne 1) { throw "Missing/duplicate archive entry: $required" }
        }
        if ($names.Count -ne 6) { throw 'Unexpected release archive contents.' }
        function Read-Entry([string]$Name) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($Name).Open())
            try { $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $manifest = (Read-Entry 'release-manifest.json') | ConvertFrom-Json
        if ($manifest.tag -cne $Version.Tag -or $manifest.version -cne $Version.Version -or
            $manifest.assemblyVersion -cne $Version.AssemblyVersion -or $manifest.commit -cne $Commit -or
            $manifest.runtimeIdentifier -cne $Runtime -or $manifest.component -cne 'Window Gather' -or
            (Read-Entry 'VERSION').Trim() -cne $Version.Version) { throw 'Archive source/version identity mismatch.' }
        if ($manifest.authenticodeSigned -isnot [bool] -or
            $manifest.signingProvider -cne $(if ($manifest.authenticodeSigned) { 'Azure Artifact Signing' } else { 'none' })) {
            throw 'Invalid archive signing declaration.'
        }
        $hashes = @{}
        foreach ($name in @('WindowGather.WinUI.exe', 'source.zip')) {
            $stream = $zip.GetEntry($name).Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $hashes[$name] = [Convert]::ToHexString($sha.ComputeHash($stream)).ToLowerInvariant() }
            finally { $sha.Dispose(); $stream.Dispose() }
        }
        if ($manifest.executableSha256 -cne $hashes['WindowGather.WinUI.exe'] -or
            $manifest.sourceArchiveSha256 -cne $hashes['source.zip']) { throw 'Archive bytes differ from the manifest.' }
        if ($SigningRequired -or $manifest.authenticodeSigned) {
            if (-not $manifest.authenticodeSigned) { throw 'Stable publication refuses unsigned archives.' }
            $signatureProof = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Archive))) (
                'signature-proof-' + [guid]::NewGuid().ToString('N') + '.exe')
            try {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('WindowGather.WinUI.exe'), $signatureProof, $false)
                Assert-TrustedSignature (Get-AuthenticodeSignature -LiteralPath $signatureProof)
            }
            finally { if (Test-Path -LiteralPath $signatureProof) { Remove-Item -LiteralPath $signatureProof } }
        }
        $proofDirectory = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Archive))
        $proof = Join-Path $proofDirectory ('source-proof-' + [guid]::NewGuid().ToString('N') + '.zip')
        try {
            Invoke-ReleaseGit -C (Split-Path $PSScriptRoot -Parent) archive --format=zip "--output=$proof" $Commit
            if ((Get-ReleaseHash $proof) -cne $hashes['source.zip']) { throw 'Source archive differs from the committed tree.' }
        }
        finally { if (Test-Path -LiteralPath $proof) { Remove-Item -LiteralPath $proof } }
        $expected = "$($hashes['WindowGather.WinUI.exe'])  WindowGather.WinUI.exe`n$($hashes['source.zip'])  source.zip"
        if ((Read-Entry 'SHA256SUMS.txt').Trim().Replace("`r", '') -cne $expected) { throw 'Archive checksum manifest mismatch.' }
        $source = $zip.GetEntry('source.zip').Open()
        $copy = [IO.MemoryStream]::new()
        try { $source.CopyTo($copy) } finally { $source.Dispose() }
        try {
            $bytes = $copy.ToArray()
            $commentLength = [BitConverter]::ToUInt16($bytes, $bytes.Length - 42)
            if ($commentLength -ne 40 -or [Text.Encoding]::ASCII.GetString($bytes, $bytes.Length - 40, 40) -cne $Commit) {
                throw 'Source archive Git commit comment mismatch.'
            }
        }
        finally { $copy.Dispose() }
        return $manifest
    }
    finally { $zip.Dispose() }
}
