<#
.SYNOPSIS
    Checks Enable-HC360DocumentCopy.ps1's own functions (gap review D2): that it reads and writes HC360's settings as the
    installer does, chooses this machine's certificate, builds HC360's "documents check" command line, and takes the
    copy's settings out again. CI runs it in Windows PowerShell 5.1 and in PowerShell 7. Exit code 1 when a check fails.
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
$copy = Get-ScriptFunctions 'Enable-HC360DocumentCopy.ps1'
foreach ($text in $copy.Values) { . ([scriptblock]::Create($text)) }
$Section = 'HealthCare360:DocumentCopy'

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Test-Throws([scriptblock] $Action, [string] $Expected) {
    try { & $Action; return $false }
    catch { return $_.Exception.Message -like "*$Expected*" }
}

Write-Host 'It reads and writes HC360''s settings as the installer does'
foreach ($name in 'Read-SettingsFile', 'ConvertTo-SettingTable', 'Find-Setting', 'Set-Setting', 'ConvertTo-SettingsJson', 'Save-SettingsFile', 'New-EveryMinuteTriggers') {
    Assert ($copy.ContainsKey($name) -and $copy[$name] -ceq $installer[$name]) "it has the installer's $name"
}

Write-Host 'The copy''s settings, written and taken out'
$settings = '{ "ConnectionStrings": { "Hospital": "Host=localhost" }, "HealthCare360": { "DataDirectory": "C:\\HC360" } }' | ConvertFrom-Json
$before = ConvertTo-SettingTable $settings
$changed = @()
foreach ($pair in @(@('TenantId', 'nanahospitals.onmicrosoft.com'), @('ClientId', '6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f'), @('Folder', 'HC360'))) {
    $changed += Set-Setting $settings "${Section}:$($pair[0])" $pair[1] -Replace
}
$written = ConvertTo-SettingTable (ConvertTo-SettingsJson $settings $before $changed | ConvertFrom-Json)
Assert ($written['HealthCare360:DocumentCopy:ClientId'] -ceq '6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f' -and $written['HealthCare360:DataDirectory'] -ceq 'C:\HC360') 'nested beside the settings there, which keep their values'
Assert (Remove-DocumentCopySettings $settings) 'taken out again'
Assert (-not ((ConvertTo-SettingTable $settings).Keys | Where-Object { $_ -like "$Section*" })) 'none of it is left'
Assert ((ConvertTo-SettingTable $settings)['HealthCare360:DataDirectory'] -ceq 'C:\HC360') 'and the rest is'
Assert (-not (Remove-DocumentCopySettings $settings)) 'nothing to take out the second time'
$colons = '{ "HealthCare360:DocumentCopy:ClientId": "x", "Other": 1 }' | ConvertFrom-Json
Assert ((Remove-DocumentCopySettings $colons) -and -not $colons.PSObject.Properties['HealthCare360:DocumentCopy:ClientId'] -and $colons.Other -eq 1) 'written with colons in its name too'

Write-Host 'A personal account''s OneDrive'
$client = '6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f'
Assert ($null -eq (Get-PersonalAccountProblem $client @())) 'it needs the app registration alone'
Assert ((Get-PersonalAccountProblem $client @('Standby')) -like '*fills no standby*') 'not on the standby'
Assert ((Get-PersonalAccountProblem $client @('TenantId', 'DriveId')) -like '*has no -TenantId, -DriveId:*') 'a tenant or a drive given with it is refused, by name'
Assert ((Get-PersonalAccountProblem '' @()) -like 'Give -ClientId*') 'and it says when the app registration is missing'

Write-Host 'This machine''s certificate'
Assert ((Get-CertificateSubject 'HC360-SRV') -ceq 'CN=HC360 document copy (HC360-SRV)') 'one per machine, by its name'
$now = [datetime] '2026-12-01'
$subject = Get-CertificateSubject 'HC360-SRV'
$certificates = @(
    [pscustomobject] @{ Subject = $subject; HasPrivateKey = $true; NotAfter = $now.AddDays(400); Thumbprint = 'NEWER' },
    [pscustomobject] @{ Subject = $subject; HasPrivateKey = $true; NotAfter = $now.AddDays(200); Thumbprint = 'OLDER' },
    [pscustomobject] @{ Subject = $subject; HasPrivateKey = $true; NotAfter = $now.AddDays(10); Thumbprint = 'EXPIRING' },
    [pscustomobject] @{ Subject = $subject; HasPrivateKey = $false; NotAfter = $now.AddDays(900); Thumbprint = 'NOKEY' },
    [pscustomobject] @{ Subject = 'CN=HC360 document copy (OTHER)'; HasPrivateKey = $true; NotAfter = $now.AddDays(900); Thumbprint = 'OTHER' })
Assert ((Select-UsableCertificate $certificates $subject $now).Thumbprint -ceq 'NEWER') 'the newest of this machine with its key and a month or more left'
Assert ($null -eq (Select-UsableCertificate @($certificates[2], $certificates[3], $certificates[4]) $subject $now)) 'none: one about to expire, one without its key, another machine''s'

Write-Host 'HC360''s check, as Windows reads its command line'
$arguments = Get-CheckArguments 'nanahospitals.onmicrosoft.com' '6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f' 'ABCDEF0123' 'b!x4Abc-_9' 'HC360'
Assert (($arguments -join ' ') -ceq 'documents check --tenant nanahospitals.onmicrosoft.com --client 6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f --thumbprint ABCDEF0123 --drive b!x4Abc-_9 --folder HC360') 'each value after its name'
Assert ((Get-CheckArguments 'a' 'b' 'c' 'd' 'HC360 Copies')[-1] -ceq 'HC360 Copies') 'a folder with a space is one argument, which PowerShell quotes'
Assert (Test-Throws { Get-CheckArguments 'a' 'b' 'c' 'd' 'HC360" --drive other' } 'holds a quote') 'a value with a quote is refused, not split'

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
