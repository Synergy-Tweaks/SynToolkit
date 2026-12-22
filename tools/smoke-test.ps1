<#
.SYNOPSIS
Starts SynToolkit, opens every page in the navigation menu and fails if any page does not open.

.DESCRIPTION
The script only selects menu items. It never presses a control on a page, so it changes no setting.
Some pages need administrator rights, so run it elevated.
#>
param(
    [Parameter(Mandatory)][string]$ExePath,
    [string]$LogOutput,
    [int]$StartupTimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]

[xml]$window = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot '..\SynToolkit\MainWindow.xaml')
$pages = @($window.SelectNodes("//*[local-name()='NavigationViewItem']") |
    ForEach-Object { $_.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') })
if ($pages.Count -eq 0) { throw 'No menu items were found in MainWindow.xaml.' }

if (Get-Process SynToolkit -ErrorAction SilentlyContinue) { throw 'Close SynToolkit before running this test.' }

$logs = Join-Path $env:LOCALAPPDATA 'SynToolkit\Logs'
$started = Get-Date
$failures = [System.Collections.Generic.List[string]]::new()

function Read-AppLog {
    $file = Get-ChildItem $logs -Filter *.log -ErrorAction SilentlyContinue |
        Where-Object CreationTime -ge $started | Sort-Object CreationTime | Select-Object -Last 1
    if (-not $file) { return @() }
    # The app keeps the file open, so share it for writing.
    $stream = [IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite')
    try { return @(([IO.StreamReader]::new($stream)).ReadToEnd() -split '\r?\n') } finally { $stream.Dispose() }
}

# The splash screen and the main window overlap for a moment, so look in every window of the app.
function Find-MenuItem([string]$name) {
    $byProcess = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $app.Id)
    $byName = [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, $name)
    foreach ($appWindow in $automation::RootElement.FindAll('Children', $byProcess)) {
        $item = $appWindow.FindFirst('Descendants', $byName)
        if ($item) { return $item }
    }
}

$app = Start-Process -FilePath $ExePath -PassThru
try {
    $deadline = $started.AddSeconds($StartupTimeoutSeconds)
    while (-not (Read-AppLog | Select-String -SimpleMatch 'HomePage loaded' -Quiet)) {
        if ($app.HasExited) { throw "SynToolkit exited during startup with code $($app.ExitCode)." }
        if ((Get-Date) -gt $deadline) { throw "The home page did not load within $StartupTimeoutSeconds seconds." }
        Start-Sleep -Milliseconds 250
    }
    Write-Host ("Home page loaded after {0:N1} s" -f ((Get-Date) - $started).TotalSeconds)

    foreach ($page in $pages) {
        $item = $null
        for ($attempt = 0; -not $item -and $attempt -lt 12; $attempt++) {
            $item = Find-MenuItem $page
            if (-not $item) { Start-Sleep -Milliseconds 250 }
        }
        if (-not $item) { $failures.Add("$page is missing from the menu."); continue }

        $selection = $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $selection.Select()
        Start-Sleep -Milliseconds 1000
        if ($app.HasExited) { throw "SynToolkit exited while opening $page with code $($app.ExitCode)." }

        # The app moves the selection back when a page cannot be opened.
        if ($selection.Current.IsSelected) { Write-Host "Opened $page" } else { $failures.Add("$page did not open.") }
    }

    # Give background loading on the last page time to fail.
    Start-Sleep -Seconds 2
    Read-AppLog | Where-Object { $_ -match 'Navigation to \S+ failed|Unhandled exception|\[FATAL\]' } |
        ForEach-Object { $failures.Add($_) }
}
catch {
    $failures.Add($_.Exception.Message)
}
finally {
    if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
    $log = Read-AppLog
    if ($LogOutput) { $log | Set-Content -LiteralPath $LogOutput -Encoding UTF8 }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL: $_" }
    $log | Select-Object -Last 40 | Write-Host
    exit 1
}
Write-Host "All $($pages.Count) pages opened."
exit 0
