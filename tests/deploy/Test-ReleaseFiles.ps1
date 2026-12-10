#Requires -Version 7.2
<#
.SYNOPSIS
    Checks tools/release/Test-ReleaseFiles.ps1, the release workflow's check of the files it attaches, on a release
    folder made here: packages, SBOMs, SHA256SUMS.txt and an HC360 Desktop manifest signed with a throwaway key.

.DESCRIPTION
    A release as the workflow makes it passes, signed and unsigned. Each fault the check is there for fails it: a file
    the release attaches but SHA256SUMS.txt leaves out, a file changed after it was listed, a line for a file that is not
    there, a manifest that does not describe its package, a signature by another key or over other bytes, and a signed
    release without its signature. Runs in PowerShell 7 on any system. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

$checker = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../tools/release/Test-ReleaseFiles.ps1')).ProviderPath
$shell = (Get-Process -Id $PID).Path
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-release-files-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$Utf8 = New-Object System.Text.UTF8Encoding $false
$version = '1.0.0-rc.1'
$desktop = "HC360-Desktop-$version-win-x64"

function Get-Sha256Of([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Get-KeyId([System.Security.Cryptography.ECDsa] $Key) {
    -join ([System.Security.Cryptography.SHA256]::HashData($Key.ExportSubjectPublicKeyInfo())[0..7] | ForEach-Object { $_.ToString('x2') })
}

# Signs the manifest's bytes as Sign-HC360Release.ps1 does: ECDSA P-256 / SHA-256, IEEE P1363, with the key's id.
function Write-Signature([string] $Folder, [System.Security.Cryptography.ECDsa] $Key) {
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $Folder "$desktop.manifest.json"))
    $signature = [ordered]@{ algorithm = 'ECDSA-P256-SHA256'; keyId = (Get-KeyId $Key); signature = [Convert]::ToBase64String($Key.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) }
    [System.IO.File]::WriteAllText((Join-Path $Folder "$desktop.manifest.sig"), (($signature | ConvertTo-Json) + "`n"), $Utf8)
}

function Write-Manifest([string] $Folder, [hashtable] $Change = @{}) {
    $zip = Get-Item -LiteralPath (Join-Path $Folder "$desktop.zip")
    $manifest = [ordered]@{
        format = 1; product = 'HC360 Desktop'; version = $version; file = $zip.Name; size = [long] $zip.Length
        sha256 = (Get-Sha256Of $zip.FullName); releasedAt = '2026-12-10T00:00:00Z'; minimumServerVersion = $version
    }
    foreach ($name in $Change.Keys) { $manifest[$name] = $Change[$name] }
    [System.IO.File]::WriteAllText((Join-Path $Folder "$desktop.manifest.json"), (($manifest | ConvertTo-Json) + "`n"), $Utf8)
}

function Write-Sums([string] $Folder, [string[]] $Except = @()) {
    $lines = Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' -and $Except -notcontains $_.Name } |
        Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-Sha256Of $_.FullName), $_.Name }
    [System.IO.File]::WriteAllLines((Join-Path $Folder 'SHA256SUMS.txt'), [string[]] $lines)
}

# A release folder as the bundle job leaves it: the packages, the installer, an SBOM, and, signed, the manifest and its
# signature, all listed in SHA256SUMS.txt.
function New-Release([string] $Name, [System.Security.Cryptography.ECDsa] $Key) {
    $folder = Join-Path $root $Name
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    foreach ($file in "HC360-Server-$version-win-x64.zip", "$desktop.zip", "HC360-LabAgent-$version-win-x64.zip", "HC360-Setup-$version-win-x64.exe", "HC360-Server-$version.cdx.json") {
        [System.IO.File]::WriteAllText((Join-Path $folder $file), "$file contents`n", $Utf8)
    }
    if ($Key) {
        Write-Manifest $folder
        Write-Signature $folder $Key
    }
    Write-Sums $folder
    return $folder
}

function Invoke-Checker([string] $Folder, [string[]] $Arguments = @()) {
    $output = & $shell -NoProfile -File $checker -ArtifactsDir $Folder @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
}

$key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$other = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    New-Item -ItemType Directory -Path $root | Out-Null
    $publicPem = Join-Path $root 'throwaway.pem'
    [System.IO.File]::WriteAllText($publicPem, $key.ExportSubjectPublicKeyInfoPem(), $Utf8)
    $signedArgs = @('-RequireSigned', '-PublicKeyPem', $publicPem)

    Write-Host 'A release as the workflow makes it passes'
    $good = New-Release 'signed' $key
    $run = Invoke-Checker $good $signedArgs
    Assert ($run.ExitCode -eq 0) "signed, with its key checked (exit code $($run.ExitCode)) $($run.Output)"
    Assert ($run.Output -match "verifies over the manifest's bytes with key $(Get-KeyId $key)") 'and it says which key the signature verifies with'
    $unsigned = New-Release 'unsigned' $null
    $run = Invoke-Checker $unsigned
    Assert ($run.ExitCode -eq 0) "unsigned, as a pull request's run makes it (exit code $($run.ExitCode)) $($run.Output)"

    # The workflow runs it in its own PowerShell and reads $LASTEXITCODE: a pass must set it to 0, not leave it unset.
    $LASTEXITCODE = $null
    $null = & $checker -ArtifactsDir $unsigned 6>&1
    Assert ($LASTEXITCODE -eq 0) "run in the same PowerShell, a pass sets `$LASTEXITCODE to 0 (found: $(if ($null -eq $LASTEXITCODE) { 'unset' } else { $LASTEXITCODE }))"

    Write-Host 'SHA256SUMS.txt must cover every file the release attaches'
    $folder = New-Release 'unlisted' $key
    Write-Sums $folder -Except "HC360-Setup-$version-win-x64.exe"
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'HC360-Setup-.* is attached to the release but not listed') "a file left out fails it $($run.Output)"
    $folder = New-Release 'changed' $key
    Add-Content -LiteralPath (Join-Path $folder "HC360-Server-$version-win-x64.zip") 'changed'
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'HC360-Server-.* does not match its SHA-256') "a file changed after it was listed fails it $($run.Output)"
    $folder = New-Release 'missing' $key
    Remove-Item -LiteralPath (Join-Path $folder "HC360-LabAgent-$version-win-x64.zip")
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'lists HC360-LabAgent-.*, which is not there') "a listed file that is not there fails it $($run.Output)"
    $folder = New-Release 'no-sbom' $key
    Remove-Item -LiteralPath (Join-Path $folder "HC360-Server-$version.cdx.json")
    Write-Sums $folder
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'Nothing matches \*\.cdx\.json') "a kind of file the release attaches that is missing fails it $($run.Output)"

    Write-Host 'The manifest must describe its package, and be signed by the key'
    foreach ($case in @(
            @{ Change = @{ size = 1 }; Expect = 'says 1 bytes'; What = 'another size' },
            @{ Change = @{ sha256 = ('0' * 64) }; Expect = 'SHA-256 is not the package'; What = 'another SHA-256' },
            @{ Change = @{ version = '1.0.0' }; Expect = 'says version 1.0.0; the package is 1.0.0-rc.1'; What = 'another version' },
            @{ Change = @{ minimumServerVersion = 'any' }; Expect = 'minimum server version, any, is not'; What = 'an unreadable minimum server version' })) {
        $folder = New-Release "manifest-$($case.What -replace '\W', '-')" $key
        Write-Manifest $folder $case.Change
        Write-Signature $folder $key
        Write-Sums $folder
        $run = Invoke-Checker $folder $signedArgs
        Assert ($run.ExitCode -eq 1 -and $run.Output -match [regex]::Escape($case.Expect)) "a manifest with $($case.What), even signed, fails it $($run.Output)"
    }
    $folder = New-Release 'other-key' $other
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match "names key $(Get-KeyId $other), not $(Get-KeyId $key)") "a signature by another key fails it $($run.Output)"
    $folder = New-Release 'tampered' $key
    $manifestPath = Join-Path $folder "$desktop.manifest.json"
    [System.IO.File]::WriteAllText($manifestPath, ([System.IO.File]::ReadAllText($manifestPath) -replace '"releasedAt": "[^"]+"', '"releasedAt": "2027-01-01T00:00:00Z"'), $Utf8)
    Write-Sums $folder
    $run = Invoke-Checker $folder $signedArgs
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'does not verify with key') "a manifest changed after it was signed fails it $($run.Output)"
    $run = Invoke-Checker $unsigned @('-RequireSigned')
    Assert ($run.ExitCode -eq 1 -and $run.Output -match 'Expected one manifest and one signature') "a release that must be signed and is not fails it $($run.Output)"
}
finally {
    $key.Dispose()
    $other.Dispose()
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

# The release job attaches what Test-ReleaseFiles.ps1 checks: the patterns are the same in both.
Write-Host 'The check and the release job name the same files'
$workflow = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../.github/workflows/release.yml')) -replace "`r`n", "`n"
$attachBlock = [regex]::Match($workflow, '(?ms)- name: Attach packages to the GitHub release\n.*?          files: \|\n(?<files>(?:            \S.*\n)+)')
Assert $attachBlock.Success 'the release job lists the files it attaches'
if ($attachBlock.Success) {
    $workflowFiles = @($attachBlock.Groups['files'].Value -split "`n" | Where-Object { $_.Trim() } | ForEach-Object { ($_.Trim() -replace '^artifacts/', '') })
    $checkerAst = [System.Management.Automation.Language.Parser]::ParseFile($checker, [ref] $null, [ref] $null)
    $attachParameter = $checkerAst.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'Attach' }
    $checkerFiles = @(& ([scriptblock]::Create($attachParameter.DefaultValue.Extent.Text)))
    Assert ((@($workflowFiles) -join ',') -eq (@($checkerFiles) -join ',')) "release.yml: $(@($workflowFiles) -join ', '); Test-ReleaseFiles.ps1: $(@($checkerFiles) -join ', ')"
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
