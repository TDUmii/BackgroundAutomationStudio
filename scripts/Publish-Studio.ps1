#requires -Version 7.2
<#
.SYNOPSIS
Builds and inspects a Windows x64 single-file release from the exact local HEAD.
.DESCRIPTION
Only committed files enter the build. No game or Studio window is opened.
The script writes a new folder under artifacts and never uploads or tags anything.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $ExpectedCommit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Use PowerShell 7 x64 on Windows.'
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path -LiteralPath (Join-Path $root '.git'))) {
    throw 'Run this script from a Git checkout of the repository.'
}

function Invoke-StudioDotnet {
    param([string[]] $Arguments, [string] $RequiredMarker)
    $found = $false
    & dotnet @Arguments | ForEach-Object {
        Write-Host $_
        if ($RequiredMarker -and $_.Contains($RequiredMarker, [StringComparison]::Ordinal)) {
            $found = $true
        }
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed ($LASTEXITCODE)." }
    if ($RequiredMarker -and -not $found) { throw "Missing verification result $RequiredMarker." }
}

$revision = & git -C $root rev-parse --verify 'HEAD^{commit}'
if ($LASTEXITCODE -ne 0 -or $revision -cnotmatch '^[0-9a-f]{40}$') {
    throw 'Cannot resolve the Git revision to package.'
}
if ($ExpectedCommit -and $revision -ne $ExpectedCommit) {
    throw "Expected $ExpectedCommit but HEAD is $revision. No package was written."
}
Write-Host "Packaging committed files at $revision. Uncommitted changes are excluded."
$artifacts = Join-Path $root 'artifacts'
$null = [IO.Directory]::CreateDirectory($artifacts)
if ((Get-Item -LiteralPath $artifacts -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Use a local artifacts directory without links or junctions.'
}
$job = Join-Path $artifacts ("studio-" + $revision.Substring(0, 8) + "-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$null = New-Item -ItemType Directory -Path $job
$archive = Join-Path $job 'source.zip'
$source = Join-Path $job 'src'
$output = Join-Path $job 'package'
& git -C $root archive --format=zip "--output=$archive" $revision
if ($LASTEXITCODE -ne 0) { throw 'Could not export the requested commit.' }
Expand-Archive -LiteralPath $archive -DestinationPath $source

Push-Location -LiteralPath $source
try {
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^8\.0\.') {
        throw 'The application and its bundle inspectors require the .NET 8 SDK.'
    }
    $app = Join-Path $source 'BackgroundAutomationStudio\BackgroundAutomationStudio.csproj'
    $version = ([xml](Get-Content -LiteralPath $app -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version.' }
    Invoke-StudioDotnet -Arguments @(
        'publish', $app, '--artifacts-path', (Join-Path $job 'build'), '-c', 'Release',
        '-r', 'win-x64', '--self-contained', 'true', '--nologo', '-o', $output,
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:DebugType=None', '-p:DebugSymbols=false',
        '-p:ContinuousIntegrationBuild=true', "-p:SourceRevisionId=$revision"
    )

    $items = @(Get-ChildItem -LiteralPath $output -Force)
    if ($items.Count -ne 1 -or $items[0].PSIsContainer -or $items[0].Name -cne 'BackgroundAutomationStudio.exe') {
        throw 'Unexpected output. A full release must contain exactly one executable before checksums.'
    }
    $exe = $items[0]
    if ($exe.VersionInfo.ProductVersion -cne "$version+$revision") {
        throw "The executable version does not match $version+$revision."
    }
    $hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    foreach ($check in @(
        @{ Name = 'Studio.ShellChecks'; Marker = 'SHELL_CHECKS_PACKAGE_OK' }
        @{ Name = 'Studio.PracticeChecks'; Marker = 'PRACTICE_CHECKS_INSPECT_OK process_started=false' }
    )) {
        $inspector = Join-Path $source ("tools\" + $check.Name + "\" + $check.Name + ".csproj")
        Invoke-StudioDotnet -Arguments @(
            'run', '--project', $inspector, '-c', 'Release', '--',
            '--inspect', '--exe', $exe.FullName, '--sha256', $hash
        ) -RequiredMarker $check.Marker
    }
    if ((Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash -ne $hash) {
        throw 'The bundle changed during inspection.'
    }
    $manifest = Join-Path $output 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($manifest, "$hash  $($exe.Name)" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Write-Host "STUDIO_PACKAGE_OK version=$version commit=$revision bytes=$($exe.Length) sha256=$hash"
    [pscustomobject]@{
        Version = $version
        Commit = $revision
        Sdk = $sdk
        Executable = $exe.FullName
        ChecksumFile = $manifest
        SHA256 = $hash
        Bytes = $exe.Length
    }
}
finally {
    Pop-Location
}
