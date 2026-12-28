# Builds this version of RCM, installs it for the current user and adds it to the Start menu.
# RCM runs the same script when you press Update. Sessions in a running RCM aren't touched.
# -Setup <file> also creates the environment in that file, right after you sign in to Keeper.
param([switch]$NoStart, [string]$Setup)
$ErrorActionPreference = 'Stop'
if ($Setup -and -not (Test-Path (Join-Path $PSScriptRoot 'LICENSE-PRO'))) { throw 'Setting up an environment from a file is part of RCM Pro.' }
if ($Setup) { $Setup = (Resolve-Path -LiteralPath $Setup).ProviderPath }
Set-Location $PSScriptRoot
# Started from PowerShell 7, Windows PowerShell can find the wrong modules. Its own must come first.
if ($PSVersionTable.PSEdition -ne 'Core') { $env:PSModulePath = "$PSHOME\Modules;$env:PSModulePath" }
# A bar for each step. RCM's own Update button reads the output instead, and only needs the names of the steps.
$bar = -not $NoStart -and -not [Console]::IsOutputRedirected
function Write-Bar([string]$What, [double]$Part, [string]$Note) {
    $full = [int][Math]::Floor(24 * [Math]::Max(0.0, [Math]::Min(1.0, $Part)))
    $line = '  ' + $What.PadRight(30) + ([string][char]0x2588 * $full) + ([string][char]0x2591 * (24 - $full)) + '  ' + $Note
    Write-Host ("`r" + $line.PadRight(78)) -NoNewline
}
# Runs a program and shows how far it is.
function Invoke-Step([string]$What, [string]$Program, [string[]]$Arguments) {
    if (-not $bar) { Write-Host $What }
    $log = [IO.Path]::GetTempFileName(); $errors = [IO.Path]::GetTempFileName()
    try {
        $quoted = $Arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $process = Start-Process $Program $quoted -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError $errors
        $null = $process.Handle # Without this, Windows PowerShell forgets the exit code.
        while (-not $process.WaitForExit(300)) {
            if (-not $bar) { continue }
            # Nobody knows how long a step takes, so the bar slows down and is only full at the end.
            Write-Bar $What (1 - [Math]::Exp(-$clock.Elapsed.TotalSeconds / 50)) $clock.Elapsed.ToString('m\:ss')
        }
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) {
            if ($bar) { Write-Host '' }
            Get-Content $log, $errors | Where-Object { $_ } | Select-Object -Last 40 | Out-Host
            throw "$What failed."
        }
        if ($bar) { Write-Bar $What 1 ('done in ' + $clock.Elapsed.ToString('m\:ss')); Write-Host '' }
    }
    finally { Remove-Item $log, $errors -Force -ErrorAction SilentlyContinue }
}
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'RCM needs Git. Run "winget install Git.Git", open a new PowerShell window and run install.ps1 again.' }

# Building needs the .NET 10 SDK. Without it, RCM gets Microsoft's own copy in the user's folder. That needs no administrator,
# and nothing else on the PC uses it. RCM then brings its own .NET along, so the PC needs none.
function Get-DotNet {
    if ((Get-Command dotnet -ErrorAction SilentlyContinue) -and (@(dotnet --list-sdks) -match '^[1-9]\d\.')) { return @{ Path = 'dotnet'; Own = $false } }
    $folder = Join-Path $env:LOCALAPPDATA 'RCM\dotnet'
    $exe = Join-Path $folder 'dotnet.exe'
    try {
        $null = New-Item $folder -ItemType Directory -Force
        $script = Join-Path $folder 'dotnet-install.ps1'
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
        $signature = Get-AuthenticodeSignature $script
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') { throw "The download isn't signed by Microsoft." }
        # It changes nothing when the newest one is already there.
        Invoke-Step 'Getting .NET 10 for RCM' "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script, '-Channel', '10.0', '-Architecture', $arch, '-InstallDir', $folder, '-NoPath')
    }
    # Without internet, an earlier copy still builds.
    catch { if (-not (Test-Path $exe)) { throw "RCM couldn't get .NET 10 from Microsoft: $($_.Exception.Message)" } }
    if (-not ((Test-Path $exe) -and (@(& $exe --list-sdks) -match '^10\.'))) { throw 'RCM couldn''t get .NET 10 from Microsoft.' }
    @{ Path = $exe; Own = $true }
}
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }

$version = (git rev-parse --short=10 HEAD)
if ($LASTEXITCODE -ne 0) { throw 'This folder is not a Git clone.' }
$root = Join-Path $env:LOCALAPPDATA 'RCM\App'
$target = Join-Path $root $version
if (-not (Test-Path $target)) {
    # Build beside the target, so a failed build never leaves half a version behind.
    $new = "$target.new"
    if (Test-Path $new) { Remove-Item $new -Recurse -Force }
    Invoke-Step 'Getting the Keeper library' git @('submodule', 'update', '--init', '--recursive', '--quiet')
    $dotnet = Get-DotNet
    $more = if ($dotnet.Own) { '-r', "win-$arch", '--self-contained' } else { @() }
    Invoke-Step 'Building RCM' $dotnet.Path (@('publish', 'src/Rcm.App', '-c', 'Release', '-o', $new, '--nologo', '-v', 'quiet') + $more)
    Move-Item $new $target
}
$exe = Join-Path $target 'RemoteConnectManager.exe'
if (-not (Test-Path $exe)) { throw 'The build has no program file.' }

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Remote Connect Manager.lnk'))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $target
$shortcut.Save()

# Keep the newest two others. A version that is running can't be removed, and is left for next time.
Get-ChildItem $root -Directory | Where-Object FullName -ne $target | Sort-Object CreationTime -Descending | Select-Object -Skip 2 |
    ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
# "git pull" in this folder must get the released version, also when the folder was cloned from a test branch that has stopped.
# A folder with changes that aren't released is a developer's, and is left alone.
# The Community edition has no such branch, and Windows PowerShell stops at any error text from git.
if (git rev-parse --verify --quiet refs/remotes/origin/release) {
    git merge-base --is-ancestor HEAD refs/remotes/origin/release
    if ($LASTEXITCODE -eq 0 -and (git symbolic-ref --quiet --short HEAD)) { git branch --quiet --set-upstream-to=origin/release }
}
$global:LASTEXITCODE = 0
Write-Output "INSTALLED $exe"
if ($Setup) { Start-Process $exe "--setup `"$Setup`"" }
elseif (-not $NoStart) { Start-Process $exe }
