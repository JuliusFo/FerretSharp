<#
.SYNOPSIS
    Sets up everything a test instance needs for the C# integration: a copy of the sample solution as a linked Git clone, a
    work clone, the build, and the connections of the instance with the project linked.

.DESCRIPTION
    Works below -Root only, the folder Start-TestInstance.ps1 uses:

      project\linked   copy of samples\ (branch main), built except for the Reports project, which stays "not built"
      project\work     a clone of it (branch feature/sample), set as the work clone of the group: "Into project..." writes here
      project\large    with -Large: a generated project with 425 entities (tools\large-model), built, and its schema.sql
      data\            connections.json and work-clones.json for the instance

    Nothing is overwritten: if project\ or data\connections.json exists already, take a new -Root. Folder, container, port and
    user are checked before anything is written, so a refused call can be repeated with the same -Root.

    The connections go to a sample database of your own (-Container, -Port). -NewDb creates it with New-SampleDb.ps1.
    With -NewDb the user FERRET may also read the V$ views (server load). -Large adds a user FERRET_LARGE with the same
    password to that container (once: a container that has the user already is refused). Without -NewDb the container has to
    run and publish its database on -Port. The user's own ferret-sample is refused, by whatever name or id it is given.

    The password is printed, never written to a file that stays: enter it when connecting and clear "Save in Credential Manager".

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/e2e/New-LinkedSample.ps1 -Root <scratch>\e2e -Container ferret-e2e-x -Port 1545 -NewDb

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/e2e/New-LinkedSample.ps1 -Root <scratch>\e2e -Container ferret-e2e-x -Port 1545 -NewDb -Large
#>
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$Container,
    [Parameter(Mandatory)][int]$Port,
    # Password of FERRET in the container (checked there); generated with -NewDb if omitted. Needed with -Large on an existing
    # container.
    [string]$Password,
    # Creates the container first (about a minute).
    [switch]$NewDb,
    # Adds the generated large model with a schema and a connection of its own.
    [switch]$Large,
    [ValidateRange(1, 425)][int]$LargeEntities = 425
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Root = [IO.Path]::GetFullPath($Root).TrimEnd('\')
$project = Join-Path $Root 'project'
$data = Join-Path $Root 'data'

function Test-Below([string]$path, [string]$folder) {
    ($path.TrimEnd('\') + '\').StartsWith($folder.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}
if (Test-Below $Root (Join-Path $env:APPDATA 'FerretSharp')) { throw "-Root must be a scratch folder, not FerretSharp's own data folder." }
# Any checkout, not only the one of this script: from a worktree the main checkout is somewhere else.
for ($folder = $Root; $folder; $folder = Split-Path $folder) {
    if (Test-Path (Join-Path $folder 'FerretSharp.slnx')) { throw "-Root must be a scratch folder, not in a checkout of FerretSharp ($folder)." }
}
$ownDatabase = "ferret-sample on port 1522 is the user's own database. Take another name and port."
if ($Container -eq 'ferret-sample' -or $Port -eq 1522) { throw $ownDatabase }
foreach ($path in $project, (Join-Path $data 'connections.json'), (Join-Path $data 'work-clones.json')) {
    if (Test-Path $path) { throw "$path exists already. Take a new -Root." }
}
if ($Password -and $Password -notmatch '^[A-Za-z][A-Za-z0-9_]{7,29}$') {
    throw 'The password must start with a letter and contain 8-30 letters, digits or _.'
}
if (-not $NewDb -and $Large -and -not $Password) { throw '-Large on an existing container needs its -Password.' }

# docker without its error output, which ends a script in Windows PowerShell; $LASTEXITCODE says how it went.
function Invoke-Docker {
    $ErrorActionPreference = 'Continue'
    docker @args 2>$null
}

# --- Database: everything that can be refused, before the first file is written ---
Invoke-Docker version --format '{{.Server.Version}}' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running.' }
if ($NewDb) {
    if ($Container -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]+$') { throw "'$Container' is no name for a container." }
    if (Invoke-Docker ps -a --filter "name=^/$Container$" --format '{{.Names}}') { throw "Container '$Container' exists already. Take another name, or leave out -NewDb to use it." }
    if (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue) { throw "Port $Port is taken." }
} else {
    # Docker also finds a container by "/name" or the start of its id: from here on only its real name counts.
    $found = Invoke-Docker inspect --type container --format '{{.Name}}' $Container
    if ($LASTEXITCODE -ne 0 -or -not $found) { throw "There is no container '$Container'. -NewDb creates it." }
    $Container = $found.TrimStart('/')
    if ($Container -eq 'ferret-sample') { throw $ownDatabase }
    $published = @(Invoke-Docker port $Container 1521/tcp)
    if (-not ($published | Where-Object { $_ -match ":$Port$" })) { throw "Container '$Container' does not run or does not publish its database on port $Port ($published)." }
    if ($Password) {
        Invoke-Docker exec $Container bash -c "echo EXIT | sqlplus -s -L ferret/$Password@FREEPDB1" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "FERRET cannot log on in '$Container' with this password." }
    }
    if ($Large) {
        $users = Invoke-Docker exec $Container bash -c "printf 'ALTER SESSION SET CONTAINER = FREEPDB1;\nSELECT USERNAME FROM DBA_USERS;\n' | sqlplus -s / as sysdba"
        if ($LASTEXITCODE -ne 0) { throw "The users of '$Container' could not be read." }
        if ($users -contains 'FERRET_LARGE') { throw "'$Container' has the user FERRET_LARGE already. Take a new container for -Large." }
    }
}

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

# --- Project: copy as Git sees it (no bin, no obj), commit, clone ---
function New-Repository([string]$folder) {
    [IO.File]::WriteAllText((Join-Path $folder '.gitignore'), "bin/`nobj/`n")
    Invoke-Checked 'git init' { git -C $folder init -q -b main }
    Invoke-Checked 'git add' { git -C $folder -c core.autocrlf=false -c core.safecrlf=false add . }
    Invoke-Checked 'git commit' {
        git -C $folder -c user.name=Sample -c user.email=sample@example.invalid -c commit.gpgsign=false -c core.hooksPath=/dev/null commit -q -m 'Sample project'
    }
}

$linked = Join-Path $project 'linked'
$work = Join-Path $project 'work'
Write-Host "== Project in $linked"
$files = git -C $repo ls-files --cached --others --exclude-standard samples nuget.config
if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
foreach ($file in $files) {
    $source = Join-Path $repo $file
    if (-not (Test-Path $source)) { continue } # tracked, but deleted in the working tree
    $target = Join-Path $linked ($file -replace '^samples/', '')
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $source $target
}
New-Repository $linked
Invoke-Checked 'git clone' { git -c core.autocrlf=false clone -q $linked $work }
Invoke-Checked 'git switch' { git -C $work switch -q -c feature/sample }

# App and Tests bring Services, Data and Entities along; Reports stays unbuilt on purpose.
foreach ($name in 'App', 'Tests') {
    Invoke-Checked "Building $name" { dotnet build (Join-Path $linked "FerretSharp.SampleModel.$name") -v q -nologo }
}

if ($Large) {
    $largeFolder = Join-Path $project 'large'
    Write-Host "== Large model in $largeFolder"
    Invoke-Checked 'The generator' {
        dotnet run --project (Join-Path $repo 'tools\large-model') -- --output $largeFolder --entities $LargeEntities --samples (Join-Path $repo 'samples')
    }
    Copy-Item (Join-Path $repo 'nuget.config') $largeFolder
    New-Repository $largeFolder
    Invoke-Checked 'Building the large model' { dotnet build (Join-Path $largeFolder 'FerretSharp.LargeModel.slnx') -v q -nologo }
}

# --- Database ---
if ($NewDb) {
    if (-not $Password) { $Password = 'Fs' + (-join ((1..12) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) })) }
    & (Join-Path $repo 'tools\sample-db\New-SampleDb.ps1') -Name $Container -Port $Port -Password $Password
}

# Runs a script file in the container; the copy there is removed again. $login: arguments for sqlplus.
function Invoke-ContainerSql([string]$file, [string]$login) {
    $name = [IO.Path]::GetFileName($file)
    Invoke-Checked "docker cp $name" { docker cp $file "${Container}:/tmp/$name" | Out-Null }
    docker exec $Container bash -c "NLS_LANG=GERMAN_GERMANY.AL32UTF8 sqlplus -s $login @/tmp/$name" | Where-Object { $_ -ne '' }
    $exit = $LASTEXITCODE
    docker exec -u root $Container rm -f "/tmp/$name"
    if ($exit -ne 0) { throw "$name failed." }
}

if ($NewDb -or $Large) {
    $sql = @('SET FEEDBACK OFF', 'WHENEVER SQLERROR EXIT FAILURE', 'ALTER SESSION SET CONTAINER = FREEPDB1;')
    if ($NewDb) { $sql += 'GRANT SELECT_CATALOG_ROLE TO FERRET;' }
    if ($Large) {
        $sql += "CREATE USER FERRET_LARGE IDENTIFIED BY $Password QUOTA UNLIMITED ON USERS;"
        $sql += 'GRANT CREATE SESSION, CREATE TABLE, CREATE VIEW, CREATE SEQUENCE, CREATE TRIGGER, CREATE PROCEDURE, SELECT_CATALOG_ROLE TO FERRET_LARGE;'
    }
    $setup = Join-Path $project 'setup-users.sql'
    try {
        [IO.File]::WriteAllText($setup, (($sql + 'EXIT') -join "`n") + "`n")
        Write-Host '== Users'
        Invoke-ContainerSql $setup '/ as sysdba'
    } finally {
        Remove-Item $setup # holds the password
    }
}
if ($Large) {
    Write-Host '== Schema of the large model'
    Invoke-ContainerSql (Join-Path $largeFolder 'schema.sql') "ferret_large/$Password@FREEPDB1"
}

# --- Connections of the test instance ---
function New-Profile([string]$name, [string]$group, [string]$user, [string]$projectFile, [string]$environment) {
    [ordered]@{
        id = [guid]::NewGuid().ToString(); name = $name; kind = 'test'
        address = [ordered]@{ type = 'hostPort'; host = '127.0.0.1'; port = $Port; serviceName = 'FREEPDB1' }
        user = $user; readOnly = $false; group = $group
        clrProject = [ordered]@{ projectFile = $projectFile; configuration = 'Debug' }
        appEnvironment = $environment
    }
}
$connections = @(New-Profile 'Shop Test' 'Shop' 'ferret' (Join-Path $linked 'FerretSharp.SampleModel.Data\FerretSharp.SampleModel.Data.csproj') 'shop-test')
if ($Large) {
    $connections += New-Profile 'Large model' 'Large' 'ferret_large' (Join-Path $largeFolder 'FerretSharp.LargeModel.Data\FerretSharp.LargeModel.Data.csproj') 'large-test'
}
New-Item -ItemType Directory -Force $data | Out-Null
[IO.File]::WriteAllText((Join-Path $data 'connections.json'), (ConvertTo-Json -Depth 5 ([ordered]@{ version = 1; connections = $connections })))
[IO.File]::WriteAllText((Join-Path $data 'work-clones.json'), (ConvertTo-Json -Depth 5 ([ordered]@{
    version = 1
    active = @([ordered]@{ group = 'Shop'; path = $work })
    recent = @([ordered]@{ path = $work; lastUsed = [DateTimeOffset]::UtcNow.ToString('o') })
})))

$app = Join-Path $linked 'FerretSharp.SampleModel.App\bin\Debug\net8.0\FerretSharp.SampleModel.App.dll'
$shown = if ($Password) { $Password } else { '<password>' }
Write-Host ''
Write-Host "Done. Password of the connections: $shown"
Write-Host 'Test instance:'
Write-Host "  powershell -ExecutionPolicy Bypass -File tools/e2e/Start-TestInstance.ps1 -Root `"$Root`""
Write-Host 'Sample app for "App statements" (Ctrl+C ends it; without --write it only reads):'
Write-Host "  `$env:SAMPLE_CONNECTION = 'User Id=ferret;Password=$shown;Data Source=127.0.0.1:$Port/FREEPDB1'"
Write-Host "  dotnet exec `"$app`" --loop 1500 --write -environment=shop-test"
