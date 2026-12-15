<#
.SYNOPSIS
    Builds and runs the Core and UI unit tests under Linux in Docker, like the first job of the CI.

.DESCRIPTION
    The CI builds and tests on ubuntu-latest first, locally only Windows runs: path separators, case-sensitive file
    names, FileShare locks or test order dependencies only show up after the push (.claude/rules/tests.md).

    This copies the working tree - tracked files and untracked ones that are not ignored, so uncommitted changes
    count - into a container with the .NET 10 SDK and the .NET 8 runtimes, builds Core, UI and AppTrace with
    -warnaserror and runs the tests there. Nothing of the host is mounted: Windows' own tar.exe packs the files into
    a temporary archive and docker cp copies it into the container. Any bind mount - the repository, a file list in
    %TEMP% or in obj - made Docker Desktop ask for file sharing, and the repository mount on every new worktree.
    Nothing is written into the repository; list and archive are temporary files, removed afterwards. bin and obj of
    the build stay in the container, which is removed afterwards. NuGet packages are kept in the Docker volume
    ferretsharp-linux-nuget.

    Before the tests it stops on text files with CRLF in the index, like the CI job line-endings (read-only here).

    Not part of it: the integration tests (Oracle in Docker) and the JavaScript tests (no Node in the image).
    The CI runs both.

.PARAMETER Project
    Test projects to run, relative to the repository root. Default: the Core and UI tests.

.EXAMPLE
    pwsh -NoProfile -File tools/linux/Test-Linux.ps1

.EXAMPLE
    pwsh -NoProfile -File tools/linux/Test-Linux.ps1 -Project tests/FerretSharp.UI.Tests
#>
# 7.4: the line endings check pipes a blob between two git calls and needs the bytes unchanged.
#Requires -Version 7.4
param(
    [string[]]$Project = @('tests/FerretSharp.Core.Tests', 'tests/FerretSharp.UI.Tests')
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$image = 'ferretsharp-linux-test'

docker info --format '{{.ServerVersion}}' *> $null
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running.' }

# Containers of earlier runs that ended without their finally (terminal closed): docker create has no --rm here. Only
# stopped ones - a running one may be another worktree's run; one left running stops by itself and goes next time.
$label = 'ferretsharp-linux-test'
$left = @(docker ps --all --quiet --filter "label=$label" --filter 'status=exited' --filter 'status=created')
if ($left.Count -gt 0) { docker rm --force @left *> $null }

docker build --quiet --tag $image $PSScriptRoot | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Building the image $image failed." }

# git writes file names as UTF-8; a tracked file deleted in the working tree is left out.
$encoding = [Console]::OutputEncoding
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
try {
    $names = git -C $root ls-files -z --cached --others --exclude-standard
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
    # Like the CI job line-endings, but read-only (no renormalize, the index stays as it is): a text file whose
    # staged or committed form has CRLF. Only what is in the index counts; unstaged edits are normalized on git add.
    # Records "<mode> <blob> <stage>`t<i/… w/… attr/…>`t<path>", NUL-terminated so a path is never quoted.
    $eol = git -C $root ls-files -z --stage --eol
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files --eol failed.' }
    $crlf = @(foreach ($line in (($eol -join '') -split "`0" | Where-Object { $_ })) {
        $meta, $info, $path = $line -split "`t", 3
        if ($info -match '^i/(crlf|mixed)\s' -and $info -notmatch '\sattr/-text\s') { "$info $path"; continue }
        # i/-text is a stray CR or a NUL byte. Under an explicit "text" attribute the CI renormalizes such a file all
        # the same, which only changes it if it has a CRLF: hash the blob as git add would, without writing anything
        # (pwsh 7.4+ pipes bytes between native commands unchanged). Under text=auto it stays binary in both places.
        if ($info -match '^i/-text\s' -and $info -match '\sattr/text(\s|$)') {
            $blob = ($meta -split ' ')[1]
            $clean = git -C $root cat-file blob $blob | git -C $root hash-object --stdin "--path=$path"
            if ($LASTEXITCODE -ne 0) { throw "git hash-object failed for $path." }
            if ($clean -ne $blob) { "$info $path" }
        }
    })
} finally {
    [Console]::OutputEncoding = $encoding
}
if ($crlf.Count -gt 0) {
    $crlf | ForEach-Object { Write-Host $_ }
    throw ("$($crlf.Count) file(s) with CRLF in the index; the CI job line-endings fails on them. Fix with: " +
        'git add --renormalize <file>; a stray CR (CR CR LF) has to be removed in the file itself first.')
}
$files = ($names -join '') -split "`0" | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf) }

# Windows' own bsdtar, not a GNU tar of Git for Windows on PATH (that one reads D:\ as a remote host). It reads the
# list (-T) in the ANSI code page, not as UTF-8: a name outside ASCII is skipped with exit 1 (code review WP-100), so
# such names stop here, and tar's exit code is checked - the archive is complete or nothing runs.
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'
if (-not (Test-Path -LiteralPath $tar -PathType Leaf)) { throw "$tar is missing (Windows 10 1803 or later has it)." }
# -cmatch: -match ignores case and lets a case equivalent of an ASCII letter through (KELVIN SIGN, code review WP-100).
$outside = @($files | Where-Object { $_ -cmatch '[^\x20-\x7E]' })
if ($outside.Count -gt 0) {
    $outside | ForEach-Object { Write-Host $_ }
    throw "$($outside.Count) file name(s) outside ASCII; tar.exe would leave them out of the archive."
}
$list = [IO.Path]::GetTempFileName()
$archive = [IO.Path]::GetTempFileName()
$container = $null
try {
    [IO.File]::WriteAllText($list, ($files -join "`0"), [Text.UTF8Encoding]::new($false))
    & $tar -C $root --null -T $list -cf $archive
    if ($LASTEXITCODE -ne 0) { throw "tar.exe could not pack the working tree (exit code $LASTEXITCODE)." }
    # The container unpacks the archive to /work and runs run-tests.sh from there; "$@" are the projects.
    $container = docker create --label $label --volume 'ferretsharp-linux-nuget:/root/.nuget/packages' $image `
        bash -c 'mkdir -p /work && tar -C /work -xf /tmp/tree.tar && exec bash /work/tools/linux/run-tests.sh "$@"' bash @Project
    if ($LASTEXITCODE -ne 0) { throw "Creating the container from $image failed." }
    docker cp $archive "${container}:/tmp/tree.tar" *> $null
    if ($LASTEXITCODE -ne 0) { throw 'Copying the working tree into the container failed.' }
    docker start --attach $container
    $code = $LASTEXITCODE
} finally {
    if ($container) { docker rm --force $container *> $null }
    Remove-Item -LiteralPath $list, $archive -ErrorAction SilentlyContinue
}
exit $code
