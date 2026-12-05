<#
.SYNOPSIS
    Checks how Install-HC360LabAgent.ps1 sets up the backup witness (SRS BKS-04) in the PowerShell that runs this script:
    the folders it refuses before anything changes, and the arguments it gives 'HC360LabAgent.exe witness'. CI runs it in
    Windows PowerShell 5.1 and in PowerShell 7, the two the installer runs in.

.DESCRIPTION
    Runs the installer's own Get-BackupWitnessPlan, taken from the script itself (running the installer would install the
    agent), and checks where the installer calls it and what it does with the plan. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$installer = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360LabAgent.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installer, [ref] $null, [ref] $null)
$functions = 'Get-BackupWitnessPlan', 'Set-BackupWitnessFolders'
foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($functions -contains $function.Name) { . ([scriptblock]::Create($function.Extent.Text)) }
}
foreach ($name in $functions) {
    if (-not (Get-Command -Name $name -CommandType Function -ErrorAction SilentlyContinue)) { throw "Install-HC360LabAgent.ps1 no longer defines $name." }
}

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

# The message the plan refuses with, or $null when it does not.
function Get-Refusal([hashtable] $Parameters) {
    try { $null = Get-BackupWitnessPlan @Parameters; return $null }
    catch { return $_.Exception.Message }
}

Write-Host "PowerShell $($PSVersionTable.PSVersion) ($($PSVersionTable.PSEdition))"

Write-Host 'The installer takes the witness''s parameters'
$parameters = @{}
foreach ($parameter in $ast.ParamBlock.Parameters) { $parameters[$parameter.Name.VariablePath.UserPath] = $parameter }
Assert ($parameters.ContainsKey('BackupSyncedFolder') -and $parameters.ContainsKey('BackupVaultDir')) '-BackupSyncedFolder and -BackupVaultDir exist'
Assert ($parameters.ContainsKey('BackupVaultQuotaGb') -and $parameters['BackupVaultQuotaGb'].DefaultValue.Extent.Text -eq '120') '-BackupVaultQuotaGb is 120 GB unless given'
Assert ($parameters['BackupVaultQuotaGb'].Attributes.Extent.Text -contains '[ValidateRange(1, 100000)]') 'and is from 1 to 100000 GB'
foreach ($switch in 'BackupDatabaseOnly', 'NoBackupWitness') {
    Assert ($parameters.ContainsKey($switch) -and $parameters[$switch].StaticType -eq [System.Management.Automation.SwitchParameter]) "-$switch is a switch"
}

$config = 'C:\ProgramData\HyFib\HC360LabAgent\agent.json'
$synced = 'C:\Users\lab\OneDrive - Nana Hospitals\HC360-Backups'
Write-Host 'Without the witness''s parameters it is left as it is'
Assert ($null -eq (Get-BackupWitnessPlan -SyncedFolder '' -VaultDir '' -QuotaGb 120 -ConfigPath $config)) 'no plan'

Write-Host 'With a synced folder and a vault, the agent is told both, the quota and its configuration'
$plan = Get-BackupWitnessPlan -SyncedFolder "$synced\" -VaultDir 'D:\HC360-Vault' -QuotaGb 80 -ConfigPath $config
Assert (($plan.Arguments -join '|') -eq "witness|--synced-folder|$synced|--vault|D:\HC360-Vault|--quota-gb|80|--config|$config") 'the arguments, the trailing \ dropped'
Assert ($plan.SyncedFolder -eq $synced -and $plan.VaultDir -eq 'D:\HC360-Vault') 'and the two folders, for the installer to prepare'
$plan = Get-BackupWitnessPlan -SyncedFolder $synced -VaultDir 'D:\HC360-Vault' -QuotaGb 120 -DatabaseOnly -ConfigPath $config
Assert ($plan.Arguments[-1] -eq '--database-only') '-BackupDatabaseOnly asks for the backups'' own files alone'

Write-Host 'A vault OneDrive would reach, or a folder that is not on a drive of this PC, is refused before anything changes'
$refusal = Get-Refusal @{ SyncedFolder = $synced; VaultDir = "$synced\vault"; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'must not be one inside the other') 'a vault inside the synced folder'
$refusal = Get-Refusal @{ SyncedFolder = 'D:\HC360-Vault\Backups'; VaultDir = 'd:\hc360-vault\'; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'must not be one inside the other') 'a vault the synced folder is in, whatever its case'
$refusal = Get-Refusal @{ SyncedFolder = $synced; VaultDir = $synced.ToUpperInvariant(); QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'must not be one inside the other') 'the synced folder itself'
$refusal = Get-Refusal @{ SyncedFolder = $synced; VaultDir = 'C:\Users\lab\OneDrive - Personal\Vault'; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'is in a OneDrive folder') 'a vault in another OneDrive folder'
$refusal = Get-Refusal @{ SyncedFolder = '\\NAS\HC360-Backups'; VaultDir = 'D:\HC360-Vault'; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'not a full path on a drive of this PC') 'a network share'
$refusal = Get-Refusal @{ SyncedFolder = 'OneDrive\HC360-Backups'; VaultDir = 'D:\HC360-Vault'; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match 'not a full path') 'a relative path'
$refusal = Get-Refusal @{ SyncedFolder = ''; VaultDir = 'D:\HC360-Vault'; QuotaGb = 120; ConfigPath = $config }
Assert ($null -ne $refusal -and $refusal -match '-BackupSyncedFolder') 'a vault without a synced folder'

Write-Host '-NoBackupWitness stops it, and cannot be given with a synced folder'
$plan = Get-BackupWitnessPlan -SyncedFolder '' -VaultDir '' -QuotaGb 120 -Off -ConfigPath $config
Assert (($plan.Arguments -join '|') -eq "witness|--off|--config|$config" -and $null -eq $plan.SyncedFolder) 'witness --off'
Assert ($null -ne (Get-Refusal @{ SyncedFolder = $synced; VaultDir = ''; QuotaGb = 120; Off = $true; ConfigPath = $config })) 'not both'

Write-Host 'The installer plans before anything changes, and sets the witness up after the enrolment, before the service starts'
$text = [System.IO.File]::ReadAllText($installer)
$planAt = $text.IndexOf('$witness = Get-BackupWitnessPlan')
$stopAt = $text.IndexOf('$existing = Stop-Agent')
$enrolAt = $text.IndexOf('& $exePath enrol')
$setUpAt = $text.IndexOf('& $exePath @($witness.Arguments)')
$foldersAt = $text.IndexOf('Set-BackupWitnessFolders -SyncedFolder')
$startAt = $text.IndexOf("Start-Service -Name `$ServiceName")
Assert ($planAt -gt 0 -and $planAt -lt $stopAt) 'Get-BackupWitnessPlan runs before the agent is stopped'
Assert ($enrolAt -gt 0 -and $foldersAt -gt $enrolAt -and $setUpAt -gt $foldersAt -and $startAt -gt $setUpAt) 'the folders, then the witness command, after the enrolment and before the service starts'
$folders = $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Set-BackupWitnessFolders' }, $false)[0].Extent.Text
Assert ($folders -match 'New-AgentAcl -ServiceWrite') 'the vault is made with the agent''s rights, which it may change what is in'
Assert ($folders -match '\(OI\)\(CI\)RX') 'the agent''s service account may read the synced folder and all in it'
Assert ($folders -match 'attrib\.exe -U \+P') 'which is set to "Always keep on this device"'

if ($script:failures -gt 0) {
    Write-Host "$script:failures check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.' -ForegroundColor Green
