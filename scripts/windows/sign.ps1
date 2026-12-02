#Requires -Version 5.1
<#
.SYNOPSIS
    Authenticode-sign DoorSim's Windows binaries and scripts with the Certum certificate.

.DESCRIPTION
    Signs every DoorSim* exe/dll under -Path, any other exe/dll there that has no valid signature,
    and every .ps1 under -Path. Already-signed third-party files (the .NET runtime, Microsoft
    packages, ...) keep their publisher's signature. Then fails if DoorSim.exe is not validly signed.

    The certificate is selected by its SHA1 thumbprint from CERTUM_KEY_ID (or -Thumbprint). It lives
    in Certum's cloud, so SimplySign Desktop must be logged in for it to appear in the certificate
    store. Every signature is SHA-256 with an RFC 3161 timestamp. See docs/CODE_SIGNING.md.

.EXAMPLE
    $env:CERTUM_KEY_ID = '<thumbprint>'
    .\scripts\windows\sign.ps1 -Path dist\stage\doorsim-1.2.3-win-x64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,

    [string]$Thumbprint = $env:CERTUM_KEY_ID,

    [string]$TimestampUrl = 'http://time.certum.pl'
)

$ErrorActionPreference = 'Stop'

$description = 'Door Simulator'
$descriptionUrl = 'https://github.com/Tsabo/Door-Simulator'

if (-not $Thumbprint) {
    throw 'No certificate thumbprint: set CERTUM_KEY_ID or pass -Thumbprint.'
}
if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
    throw "Directory not found: $Path"
}

# Newest x64 signtool from the Windows 10/11 SDK
function Find-SignTool {
    $kitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $tool = Get-ChildItem -Path $kitsBin -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
        Where-Object { Test-Path -LiteralPath $_ } |
        Select-Object -First 1
    if (-not $tool) { throw "signtool.exe not found under ${kitsBin}: install the Windows SDK" }
    return $tool
}

function Test-Signed([string]$file) {
    & $script:signTool verify /pa /q $file *> $null
    return $LASTEXITCODE -eq 0
}

function Invoke-Sign([string]$file) {
    $signArgs = @('sign', '/sha1', $Thumbprint, '/fd', 'sha256', '/tr', $TimestampUrl, '/td', 'sha256',
                  '/d', $description, '/du', $descriptionUrl, $file)
    # The SimplySign session or the timestamp server occasionally refuses a request; one retry covers it
    & $script:signTool @signArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Signing $(Split-Path $file -Leaf) failed (exit $LASTEXITCODE), retrying..."
        Start-Sleep -Seconds 5
        & $script:signTool @signArgs
        if ($LASTEXITCODE -ne 0) { throw "Signing $file failed (exit $LASTEXITCODE)" }
    }
    Write-Host "Signed: $(Split-Path $file -Leaf)"
}

$script:signTool = Find-SignTool
Write-Host "Signing with $script:signTool"

$binaries = Get-ChildItem -LiteralPath $Path -Recurse -File -Include '*.exe', '*.dll' |
    Where-Object { $_.Name -like 'DoorSim*' -or -not (Test-Signed $_.FullName) }
$scripts = Get-ChildItem -LiteralPath $Path -Recurse -File -Include '*.ps1'
$toSign = @($binaries) + @($scripts)

foreach ($file in $toSign) {
    Invoke-Sign $file.FullName
}
Write-Host "Signed $($toSign.Count) files"

# Fail loudly rather than ship an unsigned release when signing was asked for
$app = Join-Path $Path 'DoorSim.exe'
if (-not (Test-Signed $app)) { throw "DoorSim.exe is not validly signed" }
Write-Host 'Verified signature: DoorSim.exe'
