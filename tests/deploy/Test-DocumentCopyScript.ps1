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

Write-Host 'The folder the OneDrive app syncs'
$none = '{ "HealthCare360": { } }' | ConvertFrom-Json
$app = '{ "HealthCare360": { "DocumentCopy": { "SyncedFolder": "C:\\Users\\hc360\\OneDrive\\HC360 documents", "SyncedStorageGb": 5 } } }' | ConvertFrom-Json
Assert ((Select-SyncedFolder ' C:\OneDrive\HC360 ' $none $false) -ceq 'C:\OneDrive\HC360') 'as given'
Assert ($null -eq (Select-SyncedFolder '' $none $false)) 'none: the copies go to Microsoft 365'
Assert ((Select-SyncedFolder '' $app $false) -ceq 'C:\Users\hc360\OneDrive\HC360 documents') 'as set before, with -StorageGb alone'
Assert ($null -eq (Select-SyncedFolder '' $app $true)) 'not with Microsoft 365 given in its place'
Assert (Test-Throws { Select-SyncedFolder 'C:\OneDrive\HC360' $none $true } 'not both') 'one or the other'
Assert ((Remove-Setting $app "${Section}:SyncedFolder") -and -not (Find-Setting $app "${Section}:SyncedFolder") -and (Find-Setting $app "${Section}:SyncedStorageGb")) 'taken out alone, once Microsoft 365 takes its place'
Assert (-not (Remove-Setting $app "${Section}:SyncedFolder")) 'nothing to take out the second time'
Assert ($null -eq (Get-SyncedFolderProblem 'C:\Users\hc360\OneDrive\HC360 documents')) 'a full path is taken'
foreach ($wrong in '\\nas\documents', 'OneDrive\HC360', 'C:\', 'C:OneDrive', 'C:\One"Drive') { Assert ([bool] (Get-SyncedFolderProblem $wrong)) "$wrong is not" }
$before = ConvertTo-SettingTable $app
$changed = @($before.Keys | Where-Object { $_ -like "$Section*" })
$null = Remove-DocumentCopySettings $app
$changed += Set-Setting $app "${Section}:SyncedFolder" 'D:\OneDrive\HC360' -Replace
$changed += Set-Setting $app "${Section}:SyncedStorageGb" ([double] 100) -Replace
$written = ConvertTo-SettingTable (ConvertTo-SettingsJson $app $before $changed | ConvertFrom-Json)
Assert ($written["${Section}:SyncedFolder"] -ceq 'D:\OneDrive\HC360' -and [double] $written["${Section}:SyncedStorageGb"] -eq 100) 'written in place of what was set'

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
