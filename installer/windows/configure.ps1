<#
.SYNOPSIS
    Writes a branch node's configuration, creates its data directory, and locks
    both down. Run by the MSI; safe to run again by hand afterwards.

.DESCRIPTION
    THIS EXISTS BECAUSE AN MSI CANNOT WRITE A dotenv FILE. Windows Installer can
    write INI files and registry values, and the node reads neither: every
    setting it has is an environment variable, and EnvFile.cs reads them from a
    plain KEY=value file beside the executable. So one script, shipped into the
    install folder, called with the properties the installer collected.

    IT IS ALSO THE SUPPORTED WAY TO RECONFIGURE LATER. A branch that moves to a
    new cloud URL, or whose sync key is rotated, does not need the MSI again:

        powershell -ExecutionPolicy Bypass -File configure.ps1 `
            -InstallFolder "C:\Program Files\HKM Hospital Node" `
            -PeerUrl "https://hkm-hsm.com" -SyncKey "..."
        net stop hkm-hospital-kla && net start hkm-hospital-kla

    ANYTHING LEFT EMPTY KEEPS WHAT THE EXISTING FILE SAYS. That is not a
    convenience, it is what makes an UPGRADE work at all: a major upgrade runs
    msiexec with none of the original properties, so a script that wrote every
    value it was given would blank a working branch's identity on every patch.
#>
# THE SHORT ALIASES ARE FOR THE MSI, AND THEY ARE NOT DECORATION.
# CustomAction/@Target is capped at 255 characters and ICE03 fails the build
# above it. Spelled out, the installer's command line is 336 characters; with
# these aliases and $PSScriptRoot standing in for -InstallFolder it is 237, and
# the margin is 18. Adding another setting here means re-measuring that command
# in Package.wxs, not just adding a parameter.
#
# Aliases rather than renaming: the long names are what the documentation above
# uses and what a person types at a prompt. Aliases also bind EXACTLY, where
# PowerShell's prefix matching would silently rebind -C or -P if a parameter
# were ever renamed - and two of these carry a branch's identity and its key.
[CmdletBinding()]
param(
    # Defaults to the folder this script sits in, which under the MSI is
    # INSTALLFOLDER. Still settable by hand for a reconfiguration run.
    [string] $InstallFolder = $PSScriptRoot,

    [Alias('Root')][string] $DataRoot   = 'C:\ProgramData\HKM Hospital',
    [Alias('Id')]  [string] $BranchId   = '',
    [Alias('Code')][string] $BranchCode = '',
    [Alias('Url')] [string] $PeerUrl    = '',
    [Alias('Key')] [string] $SyncKey    = '',
    [Alias('Port')][string] $HttpPort   = '',
    [Alias('Bind')][string] $HttpBind   = ''
)

if ([string]::IsNullOrWhiteSpace($InstallFolder)) {
    throw 'InstallFolder is empty and $PSScriptRoot is unset. Pass -InstallFolder.'
}

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$envPath = Join-Path $InstallFolder '.env'

# ── What the file says today ────────────────────────────────────────────────
# Parsed the same way EnvFile.cs parses it, minus the quoting rules: this script
# only ever reads back values it wrote itself, and it writes them unquoted.
$existing = [ordered]@{}
if (Test-Path -LiteralPath $envPath) {
    foreach ($line in [System.IO.File]::ReadAllLines($envPath)) {
        $trimmed = $line.Trim()
        if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) { continue }
        $split = $trimmed.IndexOf('=')
        if ($split -lt 1) { continue }
        $existing[$trimmed.Substring(0, $split).Trim()] = $trimmed.Substring($split + 1).Trim()
    }
}

function Resolve-Setting {
    param([string] $Key, [string] $Given, [string] $Fallback = '')

    if (-not [string]::IsNullOrWhiteSpace($Given)) { return $Given.Trim() }
    if ($existing.Contains($Key)) { return [string]$existing[$Key] }
    return $Fallback
}

$dataRootValue = Resolve-Setting -Key '#DATAROOT' -Given $DataRoot -Fallback 'C:\ProgramData\HKM Hospital'

$settings = [ordered]@{
    'HMS_BRANCH_ID'      = Resolve-Setting 'HMS_BRANCH_ID'      $BranchId
    'HMS_BRANCH_CODE'    = Resolve-Setting 'HMS_BRANCH_CODE'    $BranchCode 'LOCAL'
    'HMS_SYNC_PEER_URL'  = Resolve-Setting 'HMS_SYNC_PEER_URL'  $PeerUrl
    'HMS_SYNC_KEY'       = Resolve-Setting 'HMS_SYNC_KEY'       $SyncKey
    'HMS_HTTP_PORT'      = Resolve-Setting 'HMS_HTTP_PORT'      $HttpPort '8787'
    'HMS_HTTP_BIND'      = Resolve-Setting 'HMS_HTTP_BIND'      $HttpBind 'loopback'
}

if ([string]::IsNullOrWhiteSpace($settings['HMS_BRANCH_ID'])) {
    throw ("No branch id was given and there is none in $envPath. " +
           "The node refuses to start without one, because a node with the wrong " +
           "identity pushes one branch's patients into another's records. " +
           "Re-run the installer and fill in the branch id, or pass " +
           "HMS_BRANCH_ID=<the id> on the msiexec command line.")
}

# ── Where the database and the logs live ────────────────────────────────────
$dataDir = Join-Path $dataRootValue 'data'
$logDir  = Join-Path $dataRootValue 'logs'
foreach ($dir in @($dataRootValue, $dataDir, $logDir)) {
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
}

$slug = ($settings['HMS_BRANCH_CODE']).ToLowerInvariant() -replace '[^a-z0-9]+', '-'
$slug = $slug.Trim('-')
if ([string]::IsNullOrWhiteSpace($slug)) { $slug = 'local' }

$settings['HMS_DB_PATH'] = Join-Path $dataDir ("$slug.sqlite")
$settings['HMS_LOG_DIR'] = $logDir

# ── Write it ────────────────────────────────────────────────────────────────
# NO BOM. EnvFile.cs strips one from the first line because a Windows editor
# puts it there, but relying on that from the installer would mean the one file
# we generate ourselves needs the one workaround we wrote for other people.
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('# Written by the HKM Hospital branch node installer. Safe to edit.')
$lines.Add('# Re-run configure.ps1 to change these, then restart the service.')
$lines.Add('#')
$lines.Add('# This file holds HMS_SYNC_KEY, which is what authenticates this branch')
$lines.Add('# to the cloud. Its permissions are set below to SYSTEM and the local')
$lines.Add('# administrators only. Keep it that way, and never copy it to a share.')
$lines.Add('')
foreach ($key in $settings.Keys) {
    $lines.Add("$key=$($settings[$key])")
}

[System.IO.File]::WriteAllText(
    $envPath,
    [string]::Join("`r`n", $lines) + "`r`n",
    (New-Object System.Text.UTF8Encoding($false)))

# ── Shut the file ───────────────────────────────────────────────────────────
# PROGRAM FILES IS READABLE BY EVERY ACCOUNT ON THE MACHINE. That is correct for
# a program and wrong for a credential, and EnvFile.cs's own exposure warning is
# POSIX-only, so on Windows nothing would ever say so. Inheritance off, then two
# principals back on by SID so this works on a non-English Windows, where the
# group is not called "Administrators".
& icacls.exe $envPath /inheritance:r                 | Out-Null
& icacls.exe $envPath /grant:r '*S-1-5-18:(F)'       | Out-Null
& icacls.exe $envPath /grant:r '*S-1-5-32-544:(F)'   | Out-Null

Write-Output "Configured $envPath"
Write-Output "  branch   $($settings['HMS_BRANCH_CODE']) ($($settings['HMS_BRANCH_ID']))"
Write-Output "  database $($settings['HMS_DB_PATH'])"
Write-Output "  logs     $($settings['HMS_LOG_DIR'])"
Write-Output "  console  http://127.0.0.1:$($settings['HMS_HTTP_PORT'])/"
if ([string]::IsNullOrWhiteSpace($settings['HMS_SYNC_KEY']) -or
    [string]::IsNullOrWhiteSpace($settings['HMS_SYNC_PEER_URL'])) {
    Write-Output "  cloud    NOT configured — this node will serve, but it will not sync and nobody can sign in."
}
