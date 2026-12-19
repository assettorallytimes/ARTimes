<#
.SYNOPSIS
Takes the README screenshots of ARTimes from start to end, on made-up data.

.DESCRIPTION
On Windows, from any folder:

  powershell -ExecutionPolicy Bypass -File tools\shoot-readme.ps1

It runs as administrator, for Live captures only then: from a PowerShell that is
not, it asks Windows once (the UAC prompt) and goes on in a new window, which
stays open at the end. Home and Rallies are still shot without the rights, as a
player sees them (ARTimes started through Explorer); Live with them. In order, it:
  1. writes a demo folder (C:\artimes-demo by default): ARTimes' settings, the key
     of the demo site, a save and a library of rallies, by the opt-in test
     DemoFolderTests;
  2. starts the demo site (tools/FakeSite --demo: made-up rallies, starting from
     now) on http://localhost:5199;
  3. publishes ARTimes built for that site into the demo folder, stamped 0.0.0 so
     that the screenshots name no version;
  4. clicks its way to each view (Windows UI Automation: the screens, tabs and
     rallies by their names) and saves the window with tools\shoot-window.ps1:
       docs\screenshots\home.png       Home, To host, "Alsace by Night" picked
       docs\screenshots\home-join.png  Home, I'm taking part, "Monte-Carlo Thursday"
       docs\screenshots\rallies.png    Rallies, "Alsace tarmac" of the library picked
       docs\screenshots\live.png       Live, as it opens
  5. closes ARTimes, stops the demo site and deletes the demo folder (-Keep
     leaves it).

Should Windows ask whether ARTimes may use the network (firewall) when Live
opens, answer, then run the script again: the prompt may cover the shot.
Nothing comes from a real account or save. Close any other ARTimes first: a second
one hands over to the open one, which would show its own account; the script stops
if one is open. Leave the mouse alone while it runs: the window must stay in front.
To shoot one view by hand instead, see tools\shoot-window.ps1.

.PARAMETER Folder
The demo folder: empty, missing, or one this script wrote before. A short path
outside the user profile, which would show the Windows account name.

.PARAMETER Size
Width and height of the window, in the app's units.

.PARAMETER Keep
Leave the demo folder, ARTimes and the demo site as they are at the end, to look
at a view again.
#>
[CmdletBinding()]
param(
    [string] $Folder = 'C:\artimes-demo',
    [int[]] $Size = @(1200, 800),
    [switch] $Keep
)
$ErrorActionPreference = 'Stop'

# Live captures as administrator only: once, the same script again, elevated.
$identity = [System.Security.Principal.WindowsPrincipal][System.Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # -Command, not -File: -File would hand -Size over as one string, not two numbers
    function Quote([string] $text) { "'" + $text.Replace("'", "''") + "'" }
    $call = "& $(Quote $PSCommandPath) -Folder $(Quote $Folder) -Size $($Size -join ',')"
    if ($Keep) { $call += ' -Keep' }
    Start-Process (Get-Process -Id $PID).Path -Verb RunAs `
        -ArgumentList '-NoExit', '-ExecutionPolicy', 'Bypass', '-Command', "`"$call`""
    Write-Host 'Going on as administrator in a new window.'
    return
}

$repo = Split-Path -Parent $PSScriptRoot
$port = 5199
$shots = Join-Path $repo 'docs\screenshots'

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class ShotCursor
{
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
}
'@

function Step($text) { Write-Host "== $text" -ForegroundColor Cyan }

function Invoke-Checked([string] $what, [scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

function Test-Port([int] $number) {
    $client = New-Object System.Net.Sockets.TcpClient
    try { $client.Connect('localhost', $number); return $true }
    catch { return $false }
    finally { $client.Dispose() }
}

# -- UI Automation: the WPF names (x:Name) are the AutomationIds ---------------

$tree = [System.Windows.Automation.TreeScope]::Descendants

function Find-Element($root, [string] $automationId, [int] $seconds = 30) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    $until = (Get-Date).AddSeconds($seconds)
    do {
        $found = $root.FindFirst($tree, $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $until)
    throw "ARTimes shows no '$automationId' after $seconds s."
}

function Select-Element($element) {
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
    Start-Sleep -Milliseconds 400
}

# The item of a list whose text holds $text (its name, or one of its texts).
function Select-ListItem($root, [string] $listId, [string] $text, [int] $seconds = 30) {
    $itemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $textCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $text)
    $until = (Get-Date).AddSeconds($seconds)
    do {
        $list = Find-Element $root $listId $seconds
        foreach ($item in $list.FindAll([System.Windows.Automation.TreeScope]::Children, $itemCondition)) {
            if ($item.Current.Name -like "*$text*" -or $item.FindFirst($tree, $textCondition)) {
                try { $item.SetFocus() } catch { }
                Select-Element $item
                return
            }
        }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $until)
    throw "No '$text' in $listId after $seconds s."
}

# ARTimes from the demo folder, and its window. -Elevated: as this script, administrator;
# otherwise through Explorer, which starts it without the rights.
function Start-ARTimes([switch] $Elevated) {
    $exe = Join-Path $Folder 'ARTimes.exe'
    if ($Elevated) { Start-Process $exe | Out-Null }
    else { Start-Process explorer.exe -ArgumentList "`"$exe`"" | Out-Null }
    $until = (Get-Date).AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 250
        $process = Get-Process ARTimes -ErrorAction SilentlyContinue |
            Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if ($process) { return $process }
    } while ((Get-Date) -lt $until)
    throw 'The ARTimes window did not open.'
}

function Stop-ARTimes($process) {
    if (-not $process -or $process.HasExited) { return }
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(10000)) { Stop-Process -Id $process.Id -Force }
}

function Save-Shot([string] $name) {
    # the pointer off the window: no hover, no tooltip in the shot
    [ShotCursor]::SetCursorPos(0, 0) | Out-Null
    Start-Sleep -Milliseconds 600
    & (Join-Path $PSScriptRoot 'shoot-window.ps1') (Join-Path $shots $name) -Size $Size
}

# -- 0. Nothing in the way -----------------------------------------------------

if (Get-Process ARTimes -ErrorAction SilentlyContinue) {
    throw 'An ARTimes is open: close it first (a second one would hand over to it).'
}
if (Test-Port $port) { throw "Port $port is taken: stop the fake site running on it first." }
if ((Test-Path $Folder) -and (Get-ChildItem -Force $Folder | Select-Object -First 1) `
        -and -not (Test-Path (Join-Path $Folder '.artimes-demo'))) {
    throw "$Folder is neither empty nor a demo folder written before: pick another -Folder."
}
New-Item -ItemType Directory -Force $shots | Out-Null

$site = $null
$app = $null
$done = $false
try {
    # -- 1. The demo folder ---------------------------------------------------
    Step "Demo folder $Folder"
    New-Item -ItemType Directory -Force $Folder | Out-Null
    $env:ARTIMES_DEMO = $Folder
    try {
        Invoke-Checked 'The demo folder test' {
            dotnet test (Join-Path $repo 'tests\ARTimes.Tests') -c Release --filter DemoFolderTests -nologo
        }
    }
    finally { Remove-Item Env:ARTIMES_DEMO -ErrorAction SilentlyContinue }
    if (-not (Test-Path (Join-Path $Folder 'account.key'))) {
        throw 'The demo folder test was skipped: no account.key written.'
    }

    # -- 2. The demo site -----------------------------------------------------
    Step 'Demo site'
    $siteProject = Join-Path $repo 'tools\FakeSite'
    Invoke-Checked 'The fake site build' { dotnet build $siteProject -c Release -nologo }
    $siteExe = Join-Path $siteProject 'bin\Release\net10.0\FakeSite.exe'
    $site = Start-Process $siteExe -ArgumentList '--demo', '--port', $port -PassThru -WindowStyle Minimized
    $until = (Get-Date).AddSeconds(20)
    while (-not (Test-Port $port)) {
        if ($site.HasExited -or (Get-Date) -gt $until) { throw 'The demo site did not start.' }
        Start-Sleep -Milliseconds 250
    }

    # -- 3. ARTimes for that site ---------------------------------------------
    Step 'ARTimes'
    # stamped 0.0.0, not a version nor a commit: the screenshots hold until the views
    # themselves change; the demo settings keep it from looking for updates
    Invoke-Checked 'The publish of ARTimes' {
        dotnet publish (Join-Path $repo 'src\ARTimes\ARTimes.csproj') -c Release -r win-x64 --no-self-contained `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            "-p:SiteUrl=http://localhost:$port" "-p:Version=0.0.0" -o $Folder -nologo
    }

    # -- 4. The shots ---------------------------------------------------------
    $app = Start-ARTimes
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)

    Step 'Home, To host'
    Select-Element (Find-Element $window 'NavHome')
    Select-Element (Find-Element $window 'HostTab')
    Select-ListItem $window 'HostList' 'Alsace by Night'
    Save-Shot 'home.png'

    Step "Home, I'm taking part"
    Select-Element (Find-Element $window 'JoinTab')
    Select-ListItem $window 'JoinList' 'Monte-Carlo Thursday'
    Save-Shot 'home-join.png'

    Step 'Rallies'
    Select-Element (Find-Element $window 'NavRallies')
    Select-ListItem $window 'ListLibrary' 'Alsace tarmac'
    Save-Shot 'rallies.png'

    Step 'Live (ARTimes as administrator)'
    Stop-ARTimes $app
    $app = Start-ARTimes -Elevated
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    Select-Element (Find-Element $window 'NavLive')
    Find-Element $window 'AdvancedSwitch' | Out-Null   # the Live screen itself, not the one asking for the rights
    Start-Sleep -Seconds 1
    Save-Shot 'live.png'

    $done = $true
    Write-Host "Screenshots in $shots" -ForegroundColor Green
}
finally {
    # -- 5. Put everything away -----------------------------------------------
    if (-not $Keep) {
        Stop-ARTimes $app
        if ($site -and -not $site.HasExited) { Stop-Process -Id $site.Id -Force }
        if ($done -and (Test-Path (Join-Path $Folder '.artimes-demo'))) {
            Remove-Item -Recurse -Force $Folder
        }
    }
    elseif ($site) {
        Write-Host "Kept: ARTimes, the demo site (process $($site.Id)) and $Folder." -ForegroundColor Yellow
    }
}
