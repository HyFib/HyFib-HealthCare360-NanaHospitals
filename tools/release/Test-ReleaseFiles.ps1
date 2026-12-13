#Requires -Version 7.2
<#
.SYNOPSIS
    Checks the files a release attaches, before it attaches them: SHA256SUMS.txt covers each one and matches it, and HC360
    Desktop's signed manifest describes the package beside it.

.DESCRIPTION
    The release workflow attaches the files its release job names (release.yml) and the hospital checks each of them
    against SHA256SUMS.txt (docs/deployment/DEPLOYMENT.md, section 1). This checks, in the artifacts folder:
      - SHA256SUMS.txt: each line is "<sha256>  <file>", names a file of the folder once, and its SHA-256 matches;
      - each pattern the release attaches matches a file, and every file it would attach, but SHA256SUMS.txt itself, is
        listed there;
      - HC360 Desktop's manifest, when there is one (always with -RequireSigned): one package, one manifest and one
        signature; the manifest names the package's file, size, SHA-256 and version, and a minimum server version HC360
        reads; the signature file names its algorithm and a key id;
      - with -PublicKeyPem, that the signature is that key's and verifies over the manifest's bytes, as HC360 checks it
        (ReleasePackages). The release itself checks the signature with HC360's own code and the keys built into it
        (desktop verify); this is for a rehearsal signed with a throwaway key no HC360 trusts.
    PowerShell 7 (the release workflow's): it reads the public key with .NET's ECDsa. Exit code 1, with the reasons, when
    a check fails.

.EXAMPLE
    # The bundle job of a tag's release, once the signature is listed in SHA256SUMS.txt.
    ./tools/release/Test-ReleaseFiles.ps1 -ArtifactsDir artifacts -RequireSigned

.EXAMPLE
    # The rehearsal: signed with a throwaway key, whose public key is checked too.
    ./tools/release/Test-ReleaseFiles.ps1 -ArtifactsDir artifacts -RequireSigned -PublicKeyPem $env:RUNNER_TEMP/throwaway.pem
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ArtifactsDir,
    # The files the release job attaches: keep in step with "Attach packages to the GitHub release" in release.yml.
    [string[]] $Attach = @('*.zip', 'HC360-Setup-*.exe', '*.manifest.json', '*.manifest.sig', '*.cdx.json', 'SHA256SUMS.txt'),
    # HC360 Desktop's package must be signed: its manifest and signature must be there.
    [switch] $RequireSigned,
    # A file holding the PUBLIC KEY PEM the signature must verify with.
    [string] $PublicKeyPem
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$problems = New-Object System.Collections.Generic.List[string]
$checked = New-Object System.Collections.Generic.List[string]
function Add-Problem([string] $Text) { $problems.Add($Text) }

$folder = (Resolve-Path -LiteralPath $ArtifactsDir).ProviderPath
$files = @(Get-ChildItem -LiteralPath $folder -File)
function Get-Sha256Of([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# ---------------------------------------------------------------- SHA256SUMS.txt
$sumsPath = Join-Path $folder 'SHA256SUMS.txt'
$listed = @{}
if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) {
    Add-Problem 'There is no SHA256SUMS.txt.'
}
else {
    $number = 0
    foreach ($line in [System.IO.File]::ReadAllLines($sumsPath)) {
        $number++
        if (-not $line.Trim()) { continue }
        if ($line -notmatch '^(?<hash>[0-9a-f]{64})  (?<name>[^\\/]+)$') { Add-Problem "SHA256SUMS.txt line $number is not ""<sha256>  <file>"": $line"; continue }
        $name = $Matches['name']; $hash = $Matches['hash']
        if ($listed.ContainsKey($name)) { Add-Problem "SHA256SUMS.txt lists $name twice."; continue }
        $listed[$name] = $hash
        $path = Join-Path $folder $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Add-Problem "SHA256SUMS.txt lists $name, which is not there."; continue }
        if ((Get-Sha256Of $path) -cne $hash) { Add-Problem "$name does not match its SHA-256 in SHA256SUMS.txt." }
    }
    $checked.Add("SHA256SUMS.txt lists $($listed.Count) file(s), each there and matching")
}

# ---------------------------------------------------------------- what the release attaches
$attached = New-Object System.Collections.Generic.SortedSet[string] ([StringComparer]::Ordinal)
foreach ($pattern in $Attach) {
    $matched = @($files | Where-Object { $_.Name -like $pattern })
    if ($matched.Count -eq 0) {
        # Without a signature there is no manifest to attach: that is checked below.
        if (-not $RequireSigned -and $pattern -like '*.manifest.*') { continue }
        Add-Problem "Nothing matches $pattern, which the release attaches."
    }
    foreach ($file in $matched) { $null = $attached.Add($file.Name) }
}
foreach ($name in $attached) {
    if ($name -ne 'SHA256SUMS.txt' -and -not $listed.ContainsKey($name)) { Add-Problem "$name is attached to the release but not listed in SHA256SUMS.txt." }
}
$checked.Add("the release attaches $($attached.Count) file(s): $(@($attached) -join ', ')")

# ---------------------------------------------------------------- HC360 Desktop's signed manifest
$packagePattern = '^HC360-Desktop-(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)-(?<runtime>win-[a-z0-9]+)\.zip$'
$packages = @($files | Where-Object { $_.Name -match $packagePattern })
$manifests = @($files | Where-Object { $_.Name -like '*.manifest.json' })
$signatures = @($files | Where-Object { $_.Name -like '*.manifest.sig' })
if ($RequireSigned -or $manifests.Count -gt 0 -or $signatures.Count -gt 0) {
    if ($packages.Count -ne 1) { Add-Problem "Expected one HC360-Desktop-<version>-<runtime>.zip, found $($packages.Count)." }
    elseif ($manifests.Count -ne 1 -or $signatures.Count -ne 1) { Add-Problem "Expected one manifest and one signature beside $($packages[0].Name), found $($manifests.Count) and $($signatures.Count)." }
    else {
        $package = $packages[0]
        $null = $package.Name -match $packagePattern
        $version = $Matches['version']
        $manifestPath = Join-Path $folder ($package.BaseName + '.manifest.json')
        $signaturePath = Join-Path $folder ($package.BaseName + '.manifest.sig')
        if (-not (Test-Path -LiteralPath $manifestPath) -or -not (Test-Path -LiteralPath $signaturePath)) {
            Add-Problem "The manifest and signature are not named after $($package.Name)."
        }
        else {
            $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
            $manifest = $null; $signature = $null
            try { $manifest = [System.Text.Encoding]::UTF8.GetString($manifestBytes) | ConvertFrom-Json } catch { Add-Problem "$(Split-Path -Leaf $manifestPath) is not JSON." }
            try { $signature = Get-Content -LiteralPath $signaturePath -Raw | ConvertFrom-Json } catch { Add-Problem "$(Split-Path -Leaf $signaturePath) is not JSON." }
            if ($manifest) {
                $fields = @($manifest.PSObject.Properties.Name)
                foreach ($field in 'format', 'product', 'version', 'file', 'size', 'sha256', 'releasedAt', 'minimumServerVersion') {
                    if ($fields -notcontains $field) { Add-Problem "The manifest has no $field." }
                }
                if ($fields -contains 'format' -and $manifest.format -ne 1) { Add-Problem "The manifest's format is $($manifest.format), not 1." }
                if ($fields -contains 'product' -and $manifest.product -cne 'HC360 Desktop') { Add-Problem "The manifest is for $($manifest.product), not HC360 Desktop." }
                if ($fields -contains 'version' -and $manifest.version -cne $version) { Add-Problem "The manifest says version $($manifest.version); the package is $version." }
                if ($fields -contains 'file' -and $manifest.file -cne $package.Name) { Add-Problem "The manifest names $($manifest.file), not $($package.Name)." }
                if ($fields -contains 'size' -and [long] $manifest.size -ne $package.Length) { Add-Problem "The manifest says $($manifest.size) bytes; the package is $($package.Length)." }
                if ($fields -contains 'sha256' -and $manifest.sha256 -cne (Get-Sha256Of $package.FullName)) { Add-Problem 'The manifest''s SHA-256 is not the package''s.' }
                if ($fields -contains 'minimumServerVersion' -and "$($manifest.minimumServerVersion)" -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?$') {
                    Add-Problem "The manifest's minimum server version, $($manifest.minimumServerVersion), is not a release version."
                }
                if ($manifestBytes.Length -ge 3 -and $manifestBytes[0] -eq 0xEF -and $manifestBytes[1] -eq 0xBB -and $manifestBytes[2] -eq 0xBF) { Add-Problem 'The manifest starts with a byte order mark.' }
                $checked.Add("$(Split-Path -Leaf $manifestPath) describes $($package.Name): HC360 Desktop $version, $($package.Length) bytes, for servers $($manifest.minimumServerVersion) and later")
            }
            if ($signature) {
                $sigFields = @($signature.PSObject.Properties.Name)
                if ($sigFields -notcontains 'algorithm' -or $signature.algorithm -cne 'ECDSA-P256-SHA256') { Add-Problem 'The signature file does not say ECDSA-P256-SHA256.' }
                if ($sigFields -notcontains 'keyId' -or "$($signature.keyId)" -notmatch '^[0-9a-f]{16}$') { Add-Problem 'The signature file names no key id.' }
                if ($sigFields -notcontains 'signature') { Add-Problem 'The signature file holds no signature.' }
                elseif ($PublicKeyPem) {
                    $key = [System.Security.Cryptography.ECDsa]::Create()
                    try {
                        $key.ImportFromPem((Get-Content -LiteralPath $PublicKeyPem -Raw))
                        $spki = $key.ExportSubjectPublicKeyInfo()
                        $keyId = -join ([System.Security.Cryptography.SHA256]::HashData($spki)[0..7] | ForEach-Object { $_.ToString('x2') })
                        $raw = [Convert]::FromBase64String($signature.signature)
                        if ($signature.keyId -cne $keyId) { Add-Problem "The signature names key $($signature.keyId), not $keyId." }
                        elseif ($raw.Length -ne 64 -or -not $key.VerifyData($manifestBytes, $raw, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) {
                            Add-Problem "The signature does not verify with key $keyId."
                        }
                        else { $checked.Add("the signature verifies over the manifest's bytes with key $keyId") }
                    }
                    finally { $key.Dispose() }
                }
            }
        }
    }
}

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { Write-Host "FAIL  $problem" }
    exit 1
}
foreach ($line in $checked) { Write-Host "ok    $line" }
# Said outright: a caller in the same PowerShell reads $LASTEXITCODE, which a script that only falls through leaves unset.
exit 0
