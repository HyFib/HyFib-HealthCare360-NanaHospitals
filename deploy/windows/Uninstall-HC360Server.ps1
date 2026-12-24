#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Removes the HC360 Server service, its scheduled tasks, its firewall rules (the network lab analysers' rule included)
    and its program files, with what an update keeps of the build before. Hospital data is KEPT unless -RemoveData is given and confirmed by typing DELETE HOSPITAL DATA.

.EXAMPLE
    .\Uninstall-HC360Server.ps1
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server'),
    [string] $DataDir = (Join-Path $env:ProgramData 'HyFib\HealthCare360'),
    [switch] $RemoveData
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ServiceName = 'HC360Server'

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Delete Windows service')) {
        sc.exe delete $ServiceName | Out-Null
    }
}

# Every scheduled task Install-HC360Server.ps1 registers, by name, and the disk encryption check earlier builds
# registered: HC360 Desktop's update task, in the same folder, is left to its own uninstaller
# (tests/deploy/Test-CertificateProbeTask.ps1 checks the list against the installer).
foreach ($task in 'HC360 disk encryption check', 'HC360 database watchdog', 'HC360 certificate probe') {
    Get-ScheduledTask -TaskName $task -TaskPath '\HyFib\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
}
# Every firewall group Install-HC360Server.ps1 makes rules in (tests/deploy/Test-InstallerFirewall.ps1 checks the list
# against the installer): HC360's own ports, and the ports network lab analysers connect to (-LabPorts).
foreach ($group in 'HyFib HealthCare360', 'HyFib HealthCare360 lab analysers') {
    Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}

if ((Test-Path $InstallDir) -and $PSCmdlet.ShouldProcess($InstallDir, 'Remove program files')) {
    Remove-Item -Path $InstallDir -Recurse -Force
}
# What an update keeps and adds (Invoke-HC360Deployment.ps1 -Mode Update): the program files of the build before, beside
# the server's, and "Update HealthCare360" in the Start menu with the program it starts.
$updateLeft = @("$($InstallDir.TrimEnd('\')).previous", (Join-Path $env:ProgramFiles 'HyFib\HC360 Update'),
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Update HealthCare360.lnk'))
foreach ($path in $updateLeft) {
    if ((Test-Path -LiteralPath $path) -and $PSCmdlet.ShouldProcess($path, 'Remove')) { Remove-Item -LiteralPath $path -Recurse -Force }
}

if ($RemoveData) {
    Write-Warning "This permanently deletes $($DataDir): encryption keys, certificates, uploaded documents and local backups."
    Write-Warning 'Without the keys, existing backups and encrypted fields can no longer be read. The PostgreSQL database is not touched.'
    $answer = Read-Host 'Type DELETE HOSPITAL DATA to continue'
    if ($answer -ceq 'DELETE HOSPITAL DATA') {
        Remove-Item -Path $DataDir -Recurse -Force
        Write-Host 'Data folder removed.'
    }
    else {
        Write-Host 'Kept the data folder.'
    }
}
else {
    Write-Host "Kept hospital data in $DataDir (configuration, keys, certificates, documents, backups)."
}
