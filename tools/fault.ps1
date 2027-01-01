<#
.SYNOPSIS
    Print the errors ShrinkRay has kept, with the messages its public issues leave out.

.DESCRIPTION
    With no id, lists them. With the id from an [Auto] issue's title, shows that one: the files it
    happened to, what the tools said and the stack.

.PARAMETER Id
    The eight characters at the end of an [Auto] issue's title.

.PARAMETER Data
    The data folder to read. Defaults to the installed app's.
#>
param(
    [string]$Id,
    [string]$Data = (Join-Path $env:LOCALAPPDATA "ShrinkRay")
)

$ErrorActionPreference = "Stop"

$path = Join-Path $Data "faults.json"
if (-not (Test-Path $path)) {
    Write-Host "No errors kept: there is no $path."
    exit 0
}

$faults = [IO.File]::ReadAllText($path) | ConvertFrom-Json
if (-not $Id) {
    $faults.PSObject.Properties | Sort-Object { $_.Value.lastSeen } -Descending | ForEach-Object {
        $e = $_.Value
        $issue = if ($e.issue) { "#$($e.issue)" } else { "no issue" }
        "{0}  {1,4}x  {2:yyyy-MM-dd HH:mm}  v{3}  {4}  {5}" -f $_.Name, $e.count, ([datetimeoffset]$e.lastSeen).LocalDateTime, $e.lastVersion, $issue, ((@($e.tool, $e.what, $e.where) -ne "") -join ", ")
    }
    exit 0
}

$found = $faults.$Id
if (-not $found) {
    Write-Host "No error $Id in $path."
    exit 1
}

$found | Select-Object * -ExcludeProperty messages, stack | Format-List | Out-String | ForEach-Object { $_.Trim() }
"`nLatest messages:"
$found.messages | ForEach-Object { "`n$_" }
if ($found.stack) { "`nStack:`n$($found.stack)" }
