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
            -PeerUrl "https://redsea.hkm-hsm.com" -SyncKey "..."
        net stop hkm-hospital-kla && net start hkm-hospital-kla

    ANYTHING LEFT EMPTY KEEPS WHAT THE EXISTING FILE SAYS. That is not a
    convenience, it is what makes an UPGRADE work at all: a major upgrade runs
    msiexec with none of the original properties, so a script that wrote every
    value it was given would blank a working branch's identity on every patch.
#>
# THE SHORT ALIASES ARE FOR THE MSI, AND THEY ARE NOT DECORATION.
# CustomAction/@Target is capped at 255 characters and ICE03 fails the build
# above it. Spelled out, the installer's command line is 336 characters; with
# these aliases and $PSScriptRoot standing in for -InstallFolder it is 239, and
# the margin is 16. Adding another setting here means re-measuring that command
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
    # NOT DEFAULTED HERE: under `powershell.exe -File` on Windows PowerShell 5.1
    # $PSScriptRoot is still empty while the param block is evaluated, so a
    # default of $PSScriptRoot made every MSI install fail. Resolved below.
    [string] $InstallFolder = '',

    # EMPTY, LIKE THE REST. It used to default to the ProgramData path here,
    # which meant a reconfiguration run that did not name -Root moved a branch's
    # database back to the default location - silently, because the node then
    # opened a new empty file rather than failing. Empty now means "keep where
    # it is", worked out from the HMS_DB_PATH already in .env.
    [Alias('Root')][string] $DataRoot   = '',
    [Alias('Id')]  [string] $BranchId   = '',
    [Alias('Code')][string] $BranchCode = '',
    [Alias('Url')] [string] $PeerUrl    = '',
    [Alias('Key')] [string] $SyncKey    = '',
    [Alias('Port')][string] $HttpPort   = '',
    [Alias('Bind')][string] $HttpBind   = ''
)

if ([string]::IsNullOrWhiteSpace($InstallFolder)) { $InstallFolder = $PSScriptRoot }
if ([string]::IsNullOrWhiteSpace($InstallFolder) -and $MyInvocation.MyCommand.Path) {
    $InstallFolder = Split-Path -Parent $MyInvocation.MyCommand.Path
}
if ([string]::IsNullOrWhiteSpace($InstallFolder)) {
    throw 'InstallFolder is empty and the script folder could not be found. Pass -InstallFolder.'
}

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$envPath = Join-Path $InstallFolder '.env'

# -- What the file says today ------------------------------------------------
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

# -- Where the data root is, when nobody says --------------------------------
# THIS USED TO READ Resolve-Setting -Key '#DATAROOT', WHICH COULD NEVER MATCH.
# The parser above skips every line beginning with '#', so no key called
# '#DATAROOT' can exist in $existing and that arm was dead: the answer always
# came from the parameter, which always had a value. It looked like a read-back
# and was not one.
#
# There is no HMS_DATA_ROOT in .env to read - the root is not a setting the node
# has, it is the directory the two settings it does have are built from. So it
# comes back out of HMS_DB_PATH, which is <root>\data\<slug>.sqlite: two parents
# up is the root this branch has actually been using.
$dataRootValue = $DataRoot.Trim()
if ([string]::IsNullOrWhiteSpace($dataRootValue) -and $existing.Contains('HMS_DB_PATH')) {
    $recordedDataDir = Split-Path -Parent ([string]$existing['HMS_DB_PATH'])
    if (-not [string]::IsNullOrWhiteSpace($recordedDataDir)) {
        $dataRootValue = Split-Path -Parent $recordedDataDir
    }
}
if ([string]::IsNullOrWhiteSpace($dataRootValue)) {
    $dataRootValue = 'C:\ProgramData\HKM Hospital'
}

# THE FALLBACKS IN THIS TABLE ARE NOW THE ONLY COPY OF THE DEFAULTS.
# Package.wxs used to declare LOCAL, 8787, loopback and the production URL as
# MSI property defaults as well; four of those are gone, because an installer
# default is indistinguishable from an operator's answer and so blanked a
# working branch on every upgrade. 8787 and loopback stay there too, because
# the Start-menu shortcut needs a port at install time - those two are declared
# in both places on purpose, and the pair must be changed together.
#
# THE CLOUD ADDRESS HAS NO DEFAULT AT ALL. It used to fall back to
# https://hkm-hsm.com, which is the PLATFORM's address, not a hospital's: the
# cloud serves each hospital on its own host (redsea.hkm-hsm.com), and every
# sign-in against the platform fails with a 500. Empty means unpaired, which
# the node reports in so many words, and its setup screen can pair it later.
$settings = [ordered]@{
    'HMS_BRANCH_ID'      = Resolve-Setting 'HMS_BRANCH_ID'      $BranchId
    'HMS_BRANCH_CODE'    = Resolve-Setting 'HMS_BRANCH_CODE'    $BranchCode 'LOCAL'
    'HMS_SYNC_PEER_URL'  = Resolve-Setting 'HMS_SYNC_PEER_URL'  $PeerUrl
    'HMS_SYNC_KEY'       = Resolve-Setting 'HMS_SYNC_KEY'       $SyncKey
    'HMS_HTTP_PORT'      = Resolve-Setting 'HMS_HTTP_PORT'      $HttpPort   '8787'
    'HMS_HTTP_BIND'      = Resolve-Setting 'HMS_HTTP_BIND'      $HttpBind   'loopback'
}

if ([string]::IsNullOrWhiteSpace($settings['HMS_BRANCH_ID'])) {
    throw ("No branch id was given and there is none in $envPath. " +
           "The node refuses to start without one, because a node with the wrong " +
           "identity pushes one branch's patients into another's records. " +
           "Re-run the installer and fill in the branch id, or pass " +
           "HMS_BRANCH_ID=<the id> on the msiexec command line.")
}

# THE SAME SHAPE CHECK THE BRANCH PAGE RUNS (CustomActions\BranchIdCheck.cs),
# for the installs that never show the page: msiexec /qn, and an upgrade whose
# remembered id was mistyped before the page checked anything. Same rule, same
# normalisation to the cloud's dashed lowercase form.
$parsedId = [Guid]::Empty
$rawId = ([string]$settings['HMS_BRANCH_ID']).Trim()
if (-not ([Guid]::TryParseExact($rawId, 'D', [ref]$parsedId) -or
          [Guid]::TryParseExact($rawId, 'N', [ref]$parsedId))) {
    throw ("'$rawId' is not a branch id. A branch id is 36 characters with dashes, " +
           "for example 9f3c7b21-4a8e-4c2d-b1f0-6e2a9d4c8b17 - copy it from the cloud, " +
           "Administration then Branches. A branch code such as KLA is not a branch id.")
}
$settings['HMS_BRANCH_ID'] = $parsedId.ToString('D')

# -- Where the database and the logs live ------------------------------------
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

# -- Write it ----------------------------------------------------------------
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

# -- Shut the file -----------------------------------------------------------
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
    Write-Output "  cloud    NOT configured - this node will serve, but it will not sync and nobody can sign in."
}
