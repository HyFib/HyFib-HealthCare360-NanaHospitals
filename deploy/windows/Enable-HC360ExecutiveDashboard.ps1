<#
.SYNOPSIS
    Turns the executive dashboard's own address on, for Cloudflare Tunnel or Tailscale on this server to carry it to the
    hospital's leaders wherever they are (docs/deployment/DEPLOYMENT.md, "The executive dashboard from outside the
    hospital").

.DESCRIPTION
    HC360 then answers the dashboard at https://localhost:7363, which only programs on this server can reach. No port is
    opened, in Windows' firewall or on the router: the tunnel's agent on this server reaches out to its provider, and the
    visitors come in through that. This script makes no tunnel and asks for no secret. It sets HC360 up for one, checks
    that it answers, and prints what to enter where.

    With Cloudflare Tunnel: make the Cloudflare Access application for the dashboard's address first, and give its team
    domain and audience tag here. The script reads the team's keys, with which HC360 then checks that every visitor
    passed Access. It writes HealthCare360:ExecutiveDashboard in hc360.settings.json, starts HC360 again, and checks that
    the address turns away a request that did not pass Access.

    With Tailscale (-Tailscale): only the devices let into the hospital's tailnet reach the dashboard.

    HC360 is away for the minute or so it takes to start again: run this at a quiet time. If it does not come up with
    the dashboard on, its settings are put back as they were and it is started on them.

    Run it again without parameters to check the set-up and to see again what to enter. On the warm standby, where HC360
    does not run, it writes the settings alone, for a failover. -Remove turns the address off.

.PARAMETER AccessTeamDomain
    The Cloudflare Zero Trust team domain, such as nanahospitals.cloudflareaccess.com. Read from the settings when left
    out.

.PARAMETER AccessAudience
    The Application Audience (AUD) Tag of the Access application in front of the dashboard: 64 characters. Read from the
    settings when left out.

.PARAMETER Tailscale
    The dashboard is published with Tailscale Serve, to the hospital's tailnet, and not with Cloudflare.

.PARAMETER Port
    The port on localhost the tunnel's agent forwards to. 7363 when left out and not set before.

.PARAMETER Remove
    Turn the dashboard's address off on this server.

.EXAMPLE
    .\Enable-HC360ExecutiveDashboard.ps1 -AccessTeamDomain nanahospitals.cloudflareaccess.com -AccessAudience 4714c1358e65…

.EXAMPLE
    .\Enable-HC360ExecutiveDashboard.ps1 -Tailscale
#>
[CmdletBinding()]
param(
    [string] $AccessTeamDomain,
    [string] $AccessAudience,
    [switch] $Tailscale,
    [ValidateRange(1, 65535)] [int] $Port,
    [switch] $Remove,
    [string] $DataDirectory = (Join-Path $env:ProgramData 'HyFib\HealthCare360'),
    [string] $InstallDirectory = (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ServiceName = 'HC360Server'
$Section = 'HealthCare360:ExecutiveDashboard'
$DefaultPort = 7363
# Where Tailscale Serve names the visitor's address. Cloudflare's header (CF-Connecting-IP) is HC360's own default.
$TailscaleHeader = 'X-Forwarded-For'
# How long HC360 may take to start again.
$StartMinutes = 5
# Windows' own, part of it since 2018, and not another one on the path: this runs elevated.
$Curl = Join-Path $env:SystemRoot 'System32\curl.exe'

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

# Takes the setting or section $Key out of $Node, nested or with colons in its name, as Find-Setting finds either; true
# when it was there.
function Remove-Setting($Node, [string] $Key) {
    if ($Node -isnot [System.Management.Automation.PSCustomObject]) { return $false }
    $removed = $false
    foreach ($property in @($Node.PSObject.Properties)) {
        if ($property.Name -eq $Key -or $property.Name.StartsWith("${Key}:", [System.StringComparison]::OrdinalIgnoreCase)) {
            $Node.PSObject.Properties.Remove($property.Name)
            $removed = $true
        }
        elseif ($Key.StartsWith($property.Name + ':', [System.StringComparison]::OrdinalIgnoreCase)) {
            if (Remove-Setting $property.Value $Key.Substring($property.Name.Length + 1)) { $removed = $true }
        }
    }
    return $removed
}

# Sets each of $Values in the dashboard's section, and takes out those that are $null. The names of the settings changed.
function Set-DashboardSettings($Settings, [System.Collections.IDictionary] $Values) {
    foreach ($entry in $Values.GetEnumerator()) {
        $key = "${Section}:$($entry.Key)"
        if ($null -ne $entry.Value) { Set-Setting $Settings $key $entry.Value -Replace }
        elseif (Remove-Setting $Settings $key) { $key }
    }
}

# The team domain alone, from what was copied: with or without https:// and a closing slash.
function Get-TeamDomain([string] $Value) {
    $domain = $Value.Trim().ToLowerInvariant() -replace '^https://', '' -replace '/+$', ''
    if ($domain -notmatch '^[a-z0-9]([a-z0-9-]*[a-z0-9])?\.cloudflareaccess\.com$') {
        throw "'$Value' is not a team domain, such as nanahospitals.cloudflareaccess.com (Cloudflare's dashboard shows it under Zero Trust > Settings)."
    }
    return $domain
}

# The audience tag. The application's ID, beside it in Cloudflare's dashboard, is shorter and has dashes.
function Get-AudienceTag([string] $Value) {
    $tag = $Value.Trim().ToLowerInvariant()
    if ($tag -notmatch '^[0-9a-f]{64}$') {
        throw "'$Value' is not an audience tag, which is 64 characters of 0-9 and a-f: copy the Application Audience (AUD) Tag from the Access application's Additional settings, not its ID."
    }
    return $tag
}

# Reads the keys Cloudflare signs the team's visitors in with, as HC360 will, and says how many there are. A domain that
# is no team's, or a server that may not reach Cloudflare, is told here, before anything is changed.
function Get-TeamKeyCount([string] $TeamDomain) {
    $uri = "https://$TeamDomain/cdn-cgi/access/certs"
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
    try { $answer = Invoke-RestMethod -Uri $uri -TimeoutSec 20 -UseBasicParsing }
    catch { throw "The team's keys cannot be read from ${uri}: $($_.Exception.Message) Check the team domain, and that this server may reach it over https. Nothing has been changed." }
    $listed = @(if ($answer -is [System.Management.Automation.PSCustomObject] -and $answer.PSObject.Properties['keys']) { $answer.keys })
    if ($listed.Count -eq 0) { throw "$uri lists no keys: check the team domain. Nothing has been changed." }
    return $listed.Count
}

# The program that listens on $Port, for a message; $null when none does.
function Get-PortUser([int] $Port) {
    $listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $listener) { return $null }
    $process = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    if ($process) { return $process.ProcessName }
    return "process $($listener.OwningProcess)"
}

# What the dashboard answers on this server, asked as the tunnel's agent will ask: its certificate checked against the
# hospital's CA ($CaFile; not at all without one). Status is 0 when it did not answer, and Problem says why. PowerShell's
# own Invoke-WebRequest cannot be told which CA to check against, so curl.exe asks.
function Get-DashboardAnswer([int] $Port, [string] $CaFile) {
    $trust = @(if ($CaFile) { '--cacert', $CaFile } else { '--insecure' })
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& $Curl --silent --show-error --ssl-no-revoke --max-time 10 @trust --output NUL --write-out '%{http_code}' "https://localhost:$Port/executive/" 2>&1)
        $exitCode = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $preference }
    $status = (@($output | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] }) -join '').Trim()
    $problem = (@($output | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { $_.Exception.Message }) -join ' ').Trim()
    return [pscustomobject]@{ Status = ($status -as [int]) + 0; Untrusted = ($exitCode -eq 60); Problem = $problem }
}

# Starts HC360 again on the settings just written, and waits up to $Minutes for the dashboard to answer: its answer. When
# there is none, or HC360 ends again, the settings file ($Path) gets back what it held ($Kept) and HC360 is started on
# that: the hospital's server does not stay down for its dashboard.
function Restart-WithDashboard([string] $Path, [byte[]] $Kept, [int] $Port, [string] $CaFile, [int] $Minutes) {
    try {
        Restart-Service -Name $ServiceName
        $deadline = (Get-Date).AddMinutes($Minutes)
        while ($true) {
            $answer = Get-DashboardAnswer $Port $CaFile
            if ($answer.Status -or $answer.Untrusted) { return $answer }
            if ((Get-Service -Name $ServiceName).Status -eq 'Stopped') { $why = 'it started, and ended again.'; break }
            if ((Get-Date) -ge $deadline) { $why = "nothing answered on port $Port within $Minutes minutes ($($answer.Problem))."; break }
            Start-Sleep -Seconds 3
        }
    }
    catch { $why = $_.Exception.Message }
    [System.IO.File]::WriteAllBytes($Path, $Kept)
    try { Restart-Service -Name $ServiceName }
    catch { throw "HC360 did not come up with the dashboard on: $why Its settings are as they were before, and it does not start on them either: $($_.Exception.Message)" }
    $logs = Join-Path (Split-Path -Parent (Split-Path -Parent $Path)) 'logs'
    throw "HC360 did not come up with the dashboard on: $why So its settings were put back as they were, and it was started on them. Check $logs and the Windows Application event log for the reason."
}

# ---------------------------------------------------------------- this server
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this in an elevated PowerShell (Run as administrator).'
}
$settingsFile = Join-Path $DataDirectory 'config\hc360.settings.json'
if (-not (Test-Path -LiteralPath $settingsFile)) { throw "There are no HC360 settings at ${settingsFile}: install HC360 first (Install-HC360Server.ps1), or give -DataDirectory." }
if (-not (Test-Path -LiteralPath (Join-Path $InstallDirectory 'wwwroot\executive\index.html'))) {
    throw "The HC360 at $InstallDirectory has no executive dashboard to serve: upgrade it first (Install-HC360Server.ps1 of a newer release), or give -InstallDirectory."
}
if (-not (Test-Path -LiteralPath $Curl)) { throw "$Curl, a part of Windows, is not on this server: update Windows first." }
$settings = Read-SettingsFile $settingsFile
$before = ConvertTo-SettingTable $settings
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$running = $service -and $service.Status -eq 'Running'

if ($Remove) {
    Write-Step "Turning the executive dashboard's address off"
    if (Remove-Setting $settings $Section) {
        Save-SettingsFile $settings $before @($before.Keys | Where-Object { $_ -like "${Section}:*" }) $settingsFile
        Write-Host "    Removed $Section from $settingsFile."
        if ($running) { Restart-Service -Name $ServiceName; Write-Host '    HC360 started again without it.' }
    }
    else { Write-Host '    It is off already.' }
    Write-Host '    Then take it off the tunnel too. Cloudflare: delete the published application under Networking > Tunnels, and the'
    Write-Host '    Access application under Zero Trust > Access controls > Applications. Tailscale: tailscale serve --https=443 off'
    return
}

# ---------------------------------------------------------------- the values
if ($Tailscale -and ($AccessTeamDomain -or $AccessAudience)) { throw 'Give -Tailscale, or -AccessTeamDomain and -AccessAudience for Cloudflare, not both.' }
if (-not $Tailscale) {
    if (-not $AccessTeamDomain) { $AccessTeamDomain = $before["${Section}:CloudflareAccessTeamDomain"] }
    if (-not $AccessAudience) { $AccessAudience = $before["${Section}:CloudflareAccessAudience"] }
    if (-not $AccessTeamDomain -and -not $AccessAudience -and $before["${Section}:ClientAddressHeader"] -eq $TailscaleHeader) { $Tailscale = $true }
    elseif (-not $AccessTeamDomain -or -not $AccessAudience) {
        throw 'Give -AccessTeamDomain and -AccessAudience, of the Cloudflare Access application in front of the dashboard, or -Tailscale. Published with neither, anyone on the internet would reach its sign-in (DEPLOYMENT.md, "The executive dashboard from outside the hospital").'
    }
}
$portBefore = if ($before["${Section}:Port"]) { [int] $before["${Section}:Port"] } else { $DefaultPort }
if (-not $Port) { $Port = $portBefore }
$values = [ordered]@{ Enabled = $true; Port = $Port; ClientAddressHeader = $null; CloudflareAccessTeamDomain = $null; CloudflareAccessAudience = $null }
if ($Tailscale) { $values.ClientAddressHeader = $TailscaleHeader }
else {
    $values.CloudflareAccessTeamDomain = Get-TeamDomain $AccessTeamDomain
    $values.CloudflareAccessAudience = Get-AudienceTag $AccessAudience
}

foreach ($other in 'HttpsPort', 'PortalHttpsPort') {
    if ($before["HealthCare360:$other"] -eq "$Port") { throw "Port $Port is HC360's already ($other): give another with -Port. Nothing has been changed." }
}
# On already, it is HC360 that listens there.
if (-not ($running -and $before["${Section}:Enabled"] -eq 'True' -and $portBefore -eq $Port)) {
    $taken = Get-PortUser $Port
    if ($taken) { throw "Port $Port is in use by ${taken}: give another with -Port. Nothing has been changed." }
}

if (-not $Tailscale) {
    Write-Step "Reading the keys of $($values.CloudflareAccessTeamDomain) from Cloudflare"
    Write-Host "    $(Get-TeamKeyCount $values.CloudflareAccessTeamDomain) key(s): HC360 checks with them that each visitor passed Cloudflare Access."
}

# HC360's certificate is the hospital CA's, unless the hospital gave it one of its own.
$ownCertificate = $before['HealthCare360:Network:CertificatePath']
$caFile = Join-Path $DataDirectory 'certs\hc360-hospital-ca.crt'
if ($ownCertificate -or -not (Test-Path -LiteralPath $caFile)) { $caFile = '' }

# ---------------------------------------------------------------- on
Write-Step "Turning the executive dashboard's address on ($Section in $settingsFile)"
$kept = [System.IO.File]::ReadAllBytes($settingsFile)
$changed = @(Set-DashboardSettings $settings $values)
if ($changed) { Save-SettingsFile $settings $before $changed $settingsFile }
if (-not $running) {
    Write-Host '    HC360 does not run on this server now: the dashboard answers once it does.'
}
else {
    if ($changed) {
        Write-Host "    HC360 starts again now: staff wait for it for a minute or so (up to $StartMinutes)."
        $answer = Restart-WithDashboard $settingsFile $kept $Port $caFile $StartMinutes
    }
    else {
        Write-Host '    It is on already, with these settings.'
        $answer = Get-DashboardAnswer $Port $caFile
    }
    if ($answer.Untrusted) {
        Write-Warning "HC360's certificate does not check against ${caFile}: $($answer.Problem) The tunnel's agent will refuse it as well."
        $answer = Get-DashboardAnswer $Port ''
    }
    $expected = if ($Tailscale) { 200 } else { 403 }
    if ($answer.Status -ne $expected) {
        throw "https://localhost:$Port/executive/ answered $($answer.Status), not ${expected}: $($answer.Problem) Check $(Join-Path $DataDirectory 'logs'), and publish nothing until this script ends without an error."
    }
    if ($Tailscale) { Write-Host "    https://localhost:$Port/executive/ answers." }
    else { Write-Host "    https://localhost:$Port/executive/ answers, and turns away whoever did not pass Cloudflare Access." }
}

# ---------------------------------------------------------------- the tunnel
Write-Host ''
if ($Tailscale) {
    Write-Step 'Publishing it to the hospital''s tailnet'
    if (-not (Get-Command tailscale.exe -CommandType Application -ErrorAction SilentlyContinue)) { Write-Host '    Tailscale is not on this server yet: install it and sign it in to the hospital''s tailnet first.' }
    Write-Host "    tailscale serve --bg --https=443 https+insecure://localhost:$Port"
    Write-Host '    It prints the address to open. (insecure: it does not check HC360''s certificate, between two programs of this server.)'
}
else {
    Write-Step 'Publishing it with Cloudflare Tunnel'
    $agent = Get-Service -Name 'Cloudflared' -ErrorAction SilentlyContinue
    if (-not $agent) { Write-Host '    Cloudflare''s agent is not on this server yet: Networking > Tunnels > Create a tunnel gives the command that installs it.' }
    elseif ($agent.Status -ne 'Running') { Write-Host '    Cloudflare''s agent is on this server and does not run: Start-Service Cloudflared' }
    else { Write-Host '    Cloudflare''s agent runs on this server.' }
    Write-Host '    In Cloudflare''s dashboard, Networking > Tunnels > the tunnel > Routes > Add route > Published application:'
    Write-Host '      Hostname             the address of the Access application'
    Write-Host "      Service URL          https://localhost:$Port"
    Write-Host '      Additional application settings > TLS:'
    if ($caFile) { Write-Host "        CA Pool            $caFile" }
    else {
        Write-Host '        CA Pool            the certificate of the CA that issued HC360''s, in a PEM file on this server'
        Write-Host '        Origin Server Name a name on HC360''s certificate'
    }
    Write-Host '        Disable TLS certificate verification: leave it off'
}
Write-Host ''
Write-Host '    Who may sign in: an account with the permission analytics.executive.remote in one of its roles, given by name,'
Write-Host '    and an authenticator app set up at the hospital. What they see: the figures and reports with'
Write-Host '    analytics.executive.reports, the monthly report alone with analytics.executive.monthly.'
Write-Host ''
Write-Host 'Done. System health says when the dashboard''s address needs attention (executive.*).' -ForegroundColor Green
