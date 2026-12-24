# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only

param(
    [Parameter(Mandatory)] [string]$Archive,
    [Parameter(Mandatory)] [string]$Destination
)

$ErrorActionPreference = 'Stop'
$temp = "$Destination.tmp"
if (Test-Path -LiteralPath $temp) {
    Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
}

function Expand-WithXz([string]$XzPath, [string]$Source, [string]$Target) {
    $psi = [Diagnostics.ProcessStartInfo]::new($XzPath, "-dc -- `"$Source`"")
    $psi.RedirectStandardOutput = $true
    $psi.UseShellExecute = $false
    $proc = [Diagnostics.Process]::Start($psi)
    $outStream = [IO.File]::Create($Target)
    try {
        $proc.StandardOutput.BaseStream.CopyTo($outStream)
        $proc.WaitForExit()
        if ($proc.ExitCode -ne 0) { throw "xz extraction failed with exit code $($proc.ExitCode)." }
    }
    finally {
        $outStream.Dispose()
        $proc.Dispose()
    }
}

try {
    $python = Get-Command python -ErrorAction SilentlyContinue
    $pyLauncher = Get-Command py -ErrorAction SilentlyContinue
    $xz = Get-Command xz -ErrorAction SilentlyContinue
    $gitXz = 'C:\Program Files\Git\usr\bin\xz.exe'

    if ($python) {
        & $python.Source -c "import lzma, shutil, sys; fi = lzma.open(sys.argv[1], 'rb'); fo = open(sys.argv[2], 'wb'); shutil.copyfileobj(fi, fo, 1048576); fi.close(); fo.close()" $Archive $temp
        if ($LASTEXITCODE -ne 0) { throw "python lzma extraction failed with exit code $LASTEXITCODE." }
    }
    elseif ($pyLauncher) {
        & $pyLauncher.Source -3 -c "import lzma, shutil, sys; fi = lzma.open(sys.argv[1], 'rb'); fo = open(sys.argv[2], 'wb'); shutil.copyfileobj(fi, fo, 1048576); fi.close(); fo.close()" $Archive $temp
        if ($LASTEXITCODE -ne 0) { throw "py -3 lzma extraction failed with exit code $LASTEXITCODE." }
    }
    elseif ($xz) {
        Expand-WithXz -XzPath $xz.Source -Source $Archive -Target $temp
    }
    elseif (Test-Path -LiteralPath $gitXz) {
        Expand-WithXz -XzPath $gitXz -Source $Archive -Target $temp
    }
    else {
        throw 'No Python lzma or xz decompressor found to unpack Frida Gadget.'
    }

    if (!(Test-Path -LiteralPath $temp -PathType Leaf) -or (Get-Item -LiteralPath $temp).Length -eq 0) {
        throw 'Extracted Frida Gadget DLL is missing or empty.'
    }

    Move-Item -Force -LiteralPath $temp -Destination $Destination
}
finally {
    if (Test-Path -LiteralPath $temp) {
        Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
    }
}
