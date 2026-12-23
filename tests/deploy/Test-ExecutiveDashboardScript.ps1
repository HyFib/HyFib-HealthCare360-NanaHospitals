<#
.SYNOPSIS
    Checks Enable-HC360ExecutiveDashboard.ps1's own functions: that it reads and writes HC360's settings as the installer
    does, sets the dashboard up for Cloudflare or Tailscale and takes it out again, refuses a team domain or an audience
    tag copied wrong, asks the dashboard as the tunnel's agent will (its certificate checked against the hospital's CA),
    and puts HC360's settings back when it does not come up with the dashboard on. CI runs it in Windows PowerShell 5.1
    and in PowerShell 7. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-ScriptFunctions([string] $Script) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$Script")).Path
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
    $found = @{}
    foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { $found[$function.Name] = $function.Extent.Text }
    return $found
}

$installer = Get-ScriptFunctions 'Install-HC360Server.ps1'
$dashboard = Get-ScriptFunctions 'Enable-HC360ExecutiveDashboard.ps1'
foreach ($text in $dashboard.Values) { . ([scriptblock]::Create($text)) }
$Section = 'HealthCare360:ExecutiveDashboard'
$ServiceName = 'HC360Server'
$Curl = Join-Path $env:SystemRoot 'System32\curl.exe'

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

# What $Action throws; $null when it does not.
function Get-Refusal([scriptblock] $Action) {
    try { $null = & $Action; return $null }
    catch { return $_.Exception.Message }
}

Write-Host 'It reads and writes HC360''s settings as the installer does'
foreach ($name in 'Read-SettingsFile', 'ConvertTo-SettingTable', 'Find-Setting', 'Set-Setting', 'ConvertTo-SettingsJson', 'Save-SettingsFile') {
    Assert ($dashboard.ContainsKey($name) -and $dashboard[$name] -ceq $installer[$name]) "it has the installer's $name"
}

Write-Host 'The dashboard''s settings, for one tunnel, for the other, and taken out'
$audience = '4714c1358e65fe4b408ad6d432a5f878f08194bdb4752441fd56faefa9b2b6f2'
$cloudflare = [ordered]@{ Enabled = $true; Port = 7363; ClientAddressHeader = $null; CloudflareAccessTeamDomain = 'nanahospitals.cloudflareaccess.com'; CloudflareAccessAudience = $audience }
$tailscale = [ordered]@{ Enabled = $true; Port = 7363; ClientAddressHeader = 'X-Forwarded-For'; CloudflareAccessTeamDomain = $null; CloudflareAccessAudience = $null }
$settings = '{ "ConnectionStrings": { "Hospital": "Host=localhost" }, "HealthCare360": { "DataDirectory": "C:\\HC360", "ExecutiveDashboard": { "SessionIdleMinutes": 10 } } }' | ConvertFrom-Json

# The settings with $Values set, written and read back as the server reads them.
function Get-Written($Settings, $Values) {
    $before = ConvertTo-SettingTable $Settings
    $script:changed = @(Set-DashboardSettings $Settings $Values)
    return ConvertTo-SettingTable (ConvertTo-SettingsJson $Settings $before $script:changed | ConvertFrom-Json)
}

$written = Get-Written $settings $cloudflare
Assert ($written["${Section}:Enabled"] -eq 'True' -and $written["${Section}:Port"] -ceq '7363' -and $written["${Section}:CloudflareAccessAudience"] -ceq $audience) 'Cloudflare: on, with the Access application to check for'
Assert ($written["${Section}:SessionIdleMinutes"] -ceq '10' -and $written['HealthCare360:DataDirectory'] -ceq 'C:\HC360' -and $written['ConnectionStrings:Hospital'] -ceq 'Host=localhost') 'beside the settings there, which keep their values'
$null = Get-Written $settings $cloudflare
Assert ($script:changed.Count -eq 0) 'the same again changes nothing, so HC360 is not started again for it'
$written = Get-Written $settings $tailscale
Assert ($written["${Section}:ClientAddressHeader"] -ceq 'X-Forwarded-For') 'Tailscale: its header for the visitor''s address'
Assert (-not ($written.Keys | Where-Object { $_ -like "${Section}:CloudflareAccess*" })) 'and no Access application to check for, which nobody would pass'
$written = Get-Written $settings $cloudflare
Assert (-not $written.ContainsKey("${Section}:ClientAddressHeader")) 'back to Cloudflare: HC360''s own header for it again'
Assert (Remove-Setting $settings $Section) 'taken out'
Assert (-not ((ConvertTo-SettingTable $settings).Keys | Where-Object { $_ -like "$Section*" })) 'none of it is left'
Assert ((ConvertTo-SettingTable $settings)['HealthCare360:DataDirectory'] -ceq 'C:\HC360') 'and the rest is'
Assert (-not (Remove-Setting $settings $Section)) 'nothing to take out the second time'
$colons = '{ "HealthCare360:ExecutiveDashboard:Enabled": true, "HealthCare360": { "ExecutiveDashboard:Port": 7363, "ExecutiveDashboards": 1 }, "Other": 1 }' | ConvertFrom-Json
Assert ((Remove-Setting $colons $Section) -and ((ConvertTo-SettingTable $colons).Keys | Sort-Object) -join ',' -ceq 'HealthCare360:ExecutiveDashboards,Other') 'written with colons in its names too, and nothing whose name only begins the same'

Write-Host 'What is copied from Cloudflare''s dashboard'
foreach ($given in 'nanahospitals.cloudflareaccess.com', 'https://nanahospitals.cloudflareaccess.com/', ' NanaHospitals.cloudflareaccess.com ') {
    Assert ((Get-TeamDomain $given) -ceq 'nanahospitals.cloudflareaccess.com') "the team domain, given as '$given'"
}
foreach ($given in 'nanahospitals', 'dashboard.nanahospitals.in', 'cloudflareaccess.com', 'nanahospitals.cloudflareaccess.com.example.org', 'https://nanahospitals.cloudflareaccess.com/cdn-cgi/access/certs') {
    Assert ((Get-Refusal { Get-TeamDomain $given }) -like '*is not a team domain*') "'$given' is refused"
}
Assert ((Get-AudienceTag " $($audience.ToUpperInvariant()) ") -ceq $audience) 'the audience tag'
foreach ($given in 'f174e90a-fafe-4643-bbbc-4a0ed4fc8415', $audience.Substring(1), "$audience $audience") {
    Assert ((Get-Refusal { Get-AudienceTag $given }) -like '*is not an audience tag*') "'$given' is refused"
}

Write-Host 'The team''s keys'
function Invoke-RestMethod { if ($script:keys -is [System.Exception]) { throw $script:keys }; return $script:keys }
$script:keys = '{ "keys": [{ "kid": "1" }, { "kid": "2" }], "public_cert": { "kid": "2" } }' | ConvertFrom-Json
Assert ((Get-TeamKeyCount 'nanahospitals.cloudflareaccess.com') -eq 2) 'counted'
$script:keys = '{ "keys": [] }' | ConvertFrom-Json
Assert ((Get-Refusal { Get-TeamKeyCount 'nobody.cloudflareaccess.com' }) -like '*lists no keys*') 'a team with none is refused'
$script:keys = '<html>'
Assert ((Get-Refusal { Get-TeamKeyCount 'nobody.cloudflareaccess.com' }) -like '*lists no keys*') 'and a page in their place'
$script:keys = New-Object System.Net.WebException 'The remote name could not be resolved.'
Assert ((Get-Refusal { Get-TeamKeyCount 'nanahospitals.cloudflareaccess.com' }) -like '*cannot be read from https://nanahospitals.cloudflareaccess.com/cdn-cgi/access/certs: The remote name could not be resolved.*') 'keys that cannot be read say why'
Remove-Item -LiteralPath Function:\Invoke-RestMethod

Write-Host 'The dashboard, asked as the tunnel''s agent will ask'
$folder = Join-Path ([System.IO.Path]::GetTempPath()) ("hc360-dashboard-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$sha256 = [System.Security.Cryptography.HashAlgorithmName]::SHA256
$from = [DateTimeOffset]::UtcNow.AddDays(-1)

# A CA as the hospital's: its certificate, with its key.
function New-TestCa([string] $Name) {
    $key = New-Object System.Security.Cryptography.RSACng 2048
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest -ArgumentList "CN=$Name", $key, $sha256, ([System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension -ArgumentList $true, $false, 0, $true))
    return $request.CreateSelfSigned($from, $from.AddDays(30))
}

function Save-Pem($Certificate, [string] $Path) {
    $base64 = [Convert]::ToBase64String($Certificate.RawData, [System.Base64FormattingOptions]::InsertLineBreaks)
    [System.IO.File]::WriteAllText($Path, "-----BEGIN CERTIFICATE-----`n$base64`n-----END CERTIFICATE-----`n")
}

$server = $null
$ca = $null
$otherCa = $null
try {
    $ca = New-TestCa 'HC360 test hospital CA'
    $otherCa = New-TestCa 'HC360 test other CA'
    $caFile = Join-Path $folder 'hc360-hospital-ca.crt'
    $otherCaFile = Join-Path $folder 'other-ca.crt'
    Save-Pem $ca $caFile
    Save-Pem $otherCa $otherCaFile

    # The server's certificate, for localhost, as LanCertificateManager's.
    $serverKey = New-Object System.Security.Cryptography.RSACng 2048
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest -ArgumentList 'CN=localhost', $serverKey, $sha256, ([System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names = New-Object System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
    $names.AddDnsName('localhost')
    $request.CertificateExtensions.Add($names.Build($false))
    $signed = $request.Create($ca, $from, $from.AddDays(20), [byte[]] (1..8))
    $withKey = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($signed, $serverKey)
    $pfx = Join-Path $folder 'server.pfx'
    [System.IO.File]::WriteAllBytes($pfx, $withKey.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, 'test'))

    # Answers each request 403, as HC360 does one that did not pass Access, until the test ends.
    $server = Start-Job -ArgumentList $pfx, (Join-Path $folder 'port.txt') -ScriptBlock {
        param($Pfx, $PortFile)
        $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Pfx, 'test'
        $listener = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
        $listener.Start()
        [System.IO.File]::WriteAllText($PortFile, "$($listener.LocalEndpoint.Port)")
        while ($true) {
            $client = $listener.AcceptTcpClient()
            try {
                $tls = New-Object System.Net.Security.SslStream $client.GetStream(), $false
                $tls.AuthenticateAsServer($certificate, $false, [System.Security.Authentication.SslProtocols]::Tls12, $false)
                $null = $tls.Read((New-Object byte[] 8192), 0, 8192)
                $answer = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.1 403 Forbidden`r`nContent-Length: 0`r`nConnection: close`r`n`r`n")
                $tls.Write($answer, 0, $answer.Length)
                $tls.Flush()
            }
            catch { Write-Output "$_" }
            finally { $client.Close() }
        }
    }
    $portFile = Join-Path $folder 'port.txt'
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Path -LiteralPath $portFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path -LiteralPath $portFile)) { throw "The test's server did not start: $(Receive-Job $server 2>&1)" }
    Start-Sleep -Milliseconds 200
    $serverPort = [int] [System.IO.File]::ReadAllText($portFile)

    $answer = Get-DashboardAnswer $serverPort $caFile
    Assert ($answer.Status -eq 403 -and -not $answer.Untrusted) "its answer, with its certificate checked against the hospital's CA (status $($answer.Status) $($answer.Problem))"
    $answer = Get-DashboardAnswer $serverPort $otherCaFile
    Assert ($answer.Untrusted -and $answer.Status -eq 0 -and $answer.Problem) "a certificate of another CA is told, with what is wrong ($($answer.Problem))"
    Assert ((Get-DashboardAnswer $serverPort '').Status -eq 403) 'and is not checked when the hospital has a certificate of its own'
    Assert ((Get-PortUser $serverPort) -match '^(powershell|pwsh)$') 'the program that has a port is named'
}
finally {
    if ($server) { Stop-Job $server; Remove-Job $server -Force }
    foreach ($certificate in $ca, $otherCa) { if ($certificate) { $certificate.Dispose() } }
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
$answer = Get-DashboardAnswer $serverPort ''
Assert ($answer.Status -eq 0 -and -not $answer.Untrusted -and $answer.Problem) "a dashboard that does not answer says why ($($answer.Problem))"
Assert ($null -eq (Get-PortUser $serverPort)) 'and nobody has the port'

Write-Host 'HC360 started again with the dashboard on'
$file = Join-Path ([System.IO.Path]::GetTempPath()) ("hc360-dashboard-" + [guid]::NewGuid().ToString('N') + '.json')
$kept = [System.Text.Encoding]::UTF8.GetBytes('{ "Kept": "as it was" }')
function Restart-Service([string] $Name) {
    $script:restarts += "$Name on $([System.IO.File]::ReadAllText($file))"
    if ($script:refusals -gt 0) { $script:refusals--; throw "Service '$Name' cannot be started." }
}
function Get-DashboardAnswer { return $script:answers }
function Get-Service([string] $Name) { return [pscustomobject]@{ Name = $Name; Status = $script:status } }
function Start-Sleep { throw 'The test waits for nothing.' }
$nothing = [pscustomobject]@{ Status = 0; Untrusted = $false; Problem = 'curl: (7) Could not connect to server' }

# Starts it on new settings that $Refusals starts refuse, the dashboard answering $Answers and the service $Status after,
# with $Minutes to come up in: what it returned or refused with.
function Test-Restart($Answers, [int] $Refusals, [string] $Status = 'Running', [int] $Minutes = 0) {
    $script:restarts = @()
    $script:answers = $Answers
    $script:refusals = $Refusals
    $script:status = $Status
    [System.IO.File]::WriteAllText($file, 'new')
    $script:refusal = Get-Refusal { $script:returned = Restart-WithDashboard $file $kept 7363 '' $Minutes }
    $script:left = [System.IO.File]::ReadAllText($file)
}
try {
    Test-Restart ([pscustomobject]@{ Status = 403; Untrusted = $false; Problem = '' }) 0
    Assert ($null -eq $script:refusal -and $script:returned.Status -eq 403 -and $script:left -ceq 'new' -and $script:restarts.Count -eq 1) 'it answers: the new settings stay'
    Test-Restart $nothing 0
    Assert ($script:left -ceq '{ "Kept": "as it was" }' -and ($script:restarts -join '; ') -ceq 'HC360Server on new; HC360Server on { "Kept": "as it was" }') 'it does not: the settings are put back, and HC360 is started on them'
    Assert ($script:refusal -like '*nothing answered on port 7363*Could not connect to server*put back as they were, and it was started on them*') 'and it says so'
    Test-Restart $nothing 0 'Stopped' 5
    Assert ($script:left -ceq '{ "Kept": "as it was" }' -and $script:restarts.Count -eq 2 -and $script:refusal -like '*it started, and ended again*put back as they were*') 'one that ends again is not waited for'
    Test-Restart $nothing 1
    Assert ($script:left -ceq '{ "Kept": "as it was" }' -and $script:restarts.Count -eq 2 -and $script:refusal -like "*'HC360Server' cannot be started*put back as they were*") 'nor when Windows cannot start it'
    Test-Restart $nothing 2
    Assert ($script:left -ceq '{ "Kept": "as it was" }' -and $script:refusal -like '*does not start on them either*') 'and an HC360 that does not start at all is told as that'
}
finally {
    Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    foreach ($name in 'Restart-Service', 'Get-Service', 'Get-DashboardAnswer', 'Start-Sleep') { Remove-Item -LiteralPath "Function:\$name" }
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
