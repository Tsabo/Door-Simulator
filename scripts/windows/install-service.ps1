<#
.SYNOPSIS
    Installs DoorSim as a Windows service.

.DESCRIPTION
    Registers DoorSim.exe (from the folder this script lives in, or -InstallDir) with the Service
    Control Manager, sets it to start automatically with restart-on-failure, optionally opens the
    web UI port in Windows Firewall, and starts it. Run from an elevated PowerShell prompt.

    Data (cards.db, logs\) lives in %ProgramData%\DoorSim unless -DataDirectory is given.
    Settings overrides go in appsettings.Production.json next to DoorSim.exe.

.PARAMETER InstallDir
    Folder containing DoorSim.exe. Defaults to the folder this script is in.

.PARAMETER ServiceName
    Service name. Default: DoorSim.

.PARAMETER DataDirectory
    Override the data root (sets DOORSIM_DATA_DIR for the service).

.PARAMETER Port
    Web UI port, used for the firewall rule only. The listening address itself comes from the
    "Urls" setting in appsettings.json. Default: 5000.

.PARAMETER OpenFirewall
    Add an inbound Windows Firewall rule for -Port so other machines can reach the web UI.

.PARAMETER Credential
    Run the service as this account instead of LocalSystem.

.PARAMETER NoStart
    Register the service but do not start it.

.EXAMPLE
    .\install-service.ps1 -OpenFirewall
#>
#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallDir = $PSScriptRoot,
    [string]$ServiceName = 'DoorSim',
    [string]$DataDirectory,
    [ValidateRange(1, 65535)][int]$Port = 5000,
    [switch]$OpenFirewall,
    [pscredential]$Credential,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated (Administrator) PowerShell prompt.'
}

$exe = Join-Path (Resolve-Path $InstallDir) 'DoorSim.exe'
if (-not (Test-Path $exe)) {
    throw "DoorSim.exe not found in '$InstallDir'."
}

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    throw "Service '$ServiceName' already exists. Run uninstall-service.ps1 first (your data is kept)."
}

# Quoted so a path with spaces survives the SCM's command-line parsing.
$params = @{
    Name           = $ServiceName
    BinaryPathName = "`"$exe`""
    DisplayName    = 'DoorSim access-control simulator'
    Description    = 'DoorSim access-control reader/door simulator (OSDP, Wiegand, Modbus).'
    StartupType    = 'Automatic'
}
if ($Credential) { $params.Credential = $Credential }

if ($PSCmdlet.ShouldProcess($ServiceName, 'Install service')) {
    New-Service @params | Out-Null

    # Restart after 2s, 5s, then 30s; reset the failure counter after a day.
    & sc.exe failure $ServiceName reset= 86400 actions= restart/2000/restart/5000/restart/30000 | Out-Null
    & sc.exe failureflag $ServiceName 1 | Out-Null

    if ($DataDirectory) {
        New-Item -ItemType Directory -Force -Path $DataDirectory | Out-Null
        $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName"
        Set-ItemProperty -Path $key -Name Environment -Type MultiString -Value @("DOORSIM_DATA_DIR=$DataDirectory")
    }

    if ($OpenFirewall) {
        $rule = "DoorSim web UI (TCP $Port)"
        if (-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue)) {
            New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow `
                -Protocol TCP -LocalPort $Port -Program $exe | Out-Null
        }
    }

    if (-not $NoStart) {
        Start-Service -Name $ServiceName
    }
}

$data = if ($DataDirectory) { $DataDirectory } else { Join-Path $env:ProgramData 'DoorSim' }
Write-Host "Installed service '$ServiceName'."
Write-Host "  Web UI : http://localhost:$Port"
Write-Host "  Data   : $data"
Write-Host "Note: an OSDP-over-IP door set to 'wait for the panel to connect' needs its TCP port allowed in the firewall too."
