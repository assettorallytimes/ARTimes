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
     and with -Guide, the views of the players' guide, each with a .json beside it
     that gives where its marked controls are, in pixels of the shot:
       settings.png   Settings, the key of the account
       practice.png   Home, I'm taking part, "Monte-Carlo Thursday" written into the
                      offline Rally Weekend of the demo save (Practice offline)
       witness.png    Home, the same rally captured as witness (as administrator)
     home.png and home-join.png then get their .json too;
  5. closes ARTimes, stops the demo site and deletes the demo folder (-Keep
     leaves it).

With -Guide, close the game first: Practice offline writes nothing while it runs
(it writes into the demo save only, never the game's own). Should Windows ask
whether ARTimes may use the network (firewall) when Live opens, answer, then run
the script again: the prompt may cover the shot.
Nothing comes from a real account or save. Close any other ARTimes first: a second
one hands over to the open one, which would show its own account; the script stops
if one is open. Leave the mouse alone while it runs: the window must stay in front.
To shoot one view by hand instead, see tools\shoot-window.ps1.

The README shots are in English. In French, and for the guide, give a folder of
their own, outside docs\screenshots:

  powershell -ExecutionPolicy Bypass -File tools\shoot-readme.ps1 -Language fr -Guide -Output ..\guide\fr

.PARAMETER Folder
The demo folder: empty, missing, or one this script wrote before (written anew).
A short path outside the user profile, which would show the Windows account name.

.PARAMETER Size
Width and height of the window, in the app's units.

.PARAMETER Language
The language of ARTimes in the shots: en (the README's) or fr.

.PARAMETER Output
The folder the shots go to: docs\screenshots by default, needed for another
language or with -Guide.

.PARAMETER Guide
Also shoot the views of the players' guide (Settings, Practice offline, Capture as
witness).

.PARAMETER Keep
Leave the demo folder, ARTimes and the demo site as they are at the end, to look
at a view again.
#>
[CmdletBinding()]
param(
    [string] $Folder = 'C:\artimes-demo',
    [int[]] $Size = @(1200, 800),
    [ValidateSet('en', 'fr')] [string] $Language = 'en',
    [string] $Output = '',
    [switch] $Guide,
    [switch] $Keep
)
$ErrorActionPreference = 'Stop'

# the README shots stay English, and hold the README's views only
if (-not $Output) {
    if ($Language -ne 'en' -or $Guide) { throw 'With -Language fr or -Guide, give -Output: a folder outside docs\screenshots.' }
    $Output = Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\screenshots'
}
# from here on, not relative: the elevated window starts in another folder
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)

# Live captures as administrator only: once, the same script again, elevated.
$identity = [System.Security.Principal.WindowsPrincipal][System.Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # -Command, not -File: -File would hand -Size over as one string, not two numbers
    function Quote([string] $text) { "'" + $text.Replace("'", "''") + "'" }
    $call = "& $(Quote $PSCommandPath) -Folder $(Quote $Folder) -Size $($Size -join ',')" `
        + " -Language $Language -Output $(Quote $Output)"
    if ($Guide) { $call += ' -Guide' }
    if ($Keep) { $call += ' -Keep' }
    Start-Process (Get-Process -Id $PID).Path -Verb RunAs `
        -ArgumentList '-NoExit', '-ExecutionPolicy', 'Bypass', '-Command', "`"$call`""
    Write-Host 'Going on as administrator in a new window.'
    return
}

$repo = Split-Path -Parent $PSScriptRoot
$port = 5199
$shots = $Output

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
                return $item
            }
        }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $until)
    throw "No '$text' in $listId after $seconds s."
}

function Invoke-Element($element) {
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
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

# The demo folder, its marker last: a file still held (the exe of an ARTimes just
# ended, which Windows lets go of a little later) leaves it a demo folder, to delete
# on the next try or run, never one this script would refuse.
function Remove-DemoFolder {
    $marker = Join-Path $Folder '.artimes-demo'
    for ($try = 1; ; $try++) {
        try {
            Get-ChildItem -Force $Folder | Where-Object { $_.FullName -ne $marker } |
                Remove-Item -Recurse -Force
            Remove-Item -Recurse -Force $Folder
            return
        }
        catch { if ($try -ge 10) { throw }; Start-Sleep -Milliseconds 500 }
    }
}

function Stop-ARTimes($process) {
    if (-not $process -or $process.HasExited) { return }
    $process.CloseMainWindow() | Out-Null
    # a rally under way (the guide's witness) asks first: then it is ended by force
    if (-not $process.WaitForExit(10000)) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit(10000) | Out-Null
    }
}

# $marks: name -> control, whose place in the shot goes into a .json beside it.
function Save-Shot([string] $name, [System.Collections.IDictionary] $marks = $null) {
    # the pointer off the window: no hover, no tooltip in the shot
    [ShotCursor]::SetCursorPos(0, 0) | Out-Null
    Start-Sleep -Milliseconds 600
    & (Join-Path $PSScriptRoot 'shoot-window.ps1') (Join-Path $shots $name) -Size $Size
    if (-not $marks) { return }
    # shoot-window.ps1 left this process in physical pixels, as the shot: the
    # controls from the window's visible top-left corner
    $bounds = [ShotWindow]::Bounds($app.MainWindowHandle)
    $places = [ordered]@{}
    foreach ($key in $marks.Keys) {
        $r = $marks[$key].Current.BoundingRectangle
        $places[$key] = @([int]($r.X - $bounds.Left), [int]($r.Y - $bounds.Top), [int]$r.Width, [int]$r.Height)
    }
    $json = [ordered]@{ width = $bounds.Right - $bounds.Left; height = $bounds.Bottom - $bounds.Top; marks = $places }
    $json | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $shots ([IO.Path]::ChangeExtension($name, '.json')))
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
    # one left by an earlier run starts over: a rally it launched would come back
    if (Test-Path (Join-Path $Folder '.artimes-demo')) { Remove-DemoFolder }
    New-Item -ItemType Directory -Force $Folder | Out-Null
    $env:ARTIMES_DEMO = $Folder
    $env:ARTIMES_DEMO_LANGUAGE = $Language
    try {
        Invoke-Checked 'The demo folder test' {
            dotnet test (Join-Path $repo 'tests\ARTimes.Tests') -c Release --filter DemoFolderTests -nologo
        }
    }
    finally { Remove-Item Env:ARTIMES_DEMO, Env:ARTIMES_DEMO_LANGUAGE -ErrorAction SilentlyContinue }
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
    $hostTab = Find-Element $window 'HostTab'
    Select-Element $hostTab
    $hostItem = Select-ListItem $window 'HostList' 'Alsace by Night'
    if ($Guide) {
        Save-Shot 'home.png' ([ordered]@{
            home = Find-Element $window 'NavHome'; tab = $hostTab; rally = $hostItem
            launch = Find-Element $window 'MainActionBtn' })
    }
    else { Save-Shot 'home.png' }

    Step "Home, I'm taking part"
    $joinTab = Find-Element $window 'JoinTab'
    Select-Element $joinTab
    $joinItem = Select-ListItem $window 'JoinList' 'Monte-Carlo Thursday'
    if ($Guide) {
        Save-Shot 'home-join.png' ([ordered]@{
            home = Find-Element $window 'NavHome'; tab = $joinTab; rally = $joinItem
            witness = Find-Element $window 'MainActionBtn'; practice = Find-Element $window 'PracticeBtn' })

        Step 'Guide: Practice offline'
        Invoke-Element (Find-Element $window 'PracticeBtn')
        # its message once written; a dialog instead (the game running...) stops here
        $message = Find-Element $window 'ActionMessage' 20
        Save-Shot 'practice.png' ([ordered]@{ practice = Find-Element $window 'PracticeBtn'; message = $message })

        Step 'Guide: Settings'
        Select-Element (Find-Element $window 'NavSettings')
        Save-Shot 'settings.png' ([ordered]@{
            settings = Find-Element $window 'NavSettings'; key = Find-Element $window 'KeyBox'
            verify = Find-Element $window 'VerifyKeyBtn' })
    }
    else { Save-Shot 'home-join.png' }

    Step 'Rallies'
    Select-Element (Find-Element $window 'NavRallies')
    Select-ListItem $window 'ListLibrary' 'Alsace tarmac' | Out-Null
    Save-Shot 'rallies.png'

    Step 'Live (ARTimes as administrator)'
    Stop-ARTimes $app
    $app = Start-ARTimes -Elevated
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    Select-Element (Find-Element $window 'NavLive')
    Find-Element $window 'AdvancedSwitch' | Out-Null   # the Live screen itself, not the one asking for the rights
    Start-Sleep -Seconds 1
    Save-Shot 'live.png'

    if ($Guide) {
        Step 'Guide: Capture as witness (ARTimes as administrator)'
        Select-Element (Find-Element $window 'NavHome')
        Select-Element (Find-Element $window 'JoinTab')
        Select-ListItem $window 'JoinList' 'Monte-Carlo Thursday' | Out-Null
        Invoke-Element (Find-Element $window 'MainActionBtn')
        # the card of the run, at the top of Home, once the capture runs
        $stop = Find-Element $window 'RunStopBtn' 60
        Start-Sleep -Seconds 2
        Save-Shot 'witness.png' ([ordered]@{
            witness = Find-Element $window 'MainActionBtn'; label = Find-Element $window 'RunLabel'
            name = Find-Element $window 'RunName'; state = Find-Element $window 'RunState'; stop = $stop })
    }

    $done = $true
    Write-Host "Screenshots in $shots" -ForegroundColor Green
}
finally {
    # -- 5. Put everything away -----------------------------------------------
    if (-not $Keep) {
        Stop-ARTimes $app
        if ($site -and -not $site.HasExited) { Stop-Process -Id $site.Id -Force }
        if ($done -and (Test-Path (Join-Path $Folder '.artimes-demo'))) {
            Remove-DemoFolder
        }
    }
    elseif ($site) {
        Write-Host "Kept: ARTimes, the demo site (process $($site.Id)) and $Folder." -ForegroundColor Yellow
    }
}
