<#
.SYNOPSIS
    Copies every document HC360 stores to the hospital's OneDrive folder before its row commits, and on the warm standby
    fills the documents folder from it (gap review D2; docs/deployment/DEPLOYMENT.md, "Documents in OneDrive").

.DESCRIPTION
    Run it on the primary, then on the standby with -Standby. Each machine signs in to Microsoft 365 as the hospital's app
    registration with a certificate of its own, made here: its private key cannot be exported and never leaves the
    machine, and HC360's account (NT SERVICE\HC360Server) is let read it.

    The first run makes the certificate and writes its public part beside HC360's settings (a .cer file), for the
    Microsoft 365 administrator to upload to the app registration. It then checks the folder with HC360's own program
    (documents check): a file put, read back whole and deleted. Until the certificate is uploaded and the app
    registration is let into the OneDrive, the check fails and says what is missing, and nothing else changes. Run it
    again once that is done. When the check passes, it writes HealthCare360:DocumentCopy in hc360.settings.json, then:
    - on the primary, it starts HC360 again, which copies every document from then on, and those saved before in the
      background, the newest first; and it removes the standby's task, should this machine have been the standby;
    - on the standby (-Standby), it sets up the scheduled task "HC360 documents from OneDrive" (Task Scheduler > HyFib),
      which fills the documents folder every minute as SYSTEM, and runs it once.

    -NewCertificate makes a new certificate: System health says so 30 days before the one in use expires. Upload the new
    .cer, run this again, then remove the old certificate from the app registration.

    A hospital without Microsoft 365 may use a personal Microsoft account's OneDrive instead: -PersonalAccount, with the app
    registration's -ClientId alone. There is no certificate and no drive to name: the script writes the settings and starts
    HC360 again, and an administrator then connects the OneDrive in HC360 (Administration > Backups > Documents in OneDrive),
    where its owner signs in at Microsoft's own page. DEPLOYMENT.md, "Documents in a personal OneDrive", has the steps and
    what the hospital should weigh first. It fills no standby.

    -Remove turns the copy off on this machine: its settings, the task and its certificates go; the folder in OneDrive is
    left as it is.

.PARAMETER TenantId
    The hospital's Microsoft Entra tenant: its ID (Directory (tenant) ID), or a domain of it. Read from the settings when
    left out.

.PARAMETER ClientId
    The app registration's Application (client) ID. Read from the settings when left out.

.PARAMETER DriveId
    The drive ID of the OneDrive of the account kept for HC360 (DEPLOYMENT.md says how the administrator finds it). Read
    from the settings when left out.

.PARAMETER Folder
    The folder of that OneDrive the copies go in. HC360 when left out and not set before.

.PARAMETER Standby
    This machine is the warm standby: fill its documents folder from OneDrive every minute, rather than copy to it.

.PARAMETER PersonalAccount
    Copy to a personal Microsoft account's OneDrive, which its owner signs in to from HC360, rather than to a OneDrive of the
    hospital's Microsoft 365. Needs -ClientId alone (or the one in the settings), and is not for the standby.

.PARAMETER NewCertificate
    Make a new certificate for this machine even though the one it has is still good.

.PARAMETER Remove
    Turn the copy off on this machine.

.EXAMPLE
    # On the primary; then again, once the administrator has uploaded the .cer it writes
    .\Enable-HC360DocumentCopy.ps1 -TenantId 2f4a… -ClientId 6f0c… -DriveId 'b!x4…'

.EXAMPLE
    # On the standby, the same way
    .\Enable-HC360DocumentCopy.ps1 -TenantId 2f4a… -ClientId 6f0c… -DriveId 'b!x4…' -Standby

.EXAMPLE
    # A personal account's OneDrive; then connect it in HC360, Administration > Backups > Documents in OneDrive
    .\Enable-HC360DocumentCopy.ps1 -PersonalAccount -ClientId 6f0c…
#>
[CmdletBinding()]
param(
    [string] $TenantId,
    [string] $ClientId,
    [string] $DriveId,
    [string] $Folder,
    [switch] $Standby,
    [switch] $PersonalAccount,
    [switch] $NewCertificate,
    [switch] $Remove,
    [string] $DataDirectory = (Join-Path $env:ProgramData 'HyFib\HealthCare360'),
    [string] $InstallDirectory = (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ServiceName = 'HC360Server'
$ServiceAccount = "NT SERVICE\$ServiceName"
$TaskName = 'HC360 documents from OneDrive'
$TaskPath = '\HyFib\'
$Section = 'HealthCare360:DocumentCopy'

function Write-Step([string] $Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

# The settings file, or an empty one when there is none yet. It is read as UTF-8, as the server reads it: Windows
# PowerShell reads a file without a byte order mark as ANSI otherwise.
function Read-SettingsFile([string] $Path) {
    $text = if (Test-Path -LiteralPath $Path) { Get-Content -LiteralPath $Path -Raw -Encoding UTF8 }
    if (-not $text -or -not $text.Trim()) { return [pscustomobject]@{} }
    try { $settings = $text | ConvertFrom-Json }
    catch { throw "$Path is not valid JSON: $($_.Exception.Message) Correct it and run the installer again (Windows PowerShell does not accept comments in it). Nothing has been changed." }
    if ($settings -isnot [System.Management.Automation.PSCustomObject]) {
        throw "$Path does not hold a JSON object. Correct it and run the installer again. Nothing has been changed."
    }
    return $settings
}

# Every setting as the server reads it: its name (Section:Name, array items by index) and its value as text. A null
# value holds nothing to keep, and is left out.
function ConvertTo-SettingTable($Node, [string] $Key = '', [hashtable] $Table = @{}) {
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($property in $Node.PSObject.Properties) {
            $name = if ($Key) { "${Key}:$($property.Name)" } else { $property.Name }
            $null = ConvertTo-SettingTable $property.Value $name $Table
        }
    }
    elseif ($Node -is [System.Collections.IList]) {
        for ($i = 0; $i -lt $Node.Count; $i++) { $null = ConvertTo-SettingTable $Node[$i] "${Key}:$i" $Table }
    }
    elseif ($null -ne $Node) {
        if ($Table.ContainsKey($Key)) { throw "The setting $Key is in hc360.settings.json twice, once with ':' in a name. The server does not start like that: keep one of them." }
        $Table[$Key] = "$Node"
    }
    return $Table
}

# The property that holds the setting $Key, nested ("Backup": { "Directory": ... }) or with colons in its name
# ("Backup:Directory": ...), as the server reads either; $null when the file does not have it.
function Find-Setting($Node, [string] $Key) {
    if ($Node -isnot [System.Management.Automation.PSCustomObject]) { return $null }
    foreach ($property in $Node.PSObject.Properties) {
        if ($property.Name -eq $Key) { return $property }
        if ($Key.StartsWith($property.Name + ':', [System.StringComparison]::OrdinalIgnoreCase)) {
            $found = Find-Setting $property.Value $Key.Substring($property.Name.Length + 1)
            if ($found) { return $found }
        }
    }
    return $null
}

# Sets one of the installer's own settings, and returns its name when that changes the file. A setting the file has is
# replaced only with -Replace, where it is; a missing one is added, in nested sections.
function Set-Setting($Settings, [string] $Key, $Value, [switch] $Replace) {
    $setting = Find-Setting $Settings $Key
    if ($setting) {
        if ($Replace -and "$($setting.Value)" -cne "$Value") {
            $setting.Value = $Value
            return $Key
        }
        return
    }
    $node = $Settings
    $names = $Key -split ':'
    for ($i = 0; $i -lt $names.Count - 1; $i++) {
        $section = $node.PSObject.Properties[$names[$i]]
        if (-not $section) {
            $node | Add-Member -NotePropertyName $names[$i] -NotePropertyValue ([pscustomobject]@{})
            $section = $node.PSObject.Properties[$names[$i]]
        }
        elseif ($section.Value -isnot [System.Management.Automation.PSCustomObject]) {
            $section.Value = [pscustomobject]@{}
        }
        $node = $section.Value
    }
    $node | Add-Member -NotePropertyName $names[-1] -NotePropertyValue $Value
    return $Key
}

# The settings as JSON. ConvertTo-Json can lose a value without a word (Windows PowerShell cuts off what lies deeper
# than -Depth), so every setting but $Changed must read back exactly as it was in $Before, or this stops.
function ConvertTo-SettingsJson($Settings, [hashtable] $Before, [string[]] $Changed) {
    $json = $Settings | ConvertTo-Json -Depth 100
    $after = ConvertTo-SettingTable ($json | ConvertFrom-Json)
    $lost = @($Before.Keys | Where-Object { $Changed -notcontains $_ -and $after[$_] -cne $Before[$_] })
    if ($lost) {
        throw "PowerShell $($PSVersionTable.PSVersion) cannot write the settings back without changing $($lost -join ', '). Run the installer in the other PowerShell (powershell.exe or pwsh.exe). hc360.settings.json was left as it was."
    }
    return $json
}

# Writes the settings over the file, which keeps its ACL, as UTF-8 with the byte order mark Windows PowerShell 5.1 needs.
function Save-SettingsFile($Settings, [hashtable] $Before, [string[]] $Changed, [string] $Path) {
    $json = ConvertTo-SettingsJson $Settings $Before $Changed
    $encoding = if ($PSVersionTable.PSVersion.Major -ge 6) { 'utf8BOM' } else { 'UTF8' }
    Set-Content -LiteralPath $Path -Value $json -Encoding $encoding
}

# The triggers of the database watchdog task: every minute from now for as long as Windows runs, and at each start-up.
function New-EveryMinuteTriggers {
    return @((New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 1)), (New-ScheduledTaskTrigger -AtStartup))
}

# The subject of this machine's certificates for the app registration: one per machine, so that each can be told apart
# in the app registration, and removed alone.
function Get-CertificateSubject([string] $Machine) { return "CN=HC360 document copy ($Machine)" }

# Of $Certificates, the newest of $Subject with a private key and $Days days or more left; $null when there is none.
function Select-UsableCertificate($Certificates, [string] $Subject, [datetime] $Now, [int] $Days = 30) {
    return @($Certificates | Where-Object { $_.Subject -eq $Subject -and $_.HasPrivateKey -and $_.NotAfter -ge $Now.AddDays($Days) } |
        Sort-Object NotAfter -Descending) | Select-Object -First 1
}

# The arguments of "documents check", one for each value: PowerShell quotes one with a space, but a quote in one would break it.
function Get-CheckArguments([string] $Tenant, [string] $Client, [string] $Thumbprint, [string] $Drive, [string] $Name) {
    $values = [ordered] @{ tenant = $Tenant; client = $Client; thumbprint = $Thumbprint; drive = $Drive; folder = $Name }
    $arguments = @('documents', 'check')
    foreach ($entry in $values.GetEnumerator()) {
        if ("$($entry.Value)" -match '"') { throw "The $($entry.Key) '$($entry.Value)' holds a quote: no tenant, app, certificate, drive or folder name does." }
        $arguments += @("--$($entry.Key)", "$($entry.Value)")
    }
    return , $arguments
}

# Why the parameters do not go together with -PersonalAccount; $null when they do.
function Get-PersonalAccountProblem([string] $Client, [string[]] $Given) {
    $other = @($Given | Where-Object { $_ })
    if ($other -contains 'Standby') { return 'A personal account''s OneDrive fills no standby: run -PersonalAccount on the primary alone (DEPLOYMENT.md, "Documents in a personal OneDrive").' }
    if ($other) { return "A personal account's OneDrive has no $(($other | ForEach-Object { "-$_" }) -join ', '): give -PersonalAccount and -ClientId alone." }
    $id = [guid]::Empty
    if (-not [guid]::TryParse($Client, [ref] $id)) { return "Give -ClientId, the app registration's Application (client) ID: '$Client' is not one." }
    return $null
}

# Takes HealthCare360:DocumentCopy out of $Settings; true when it was there.
function Remove-DocumentCopySettings($Settings) {
    $nested = Find-Setting $Settings 'HealthCare360'
    $removed = $false
    if ($nested -and $nested.Value -is [System.Management.Automation.PSCustomObject] -and $nested.Value.PSObject.Properties['DocumentCopy']) {
        $nested.Value.PSObject.Properties.Remove('DocumentCopy')
        $removed = $true
    }
    foreach ($name in @($Settings.PSObject.Properties | Where-Object { $_.Name -like "$Section*" } | ForEach-Object { $_.Name })) {
        $Settings.PSObject.Properties.Remove($name)
        $removed = $true
    }
    return $removed
}

# The file that holds a certificate's private key in the Local Computer's store: a CNG key in Crypto\Keys, a CAPI one in
# Crypto\RSA\MachineKeys.
function Get-PrivateKeyFile($Certificate) {
    $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if (-not $key) { throw "Certificate $($Certificate.Thumbprint) has no RSA private key." }
    try {
        if ($key -is [System.Security.Cryptography.RSACng]) { return Join-Path $env:ProgramData "Microsoft\Crypto\Keys\$($key.Key.UniqueName)" }
        return Join-Path $env:ProgramData "Microsoft\Crypto\RSA\MachineKeys\$($key.CspKeyContainerInfo.UniqueKeyContainerName)"
    }
    finally { $key.Dispose() }
}

# Lets $Account read the certificate's private key, as HC360 signs in with it. The standby's task runs as SYSTEM, which
# may already; HC360's account needs it there too once the standby is promoted.
function Grant-PrivateKeyRead($Certificate, [string] $Account) {
    $file = Get-PrivateKeyFile $Certificate
    $sid = (New-Object System.Security.Principal.NTAccount $Account).Translate([System.Security.Principal.SecurityIdentifier])
    $acl = Get-Acl -LiteralPath $file
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule -ArgumentList $sid, 'Read', 'Allow'))
    Set-Acl -LiteralPath $file -AclObject $acl
}

# ---------------------------------------------------------------- this machine
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this in an elevated PowerShell (Run as administrator).'
}
$settingsFile = Join-Path $DataDirectory 'config\hc360.settings.json'
if (-not (Test-Path -LiteralPath $settingsFile)) { throw "There are no HC360 settings at ${settingsFile}: install HC360 first (Install-HC360Server.ps1, with -Standby on the standby)." }
$exe = Join-Path $InstallDirectory 'HyFib.HealthCare360.Server.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "HC360 is not installed at $InstallDirectory (give -InstallDirectory)." }
$settings = Read-SettingsFile $settingsFile
$before = ConvertTo-SettingTable $settings
$subject = Get-CertificateSubject $env:COMPUTERNAME
$store = Get-ChildItem -Path Cert:\LocalMachine\My
$task = Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -ErrorAction SilentlyContinue

if ($Remove) {
    Write-Step 'Turning the copy of documents to OneDrive off on this machine'
    if ($task) { Unregister-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Confirm:$false; Write-Host "    Removed the task $TaskName." }
    if (Remove-DocumentCopySettings $settings) {
        Save-SettingsFile $settings $before @($before.Keys | Where-Object { $_ -like "$Section*" }) $settingsFile
        Write-Host "    Removed $Section from $settingsFile."
        $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if ($service -and $service.Status -eq 'Running') { Restart-Service -Name $ServiceName; Write-Host '    HC360 started again: it copies no document now.' }
    }
    foreach ($old in @($store | Where-Object { $_.Subject -eq $subject })) {
        Remove-Item -LiteralPath "Cert:\LocalMachine\My\$($old.Thumbprint)" -DeleteKey
        Write-Host "    Removed certificate $($old.Thumbprint): remove it from the app registration too."
    }
    return
}

# ---------------------------------------------------------------- the values
foreach ($pair in @(@('TenantId', [ref] $TenantId), @('ClientId', [ref] $ClientId), @('DriveId', [ref] $DriveId), @('Folder', [ref] $Folder))) {
    if (-not $pair[1].Value) { $set = Find-Setting $settings "${Section}:$($pair[0])"; if ($set) { $pair[1].Value = "$($set.Value)" } }
}
if (-not $Folder) { $Folder = 'HC360' }

# ---------------------------------------------------------------- a personal account's OneDrive
if ($PersonalAccount) {
    $given = @(@('Standby', 'NewCertificate', 'TenantId', 'DriveId') | Where-Object { $PSBoundParameters.ContainsKey($_) })
    $problem = Get-PersonalAccountProblem $ClientId $given
    if ($problem) { throw $problem }
    Write-Step "Setting the copy up for a personal account's OneDrive ($Section in $settingsFile)"
    # The hospital's Microsoft 365, set up before, is named no more; its certificates stay until -Remove.
    $null = Remove-DocumentCopySettings $settings
    foreach ($pair in @(@('Account', 'Personal'), @('ClientId', $ClientId), @('Folder', $Folder))) { $null = Set-Setting $settings "${Section}:$($pair[0])" $pair[1] -Replace }
    Save-SettingsFile $settings $before @($before.Keys | Where-Object { $_ -like "$Section*" }) $settingsFile
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service -and $service.Status -eq 'Running') { Restart-Service -Name $ServiceName; Write-Host '    HC360 started again.' }
    Write-Host ''
    Write-Host 'Nothing is copied yet. In HC360, as a system administrator, open Administration > Backups > Documents in OneDrive' -ForegroundColor Yellow
    Write-Host 'and press Connect OneDrive. The account''s owner types the code it shows at Microsoft''s page and signs in there.' -ForegroundColor Yellow
    return
}

foreach ($missing in @(@{ Name = 'TenantId'; Value = $TenantId }, @{ Name = 'ClientId'; Value = $ClientId }, @{ Name = 'DriveId'; Value = $DriveId }) | Where-Object { -not $_.Value }) {
    throw "Give -$($missing.Name): it is not in $settingsFile yet (DEPLOYMENT.md, ""Documents in OneDrive"", says where the administrator finds it)."
}

# ---------------------------------------------------------------- the certificate
Write-Step "This machine's certificate for the app registration"
$certificate = if ($NewCertificate) { $null } else { Select-UsableCertificate $store $subject (Get-Date) }
if ($certificate) {
    Write-Host "    $($certificate.Thumbprint), good until $($certificate.NotAfter.ToString('d MMM yyyy'))"
}
else {
    $certificate = New-SelfSignedCertificate -Subject $subject -CertStoreLocation Cert:\LocalMachine\My -KeyAlgorithm RSA -KeyLength 3072 `
        -KeyExportPolicy NonExportable -KeyUsage DigitalSignature -KeySpec Signature -Provider 'Microsoft Software Key Storage Provider' `
        -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(2) -FriendlyName 'HyFib HealthCare360 document copy'
    Write-Host "    Made $($certificate.Thumbprint), good until $($certificate.NotAfter.ToString('d MMM yyyy')); its private key cannot be exported."
}
Grant-PrivateKeyRead $certificate $ServiceAccount
$publicFile = Join-Path $DataDirectory "config\hc360-document-copy-$($env:COMPUTERNAME)-$($certificate.Thumbprint.Substring(0, 8)).cer"
[System.IO.File]::WriteAllBytes($publicFile, $certificate.RawData)
Write-Host "    Its public part: $publicFile"

# ---------------------------------------------------------------- the check
Write-Step "Checking the OneDrive folder with HC360's own program"
& $exe @(Get-CheckArguments $TenantId $ClientId $certificate.Thumbprint $DriveId $Folder)
if ($LASTEXITCODE -ne 0) {
    Write-Host ''
    Write-Host 'The copy is not turned on: nothing else was changed. Once the Microsoft 365 administrator has' -ForegroundColor Yellow
    Write-Host "  - uploaded $publicFile to the app registration (Certificates & secrets > Certificates), and" -ForegroundColor Yellow
    Write-Host '  - let the app registration into the OneDrive (DEPLOYMENT.md, "Documents in OneDrive"),' -ForegroundColor Yellow
    Write-Host 'run this again.' -ForegroundColor Yellow
    exit 1
}

# ---------------------------------------------------------------- on
Write-Step "Turning the copy on ($Section in $settingsFile)"
$changed = @()
$values = @(@('TenantId', $TenantId), @('ClientId', $ClientId), @('CertificateThumbprint', $certificate.Thumbprint), @('DriveId', $DriveId), @('Folder', $Folder))
# Set up before for a personal account's OneDrive: the hospital's own Microsoft 365 from now on.
if (Find-Setting $settings "${Section}:Account") { $values += , @('Account', 'Organization') }
foreach ($pair in $values) {
    $name = Set-Setting $settings "${Section}:$($pair[0])" $pair[1] -Replace
    if ($name) { $changed += $name }
}
if ($changed) { Save-SettingsFile $settings $before $changed $settingsFile }

if ($Standby) {
    $action = New-ScheduledTaskAction -Execute $exe -Argument 'documents mirror'
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $taskSettings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit (New-TimeSpan -Hours 1)
    Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger (New-EveryMinuteTriggers) -Principal $principal -Settings $taskSettings -Force `
        -Description 'Fills the HyFib HealthCare360 warm standby''s documents folder from the hospital''s OneDrive folder, every minute (gap review D2).' | Out-Null
    Write-Host "    The task $TaskName (Task Scheduler > HyFib) fills this standby's documents folder every minute. Its first run:"
    & $exe documents mirror
}
else {
    if ($task) {
        Unregister-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Confirm:$false
        Write-Host "    This machine is the primary now: the standby's task $TaskName is removed."
    }
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service -and $service.Status -eq 'Running') {
        Restart-Service -Name $ServiceName
        Write-Host '    HC360 started again: it copies each document before its row commits, and those saved before in the background.'
    }
    else { Write-Host '    HC360 copies each document once it starts.' }
}

# Older certificates of this machine, in use no longer.
foreach ($old in @($store | Where-Object { $_.Subject -eq $subject -and $_.Thumbprint -ne $certificate.Thumbprint })) {
    Remove-Item -LiteralPath "Cert:\LocalMachine\My\$($old.Thumbprint)" -DeleteKey
    Write-Host "    Removed the older certificate $($old.Thumbprint): remove it from the app registration too."
}
Write-Host ''
Write-Host 'Done. System health shows how the copy goes (documents.*).' -ForegroundColor Green
