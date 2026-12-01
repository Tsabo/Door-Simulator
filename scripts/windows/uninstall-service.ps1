<#
.SYNOPSIS
    Removes the DoorSim Windows service. Data in %ProgramData%\DoorSim is left in place.

.PARAMETER ServiceName
    Service name. Default: DoorSim.

.PARAMETER RemoveFirewallRules
    Also delete firewall rules created by install-service.ps1 (named "DoorSim web UI ...").
#>
#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$ServiceName = 'DoorSim',
    [switch]$RemoveFirewallRules
)

$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated (Administrator) PowerShell prompt.'
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $service) {
    Write-Host "Service '$ServiceName' is not installed."
}
elseif ($PSCmdlet.ShouldProcess($ServiceName, 'Stop and remove service')) {
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed with exit code $LASTEXITCODE." }
    Write-Host "Removed service '$ServiceName'."
}

if ($RemoveFirewallRules) {
    Get-NetFirewallRule -DisplayName 'DoorSim web UI*' -ErrorAction SilentlyContinue |
        Remove-NetFirewallRule
}

Write-Host "Data in $(Join-Path $env:ProgramData 'DoorSim') was not touched."
