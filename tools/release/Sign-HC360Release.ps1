#Requires -Version 5.1
<#
.SYNOPSIS
    Signs the HC360 Desktop package of a release, so that HC360 Desktop can update itself from the Server Node (SRS DED-18).

.DESCRIPTION
    The release workflow runs it after Publish-HC360.ps1. Next to HC360-Desktop-<version>-<runtime>.zip it writes:
      HC360-Desktop-<version>-<runtime>.manifest.json  the product, version, file name, size and SHA-256 of the package,
                                                       when it was released, and the oldest server it works with
      HC360-Desktop-<version>-<runtime>.manifest.sig   an ECDSA P-256 / SHA-256 signature of the manifest's bytes with
                                                       HyFib's release signing key, and that key's id
    First it checks that the HC360Desktop.exe in the package is the version its name says.

    The key is read from the HC360_RELEASE_SIGNING_KEY environment variable, never from a parameter, so it appears on no
    command line and in no log: a PKCS#8 private key in PEM form, the release workflow's secret. Without it
    the package is not signed: the script says so, in the job summary too, and succeeds. The release workflow then stops
    before it publishes anything, since no release is made unsigned; a pull request's run of the release build goes on
    unsigned. HC360 Desktop never installs an unsigned package by itself.

    -NewKey makes HyFib's key pair, once, without writing the private key to any disk, so the computer needs no disk
    encryption. The key is made in memory and shown once in the window, for a copy kept offline (on paper in the safe, or
    in the company password manager); the copy is typed or pasted back and compared line by line before anything is
    stored. Then GitHub CLI (gh) stores the key as the secret of the release workflow's release-signing environment
    (never a repository secret, which any workflow run on a branch could read), reading it on standard input, and the
    window is cleared. The environment must be there first (docs/deployment/DEPLOYMENT.md, "The release signing
    environment"). The script never puts the key on a command line, the clipboard, a file or PowerShell's output,
    and does not start while PowerShell transcription or module logging is on by policy. The public key is printed,
    with its id, for src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs.

    Windows only (Windows CNG handles the keys), in Windows PowerShell 5.1 and PowerShell 7. Exit code 1 when it fails.

.EXAMPLE
    # The release workflow: the key comes from its secret.
    .\tools\release\Sign-HC360Release.ps1 -ArtifactsDir .\artifacts

.EXAMPLE
    # Once, on a computer HyFib controls, with GitHub CLI signed in as an administrator of the repository: makes the key
    # pair, has you copy the private key and type the copy back, then stores the key as the release workflow's secret.
    .\tools\release\Sign-HC360Release.ps1 -NewKey
#>
[CmdletBinding(DefaultParameterSetName = 'Sign')]
param(
    # The release's packages; by default the repository's artifacts folder, where Publish-HC360.ps1 puts them.
    [Parameter(ParameterSetName = 'Sign')] [string] $ArtifactsDir,
    # Markdown for the job summary, and name=value outputs for the steps after (signed, keyId, package).
    [Parameter(ParameterSetName = 'Sign')] [string] $SummaryPath = $env:GITHUB_STEP_SUMMARY,
    [Parameter(ParameterSetName = 'Sign')] [string] $OutputPath = $env:GITHUB_OUTPUT,
    # The oldest server the package works with. By default the release's major and minor version, patch 0: a patch
    # release of HC360 Desktop works with every server of its minor version. A release candidate of a new minor version
    # (1.0.0-rc.1) comes before that version's own release, so by default it needs its own server, not 1.0.0, which its
    # server is not yet (Get-MinimumServerVersion).
    [Parameter(ParameterSetName = 'Sign')] [string] $MinimumServerVersion,
    [Parameter(ParameterSetName = 'NewKey', Mandatory)] [switch] $NewKey,
    # The repository whose release workflow signs with the key, the environment its signing job runs in, and the
    # environment's secret that holds the key. A key made to replace the current one goes to a secret of its own until the
    # release that trusts it is out (docs/security/SECURITY.md, "Rotating it").
    [Parameter(ParameterSetName = 'NewKey')] [ValidatePattern('^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$')] [string] $Repository = 'HyFib/HyFib-HealthCare360-NanaHospitals',
    [Parameter(ParameterSetName = 'NewKey')] [ValidatePattern('^[A-Za-z0-9._-]+$')] [string] $Environment = 'release-signing',
    [Parameter(ParameterSetName = 'NewKey')] [ValidatePattern('^[A-Z][A-Z0-9_]*$')] [string] $SecretName = 'HC360_RELEASE_SIGNING_KEY'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$KeyVariable = 'HC360_RELEASE_SIGNING_KEY'
# The PEM label of a PKCS#8 private key, put together here so the script itself never looks like a key to a secret scan.
$PrivateKeyLabel = 'PRIVATE' + ' KEY'
$Product = 'HC360 Desktop'
$Algorithm = 'ECDSA-P256-SHA256'
# A P-256 public key's SubjectPublicKeyInfo up to its point: id-ecPublicKey, prime256v1, an uncompressed point (04 X Y).
$SpkiPrefix = [byte[]] @(0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE,
    0x3D, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04)
$PackagePattern = '^HC360-Desktop-(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)-(?<runtime>win-[a-z0-9]+)\.zip$'
$Utf8 = New-Object System.Text.UTF8Encoding $false

function Write-Utf8File([string] $Path, [string] $Text) { [System.IO.File]::WriteAllText($Path, $Text, $Utf8) }

function ConvertTo-HexString([byte[]] $Bytes) { -join ($Bytes | ForEach-Object { $_.ToString('x2') }) }

function Get-Sha256([byte[]] $Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return , $sha.ComputeHash($Bytes) } finally { $sha.Dispose() }
}

# The key's SubjectPublicKeyInfo (DER), as HC360 reads a release key (ReleaseKey.FromSubjectPublicKeyInfo).
function Get-SubjectPublicKeyInfo([System.Security.Cryptography.ECDsa] $Key) {
    $point = $Key.ExportParameters($false).Q
    if ($Key.KeySize -ne 256 -or $point.X.Length -ne 32 -or $point.Y.Length -ne 32) { throw 'The release signing key must be an ECDSA key on the P-256 curve.' }
    return , [byte[]] ($SpkiPrefix + $point.X + $point.Y)
}

# A key's id: the first 8 bytes of the SHA-256 of its SubjectPublicKeyInfo, in lower-case hex (ReleaseKey.Id).
function Get-KeyId([byte[]] $SubjectPublicKeyInfo) { ConvertTo-HexString ((Get-Sha256 $SubjectPublicKeyInfo)[0..7]) }

function ConvertTo-Pem([string] $Label, [byte[]] $Der) {
    $base64 = [Convert]::ToBase64String($Der)
    $lines = for ($i = 0; $i -lt $base64.Length; $i += 64) { $base64.Substring($i, [Math]::Min(64, $base64.Length - $i)) }
    return (@("-----BEGIN $Label-----") + $lines + @("-----END $Label-----")) -join "`n"
}

# The private key from a PKCS#8 PEM. Its bytes are cleared once Windows has the key.
function Read-SigningKey([string] $Pem) {
    $match = [regex]::Match($Pem, "-----BEGIN $PrivateKeyLabel-----(?<body>[A-Za-z0-9+/=\s]+)-----END $PrivateKeyLabel-----")
    if (-not $match.Success) { throw "$KeyVariable is not a PKCS#8 private key PEM ($PrivateKeyLabel)." }
    $der = [Convert]::FromBase64String(($match.Groups['body'].Value -replace '\s', ''))
    try {
        $cng = [System.Security.Cryptography.CngKey]::Import($der, [System.Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
    }
    catch {
        throw "$KeyVariable could not be read as an ECDSA P-256 private key."
    }
    finally {
        [Array]::Clear($der, 0, $der.Length)
    }
    $key = New-Object System.Security.Cryptography.ECDsaCng $cng
    $null = Get-SubjectPublicKeyInfo $key
    return $key
}

function Write-Summary([string[]] $Lines) {
    if ($SummaryPath) { [System.IO.File]::AppendAllText($SummaryPath, (($Lines -join "`n") + "`n"), $Utf8) }
}

function Write-Outputs([hashtable] $Values) {
    if ($OutputPath) { [System.IO.File]::AppendAllText($OutputPath, ((($Values.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join "`n") + "`n"), $Utf8) }
}

# The oldest server a package of $Version works with, by default: its major and minor version, patch 0, so that a patch
# release works with every server of its minor version. A pre-release of that .0 version itself (1.0.0-rc.1) needs its
# own server instead: HC360 orders 1.0.0-rc.1 before 1.0.0 (ReleaseVersion), so "1.0.0 or later" would make the release
# candidate's own server refuse its HC360 Desktop package (ReleasePackages.CheckServer). A pre-release of a patch
# (1.0.1-rc.1) still works with every server of its minor version.
function Get-MinimumServerVersion([string] $Version) {
    $parts = $Version -split '-', 2
    $numbers = $parts[0] -split '\.'
    $minimum = "$($numbers[0]).$($numbers[1]).0"
    $isDotZero = ($numbers.Count -lt 3 -or [int] $numbers[2] -eq 0) -and ($numbers.Count -lt 4 -or [int] $numbers[3] -eq 0)
    if ($parts.Count -eq 2 -and $isDotZero) { return "$minimum-$($parts[1])" }
    return $minimum
}

# The version HC360Desktop.exe in the package reports (its product version, without build metadata).
function Get-PackagedVersion([string] $Package) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Package)
    $temp = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-sign-' + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        $entry = $zip.GetEntry('HC360Desktop.exe')
        if (-not $entry) { throw "$(Split-Path -Leaf $Package) has no HC360Desktop.exe at its top level." }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $temp)
        return ((Get-Item -LiteralPath $temp).VersionInfo.ProductVersion -split '\+')[0].Trim()
    }
    finally {
        $zip.Dispose()
        Remove-Item -LiteralPath $temp -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- a new key pair (once)
# What would keep a copy of what the window shows: PowerShell transcription or module logging turned on by policy, for
# Windows PowerShell or PowerShell 7. Returns what is on, or $null. The key is written straight to the window, which a
# transcript someone starts does not record; a policy may record more.
function Get-LoggingPolicyProblem([string[]] $Roots = @('HKLM:\SOFTWARE\Policies', 'HKCU:\SOFTWARE\Policies')) {
    $on = @(foreach ($root in $Roots) {
            foreach ($shell in 'Microsoft\Windows\PowerShell', 'Microsoft\PowerShellCore') {
                foreach ($setting in @(@('Transcription', 'EnableTranscripting'), @('ModuleLogging', 'EnableModuleLogging'))) {
                    $key = Join-Path (Join-Path $root $shell) $setting[0]
                    $value = Get-ItemProperty -LiteralPath $key -Name $setting[1] -ErrorAction SilentlyContinue
                    if ($value -and "$($value.($setting[1]))" -eq '1') { "$key\$($setting[1])" }
                }
            }
        })
    if ($on.Count -eq 0) { return $null }
    return "PowerShell keeps a copy of what this window shows here ($($on -join ', ') is on), so the key is not made on this computer. Make it where PowerShell transcription and module logging are off."
}

# Runs GitHub CLI, giving it $InputText on standard input, never on its command line. Returns its exit code and what it
# wrote. PowerShell's own pipe to the program writes $OutputEncoding, here UTF-8 with no byte order mark: Windows
# PowerShell's other way, a process started with its input redirected, sends a byte order mark first wherever the
# console's code page is UTF-8, and that would become part of the secret.
function Invoke-Gh([string] $Path, [string[]] $Arguments, [string] $InputText) {
    $OutputEncoding = New-Object System.Text.UTF8Encoding $false
    $ErrorActionPreference = 'Continue'
    if ($InputText) { $written = $InputText | & $Path @Arguments 2>&1 }
    else { $written = & $Path @Arguments 2>&1 }
    $code = $LASTEXITCODE
    $text = (@($written) | ForEach-Object { "$_" }) -join "`n"
    return [pscustomobject]@{ ExitCode = $code; Output = $text; Error = $text }
}

# Shows the private key's lines straight in the window, not through PowerShell's output, so no transcript records them.
function Show-PrivateKey([string[]] $Lines) {
    [Console]::Out.WriteLine('')
    foreach ($line in $Lines) { [Console]::Out.WriteLine("    $line") }
    [Console]::Out.WriteLine('')
}

# Clears the window and the lines it keeps above it, so the key is not left in its scrollback.
function Clear-Window {
    if ([Console]::IsOutputRedirected) { return }
    [Console]::Clear()
    [Console]::Out.Write("$([char]27)[3J")
}

# The lines of the copy between its BEGIN and END lines, typed or pasted back: $Count of them, each asked for by its
# number, so that it is plain when the copy is done. BEGIN and END lines typed as well, and empty lines, are passed over.
# Fewer only when the input ends.
function Read-CopyLines([int] $Count) {
    $copy = New-Object System.Collections.Generic.List[string]
    while ($copy.Count -lt $Count) {
        [Console]::Out.Write("  line $($copy.Count + 1) of $($Count): ")
        $line = [Console]::In.ReadLine()
        if ($null -eq $line) { break }
        $line = $line.Trim()
        if ($line -and -not $line.StartsWith('-----')) { $copy.Add($line) }
    }
    return , $copy.ToArray()
}

# Waits for Enter, passing over a BEGIN or END line typed after the copy was read, so that it does not stand for Enter.
function Wait-Enter {
    do { $line = [Console]::In.ReadLine() } while ($null -ne $line -and $line.Trim().StartsWith('-----'))
}

# The numbers of the lines of $Copy that differ from the key's, capitals and small letters too.
function Get-CopyDifferences([string[]] $Key, [string[]] $Copy) {
    $count = [Math]::Max($Key.Count, $Copy.Count)
    return @(for ($i = 0; $i -lt $count; $i++) {
            $expected = if ($i -lt $Key.Count) { $Key[$i] } else { $null }
            $typed = if ($i -lt $Copy.Count) { $Copy[$i] } else { $null }
            if ($expected -cne $typed) { $i + 1 }
        })
}

# Why the environment the key goes to does not keep it to releases, or $null: GitHub's answers about it ($EnvironmentJson,
# from repos/<repository>/environments/<name>) and its deployment rules ($PoliciesJson, from .../deployment-branch-policies).
# It must wait for a required reviewer, admit only tags v*.*.* (no branch), and not let administrators pass its rules by.
# A tag pushed before the environment had these rules would have made it without them, open to every run.
function Get-EnvironmentProblem([string] $Name, [string] $EnvironmentJson, [string] $PoliciesJson) {
    try {
        $environment = $EnvironmentJson | ConvertFrom-Json
        $policies = $PoliciesJson | ConvertFrom-Json
    }
    catch { return "GitHub's answer about the $Name environment could not be read." }
    $problems = @()
    $rules = @(if ($environment.PSObject.Properties.Name -contains 'protection_rules') { $environment.protection_rules })
    $reviewers = @($rules | Where-Object { $_.type -eq 'required_reviewers' -and @($_.reviewers).Count -gt 0 })
    if ($reviewers.Count -eq 0) { $problems += 'it has no required reviewers' }
    elseif (@($reviewers | Where-Object { $_.PSObject.Properties.Name -contains 'prevent_self_review' -and $_.prevent_self_review -eq $true }).Count -eq 0) { $problems += 'its reviewers may approve a release they started (Prevent self-review is off)' }
    $branchPolicy = if ($environment.PSObject.Properties.Name -contains 'deployment_branch_policy') { $environment.deployment_branch_policy } else { $null }
    if (-not $branchPolicy -or $branchPolicy.custom_branch_policies -ne $true -or $branchPolicy.protected_branches -eq $true) { $problems += 'it does not admit selected tags alone' }
    $admitted = @(if ($policies.PSObject.Properties.Name -contains 'branch_policies') { $policies.branch_policies })
    if ($admitted.Count -ne 1 -or $admitted[0].name -ne 'v*.*.*' -or $admitted[0].type -ne 'tag') {
        $problems += "it admits $(@($admitted | ForEach-Object { "$($_.type) $($_.name)" }) -join ', ') instead of the tag v*.*.* alone"
    }
    if (-not ($environment.PSObject.Properties.Name -contains 'can_admins_bypass') -or $environment.can_admins_bypass -ne $false) { $problems += 'administrators may pass its rules by' }
    if ($problems.Count -eq 0) { return $null }
    return "The $Name environment does not keep the key to releases: $($problems -join '; '). Set it up as docs/deployment/DEPLOYMENT.md (""The release signing environment"") says, then run this again. Nothing was made or stored."
}

if ($NewKey) {
    if ($Host.Name -ne 'ConsoleHost') { throw 'Run -NewKey in a PowerShell window (Windows PowerShell or PowerShell 7), not in an editor.' }
    $logging = Get-LoggingPolicyProblem
    if ($logging) { throw $logging }
    $gh = @(Get-Command gh -CommandType Application -ErrorAction SilentlyContinue)
    if ($gh.Count -eq 0) { throw 'GitHub CLI is not installed: run "winget install --id GitHub.cli", open a new PowerShell window, run "gh auth login", then this again.' }
    $ghPath = $gh[0].Source
    $access = Invoke-Gh $ghPath @('secret', 'list', '--env', $Environment, '--repo', $Repository)
    if ($access.ExitCode -ne 0) { throw "GitHub CLI cannot manage the secrets of the $Environment environment of $Repository ($("$($access.Error)".Trim())). Make the environment first, as docs/deployment/DEPLOYMENT.md (""The release signing environment"") says, and run ""gh auth login"" as an administrator of the repository, then this again." }
    $environmentInfo = Invoke-Gh $ghPath @('api', "repos/$Repository/environments/$Environment")
    $policyInfo = Invoke-Gh $ghPath @('api', "repos/$Repository/environments/$Environment/deployment-branch-policies")
    if ($environmentInfo.ExitCode -ne 0 -or $policyInfo.ExitCode -ne 0) { throw "GitHub CLI cannot read the $Environment environment of $Repository ($("$($environmentInfo.Error) $($policyInfo.Error)".Trim())). Make it as docs/deployment/DEPLOYMENT.md (""The release signing environment"") says, then run this again." }
    $environmentProblem = Get-EnvironmentProblem $Environment $environmentInfo.Output $policyInfo.Output
    if ($environmentProblem) { throw $environmentProblem }

    $parameters = New-Object System.Security.Cryptography.CngKeyCreationParameters
    $parameters.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    # No name ([NullString], as PowerShell would pass $null as ""): a key that lives only in this process, never one kept
    # in the user's key store.
    $cng = [System.Security.Cryptography.CngKey]::Create([System.Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $parameters)
    if (-not $cng.IsEphemeral) {
        $cng.Delete()
        throw 'Windows kept the new key in its key store; it was deleted. Run -NewKey again.'
    }
    $key = New-Object System.Security.Cryptography.ECDsaCng $cng
    $spki = Get-SubjectPublicKeyInfo $key
    $pkcs8 = $cng.Export([System.Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
    try { $pem = ConvertTo-Pem $PrivateKeyLabel $pkcs8 }
    finally {
        [Array]::Clear($pkcs8, 0, $pkcs8.Length)
        $key.Dispose()
        $cng.Dispose()
    }
    $lines = $pem -split "`n"
    $keyId = Get-KeyId $spki

    # The lines between BEGIN and END, which are the key's own: BEGIN and END are the same for every key.
    $body = @($lines | Where-Object { -not $_.StartsWith('-----') })
    Write-Host "Release signing key $keyId is made, in memory only: nothing of its private key is written to this computer's disk."
    Write-Host 'The copy you make now and the GitHub secret will be its only copies.'
    $matched = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        Write-Host ''
        Write-Host "Copy all $($lines.Count) lines below exactly, capitals and small letters as they are, onto paper (or into the"
        Write-Host 'company password manager). No photograph, no screen sharing. Then press Enter: the window is cleared.'
        Show-PrivateKey $lines
        Wait-Enter
        Clear-Window
        Write-Host "Type (or paste) the $($body.Count) lines of your copy between its BEGIN and END lines, pressing Enter after each:"
        $copy = Read-CopyLines $body.Count
        Clear-Window
        $different = @(Get-CopyDifferences $body $copy)
        if ($different.Count -eq 0) { $matched = $true; break }
        Write-Host "Line(s) $($different -join ', ') of your copy, counted from the line after BEGIN, differ from the key." -ForegroundColor Yellow
        if ($attempt -lt 3) { Write-Host 'The key is shown again: put those lines right in your copy, then type them back again.' }
    }
    if (-not $matched) { throw 'Your copy did not match the key three times, so nothing was stored and this key is discarded. Destroy that copy and run -NewKey again.' }

    # The public key first, which is safe to share: shown, and kept in a file in this folder, so that it is there whatever
    # happens next, and after this window is closed.
    $publicPem = ConvertTo-Pem 'PUBLIC KEY' $spki
    $public = @("Release signing key $keyId. Its PUBLIC key, safe to share, for src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs:",
        '', '        ReleaseKey.FromPem("""') + @(($publicPem -split "`n") | ForEach-Object { "            $_" }) + @('            """),')
    Write-Host 'Your copy matches.' -ForegroundColor Green
    Write-Host ''
    foreach ($line in $public) { Write-Host $line }
    Write-Host ''
    $publicFile = Join-Path (Get-Location).ProviderPath "HC360-Release-Key-$keyId-public.txt"
    try {
        Write-Utf8File $publicFile (($public -join "`r`n") + "`r`n")
        Write-Host "The public key and its id are also in $publicFile."
    }
    catch { Write-Host "The public key could not be saved in $publicFile ($($_.Exception.Message)): copy it from this window." -ForegroundColor Yellow }

    Write-Host "Storing the private key as the $SecretName secret of the $Environment environment of $Repository ..."
    $stored = Invoke-Gh $ghPath @('secret', 'set', $SecretName, '--env', $Environment, '--repo', $Repository) $pem
    if ($stored.ExitCode -ne 0) {
        throw "The private key is NOT stored: GitHub CLI says: $("$($stored.Error)".Trim()) Your paper copy matches the key, so nothing is lost: type it in as the secret $SecretName of the $Environment environment on GitHub (the repository's Settings › Environments › $Environment), and the public key above holds. Or put right what GitHub CLI says and run this again, which makes a new key: then destroy this paper copy and the file."
    }
    Write-Host "Release signing key $keyId is stored as the $SecretName secret of the $Environment environment of $Repository." -ForegroundColor Green
    Write-Host 'Keep your paper copy offline, in the safe: with the secret, which nobody can read back, it is the key''s only copy.'
    Write-Host 'Send the public key above, and its id, to whoever adds it to ReleaseKeys.cs. Never the private key.'
    exit 0
}

# ---------------------------------------------------------------- the release's HC360 Desktop package
# Windows PowerShell has no $PSScriptRoot yet in the parameters of a script run with -File.
if (-not $ArtifactsDir) { $ArtifactsDir = Join-Path $PSScriptRoot '..\..\artifacts' }
$packages =@(Get-ChildItem -LiteralPath $ArtifactsDir -File | Where-Object { $_.Name -match $PackagePattern })
if ($packages.Count -ne 1) { throw "Expected one HC360-Desktop-<version>-<runtime>.zip in $ArtifactsDir, found $($packages.Count)." }
$package = $packages[0]
$null = $package.Name -match $PackagePattern
$version = $Matches['version']
$packaged = Get-PackagedVersion $package.FullName
if ($packaged -ne $version) { throw "$($package.Name) holds HC360Desktop.exe $packaged, not $version." }

$manifestPath = Join-Path $package.DirectoryName ($package.BaseName + '.manifest.json')
$signaturePath = Join-Path $package.DirectoryName ($package.BaseName + '.manifest.sig')
Remove-Item -LiteralPath $manifestPath, $signaturePath -ErrorAction SilentlyContinue

$pem = [Environment]::GetEnvironmentVariable($KeyVariable)
if ([string]::IsNullOrWhiteSpace($pem)) {
    $message = "$($package.Name) is not signed: the $KeyVariable secret is not set. HC360 Desktop installs only signed packages by itself, so the Server Node will not offer this version to workstations; they are upgraded with Install-HC360Desktop.ps1."
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::warning title=HC360 Desktop not signed::$message" } else { Write-Warning $message }
    Write-Summary @(
        '### HC360 Desktop package NOT signed',
        '',
        "The ``$KeyVariable`` secret is not set, so ``$($package.Name)`` has no signed manifest. HC360 Desktop installs only signed",
        'packages by itself: the Server Node will not offer this version to workstations, and they are upgraded with',
        '`Install-HC360Desktop.ps1` instead. How to set up the key: "Release signing key" in `docs/security/SECURITY.md`.')
    Write-Outputs @{ signed = 'false'; package = $package.FullName }
    exit 0
}

$key = Read-SigningKey $pem
$pem = $null
try {
    $spki = Get-SubjectPublicKeyInfo $key
    $keyId = Get-KeyId $spki
    if (-not $MinimumServerVersion) { $MinimumServerVersion = Get-MinimumServerVersion $version }

    $stream = [System.IO.File]::OpenRead($package.FullName)
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try { $hash = ConvertTo-HexString $sha.ComputeHash($stream) } finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }

    $manifest = [ordered]@{
        format               = 1
        product              = $Product
        version              = $version
        file                 = $package.Name
        size                 = [long] $package.Length
        sha256               = $hash
        releasedAt           = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
        minimumServerVersion = $MinimumServerVersion
    }
    # HC360 checks the signature of exactly these bytes, so the manifest is written once and signed as it is on disk.
    Write-Utf8File $manifestPath (($manifest | ConvertTo-Json) + "`n")
    $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
    $signature = $key.SignData($manifestBytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    if ($signature.Length -ne 64 -or -not $key.VerifyData($manifestBytes, $signature, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) {
        throw 'The signature just made does not verify.'
    }
    $signatureFile = [ordered]@{ algorithm = $Algorithm; keyId = $keyId; signature = [Convert]::ToBase64String($signature) }
    Write-Utf8File $signaturePath (($signatureFile | ConvertTo-Json) + "`n")
}
finally {
    $key.Dispose()
}

Write-Host "Signed $($package.Name) ($Product $version, $($package.Length) bytes) with release key $keyId."
Write-Summary @(
    '### HC360 Desktop package signed',
    '',
    "``$($package.Name)`` ($Product $version) is signed with release key ``$keyId``: ``$(Split-Path -Leaf $manifestPath)`` and",
    "``$(Split-Path -Leaf $signaturePath)`` are attached to the release. Workstations take it from the Server Node once it has",
    "the package (servers $MinimumServerVersion and later).")
Write-Outputs @{ signed = 'true'; keyId = $keyId; package = $package.FullName }
