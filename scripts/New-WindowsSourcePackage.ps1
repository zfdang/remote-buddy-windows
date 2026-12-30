# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only

param(
    [Parameter(Mandatory)] [string]$ReleaseTag,
    [Parameter(Mandatory)] [Alias('BinaryPackage')] [string[]]$BinaryPackages,
    [Parameter(Mandatory)] [string]$Destination
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repository = Split-Path -Parent $PSScriptRoot
if ($BinaryPackages.Count -eq 0) {
    throw 'At least one binary package must be provided.'
}
$allowedNames = @(
    ('Remote_Buddy_Windows_{0}_x64.zip' -f $ReleaseTag),
    ('Remote_Buddy_Windows_{0}_arm64.zip' -f $ReleaseTag)
)
$binaries = @($BinaryPackages | ForEach-Object { Get-Item -LiteralPath $_ })
foreach ($binary in $binaries) {
    if ($allowedNames -notcontains $binary.Name) {
        throw "Binary package $($binary.Name) does not match release $ReleaseTag."
    }
}
$primaryBinary = ($binaries | Where-Object { $_.Name -like '*_x64.zip' } | Select-Object -First 1)
if (-not $primaryBinary) { $primaryBinary = $binaries[0] }

function Get-PinnedSourceCommit([string]$Checkout, [string]$Url, [string]$Commit, [string]$Name) {
    $PSNativeCommandUseErrorActionPreference = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        git -C $Checkout fetch --quiet --depth=1 --no-tags $Url $Commit
        if ($LASTEXITCODE -eq 0) { return }
        if ($attempt -lt 3) {
            $delay = 2 * $attempt
            Write-Warning "Unable to fetch $Name (attempt $attempt of 3). Retrying in $delay seconds."
            Start-Sleep -Seconds $delay
        }
    }
    throw "Unable to fetch $Name at $Commit after three attempts."
}

$commit = git -C $repository rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Unable to resolve the release commit.' }
$inputs = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'windows-source-dependencies.json') -Raw | ConvertFrom-Json
[xml]$platformProject = Get-Content -LiteralPath (Join-Path $repository 'src/RemoteBuddy.Platform.Windows/RemoteBuddy.Platform.Windows.csproj') -Raw
$sdkVersion = $platformProject.Project.PropertyGroup.HidMaestroVersion
if (($inputs | Where-Object name -eq 'HIDMaestro').version -ne $sdkVersion) {
    throw 'The pinned HIDMaestro source must match the SDK used by the app.'
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$stage = Join-Path $tempRoot ("remote-buddy-source-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $appName = 'RemoteBuddy-Windows.tar.gz'
    $appArchive = Join-Path $stage $appName
    git -C $repository archive --format=tar.gz --prefix=RemoteBuddy-Windows/ --output=$appArchive $commit
    if ($LASTEXITCODE -ne 0) { throw 'Unable to archive the Windows application source.' }

    $sources = @([ordered]@{
        name = 'Remote Buddy Windows'
        version = $ReleaseTag
        commit = $commit
        archive = $appName
        sha256 = (Get-FileHash -LiteralPath $appArchive).Hash.ToLowerInvariant()
    })
    foreach ($source in $inputs) {
        $name = "$($source.name).tar.gz"
        $archive = Join-Path $stage $name
        $upstream = "https://github.com/$($source.repository)"
        $checkout = Join-Path $stage "$($source.name)-git"
        git init --quiet $checkout
        if ($LASTEXITCODE -ne 0) { throw "Unable to initialize source fetch for $($source.name)." }
        Get-PinnedSourceCommit -Checkout $checkout -Url "$upstream.git" -Commit $source.commit -Name $source.name
        $fetchedCommit = git -C $checkout rev-parse 'FETCH_HEAD^{commit}'
        if ($LASTEXITCODE -ne 0 -or $fetchedCommit -cne $source.commit) {
            throw "Commit mismatch for $($source.name)."
        }
        git -C $checkout archive --format=tar.gz "--prefix=$($source.name)-$fetchedCommit/" "--output=$archive" $fetchedCommit
        if ($LASTEXITCODE -ne 0) { throw "Unable to archive $($source.name)." }
        $digest = (Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant()
        $sources += [ordered]@{
            name = $source.name
            version = $source.version
            commit = $source.commit
            source = "$upstream/tree/$fetchedCommit"
            archive = $name
            sha256 = $digest
        }
    }

    $binaryEntries = @($binaries | Sort-Object Name | ForEach-Object {
        [ordered]@{
            name = $_.Name
            sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()
        }
    })
    [ordered]@{
        tag = $ReleaseTag
        binary = $primaryBinary.Name
        binarySha256 = (Get-FileHash -LiteralPath $primaryBinary.FullName).Hash.ToLowerInvariant()
        binaries = $binaryEntries
        sources = $sources
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stage 'source-manifest.json') -Encoding utf8

    $files = @($sources | ForEach-Object { $_.archive }) + 'source-manifest.json'
    $zip = [IO.Compression.ZipFile]::Open($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination), 'Create')
    try {
        foreach ($name in $files) {
            $sourcePath = Join-Path $stage $name
            $entry = $zip.CreateEntry($name, 'NoCompression')
            $entry.LastWriteTime = [DateTimeOffset]::new([IO.File]::GetLastWriteTimeUtc($sourcePath), [TimeSpan]::Zero)
            $stream = $entry.Open()
            $sourceStream = [IO.File]::OpenRead($sourcePath)
            try { $sourceStream.CopyTo($stream) }
            finally {
                $sourceStream.Dispose()
                $stream.Dispose()
            }
        }
    }
    finally { $zip.Dispose() }
}
finally {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    if ([string]::Equals([IO.Path]::GetDirectoryName($resolvedStage), $tempRoot.TrimEnd('\', '/'), [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolvedStage) -like 'remote-buddy-source-*') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
