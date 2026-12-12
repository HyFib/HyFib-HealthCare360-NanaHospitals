<#
.SYNOPSIS
    Checks the release workflow's signing of the HC360 Desktop package (tools/release/Sign-HC360Release.ps1, SRS DED-18)
    with a throwaway key, in the PowerShell that runs this script. CI runs it in Windows PowerShell 5.1 and in
    PowerShell 7; the release workflow runs the script in PowerShell 7.

.DESCRIPTION
    Makes a key pair with -NewKey, as HyFib does once: with a stand-in for GitHub CLI, a copy of the key typed back (a
    copy with a wrong letter is refused and nothing is stored), and nothing written to disk. Checks that it does not
    start where PowerShell transcription or module logging is on by policy. Then signs a package like the release's
    (its HC360Desktop.exe is a copy of a Windows program, so it has a product version) with that key given as the
    workflow gives its secret: in the environment. Checks the manifest and the signature, that a changed manifest no longer verifies, that the key
    appears in no output, and that without the key the release is built unsigned and says so. Checks the oldest server
    each kind of release names, so that a release candidate's own Server Node offers its package. Each run of the script is
    a process of its own, as in the workflow. SigningScriptTests (Desktop.Tests) checks that HC360's own code verifies
    what it signs. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

$signer = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\tools\release\Sign-HC360Release.ps1')).Path
# Put together, so this script never looks like a key to the secret scan.
$PrivateKeyLabel = 'PRIVATE' + ' KEY'
$shell = (Get-Process -Id $PID).Path
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-signing-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $root | Out-Null

# Runs the script in a process of its own, with the key (or none) in its environment; returns its exit code and output.
function Invoke-Signer([string[]] $Arguments, [string] $Key) {
    $previous = $env:HC360_RELEASE_SIGNING_KEY
    # What the script writes to standard error is part of its output here: Windows PowerShell would stop at it otherwise.
    $ErrorActionPreference = 'Continue'
    try {
        if ($Key) { $env:HC360_RELEASE_SIGNING_KEY = $Key } else { Remove-Item Env:\HC360_RELEASE_SIGNING_KEY -ErrorAction SilentlyContinue }
        $output = & $shell -NoProfile -ExecutionPolicy Bypass -File $signer @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
    }
    finally {
        if ($null -ne $previous) { $env:HC360_RELEASE_SIGNING_KEY = $previous } else { Remove-Item Env:\HC360_RELEASE_SIGNING_KEY -ErrorAction SilentlyContinue }
    }
}

# A release's artifacts folder with an HC360 Desktop package whose HC360Desktop.exe is a copy of whoami.exe.
function New-Artifacts([string] $Name, [string] $Version) {
    $folder = Join-Path $root $Name
    $content = Join-Path $folder 'desktop'
    New-Item -ItemType Directory -Force -Path $content | Out-Null
    Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\whoami.exe') -Destination (Join-Path $content 'HC360Desktop.exe')
    if (-not $Version) { $Version = ((Get-Item -LiteralPath (Join-Path $content 'HC360Desktop.exe')).VersionInfo.ProductVersion -split '\+')[0] }
    $artifacts = Join-Path $folder 'artifacts'
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    Compress-Archive -Path (Join-Path $content '*') -DestinationPath (Join-Path $artifacts "HC360-Desktop-$Version-win-x64.zip")
    return [pscustomobject]@{ Artifacts = $artifacts; Version = $Version; Zip = (Join-Path $artifacts "HC360-Desktop-$Version-win-x64.zip") }
}

function Import-SigningKey([string] $Pem) {
    $body = [regex]::Match($Pem, "-----BEGIN $PrivateKeyLabel-----(?<b>[^-]+)-----END $PrivateKeyLabel-----").Groups['b'].Value -replace '\s', ''
    $cng = [System.Security.Cryptography.CngKey]::Import([Convert]::FromBase64String($body), [System.Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
    return New-Object System.Security.Cryptography.ECDsaCng $cng
}

# Stands in for GitHub CLI, first on the PATH of -NewKey's process: records each call in calls.txt, answers "secret
# list" (refusing it while HC360_TEST_GH_REFUSE is set) and keeps what "secret set" reads on standard input (refusing
# that while HC360_TEST_GH_FAIL_SET is set).
$fakeGh = Join-Path $root 'fake-gh'
New-Item -ItemType Directory -Path $fakeGh | Out-Null
Set-Content -LiteralPath (Join-Path $fakeGh 'gh.cmd') -Encoding ASCII -Value @(
    '@echo off',
    '"%HC360_TEST_SHELL%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0fake-gh.ps1" %*',
    'exit /b %ERRORLEVEL%')
Set-Content -LiteralPath (Join-Path $fakeGh 'fake-gh.ps1') -Encoding UTF8 -Value @'
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.txt') -Value ($args -join ' ')
if ($args[0] -eq 'api' -and $args[1] -like '*/deployment-branch-policies') {
    '{"total_count":1,"branch_policies":[{"id":1,"name":"v*.*.*","type":"tag"}]}'
    exit 0
}
if ($args[0] -eq 'api') {
    '{"name":"release-signing","can_admins_bypass":false,"protection_rules":[{"type":"required_reviewers","prevent_self_review":true,"reviewers":[{"type":"User","reviewer":{"login":"release-manager"}}]},{"type":"branch_policy"}],"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}'
    exit 0
}
if ($args[0] -eq 'secret' -and $args[1] -eq 'list') {
    if ($env:HC360_TEST_GH_REFUSE) { [Console]::Error.WriteLine('HTTP 403: Resource not accessible by integration'); exit 1 }
    exit 0
}
if ($args[0] -eq 'secret' -and $args[1] -eq 'set') {
    $text = [Console]::In.ReadToEnd()
    if ($env:HC360_TEST_GH_FAIL_SET) { [Console]::Error.WriteLine('HTTP 403: Must have admin rights to Repository.'); exit 1 }
    [System.IO.File]::WriteAllText((Join-Path $PSScriptRoot 'secret.txt'), $text)
    exit 0
}
exit 2
'@

# Runs -NewKey as HyFib does, in a process of its own and an empty folder, with the stand-in GitHub CLI. Copies each key
# it shows, as a person would, and types back what $Answer makes of the copy (given the lines shown and how many times
# a key was shown). Returns its exit code, what it wrote, the key it last showed, how many times it showed one, the
# stand-in's calls and the secret it was given, and what is left in the folder.
function Invoke-NewKey([scriptblock] $Answer, [switch] $Refuse, [switch] $FailSet) {
    $folder = Join-Path $root ('newkey-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $calls = Join-Path $fakeGh 'calls.txt'
    $secret = Join-Path $fakeGh 'secret.txt'
    Remove-Item -LiteralPath $calls, $secret -ErrorAction SilentlyContinue
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $shell
    $info.Arguments = "-NoProfile -ExecutionPolicy Bypass -File ""$signer"" -NewKey"
    $info.WorkingDirectory = $folder
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['PATH'] = "$fakeGh;$env:PATH"
    $info.EnvironmentVariables['HC360_TEST_SHELL'] = $shell
    if ($Refuse) { $info.EnvironmentVariables['HC360_TEST_GH_REFUSE'] = '1' }
    if ($FailSet) { $info.EnvironmentVariables['HC360_TEST_GH_FAIL_SET'] = '1' }
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $errors = $process.StandardError.ReadToEndAsync()
        $output = New-Object System.Text.StringBuilder
        $shown = $null
        $key = @()
        $shows = 0
        while ($null -ne ($line = $process.StandardOutput.ReadLine())) {
            [void]$output.AppendLine($line)
            $text = $line.Trim()
            if ($text -eq "-----BEGIN $PrivateKeyLabel-----") { $shown = New-Object System.Collections.Generic.List[string] }
            if ($null -ne $shown -and $text) { $shown.Add($text) }
            if ($null -ne $shown -and $text -eq "-----END $PrivateKeyLabel-----") {
                $key = $shown.ToArray()
                $shown = $null
                $shows++
                # Enter once the key is copied, then the copy, a line at a time.
                $process.StandardInput.WriteLine('')
                foreach ($typed in @(& $Answer $key $shows)) { $process.StandardInput.WriteLine($typed) }
                $process.StandardInput.Flush()
            }
        }
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            Output = $output.ToString() + $errors.Result
            Key = $key
            Shows = $shows
            Calls = $(if (Test-Path -LiteralPath $calls) { @(Get-Content -LiteralPath $calls) } else { @() })
            Secret = $(if (Test-Path -LiteralPath $secret) { [System.IO.File]::ReadAllText($secret) } else { $null })
            Left = @(Get-ChildItem -LiteralPath $folder -Force)
        }
    }
    finally { $process.Dispose() }
}

# A copy of a key line with its fifth letter wrong, as a person might copy it.
function Get-Typo([string] $Line) {
    $wrong = if ($Line[4] -ceq 'A') { 'B' } else { 'A' }
    return $Line.Substring(0, 4) + $wrong + $Line.Substring(5)
}

try {
    Write-Host 'HyFib makes its key pair once, with nothing of the private key on disk'
    $refused = Invoke-NewKey -Answer { param($lines, $shows) $lines } -Refuse
    Assert ($refused.ExitCode -ne 0 -and $refused.Output -match 'cannot manage the secrets') "it stops when GitHub CLI cannot manage the repository's secrets (exit code $($refused.ExitCode))"
    Assert ($refused.Shows -eq 0 -and $refused.Output -notmatch "BEGIN $PrivateKeyLabel") 'before it makes a key'

    $wrong = Invoke-NewKey -Answer { param($lines, $shows) @($lines[0], (Get-Typo $lines[1])) + @($lines | Select-Object -Skip 2) }
    Assert ($wrong.ExitCode -ne 0 -and $wrong.Shows -eq 3 -and $wrong.Output -match 'Line\(s\) 1 of your copy, counted from the line after BEGIN, differ') "a copy with a wrong letter is refused three times, naming its line (exit code $($wrong.ExitCode), shown $($wrong.Shows) times)"
    Assert ($wrong.Output -match 'line 1 of \d+: ') 'it asks for the copy line by line, by number'
    Assert ($null -eq $wrong.Secret -and @($wrong.Calls | Where-Object { $_ -like 'secret set*' }).Count -eq 0) 'and nothing is stored'

    # The first copy has its BEGIN and END lines and a wrong letter; the second only the lines between them, which is
    # all it asks for: it stops at the last one, with no END line to wait for.
    $made = Invoke-NewKey -Answer { param($lines, $shows) if ($shows -eq 1) { @($lines[0], (Get-Typo $lines[1])) + @($lines | Select-Object -Skip 2) } else { @($lines | Where-Object { $_ -notlike '-----*' }) } }
    Assert ($made.ExitCode -eq 0 -and $made.Shows -eq 2) "a copy put right is taken the second time, without its BEGIN and END lines (exit code $($made.ExitCode), shown $($made.Shows) times)$(if ($made.ExitCode -ne 0) { ': ' + $made.Output })"
    $pem = "$($made.Secret)"
    # What it starts with, and its line endings, say what went wrong without showing the key.
    $start = (@($pem.ToCharArray() | Select-Object -First 3 | ForEach-Object { '{0:X4}' -f [int] $_ })) -join ' '
    Assert ($pem -match "^-----BEGIN $PrivateKeyLabel-----" -and $pem.Trim() -ceq ($made.Key -join "`n")) "GitHub CLI is given the key it showed, a PKCS#8 PEM, on standard input, with no byte order mark (it starts $start; $(([regex]::Matches($pem, "`r")).Count) CR)"
    Assert (@($made.Calls) -contains 'secret set HC360_RELEASE_SIGNING_KEY --env release-signing --repo HyFib/HyFib-HealthCare360-NanaHospitals') "as the secret of the release workflow's release-signing environment, never the repository's (review DK-5; calls: $($made.Calls -join '; '))"
    $leftNames = @($made.Left | ForEach-Object { $_.Name })
    Assert ($leftNames.Count -eq 1 -and $leftNames[0] -like 'HC360-Release-Key-*-public.txt') "only the public key's file is written where it runs (found: $($leftNames -join ', '))"
    $keyBody = ($pem -split "`n")[1].Trim()
    $afterCopy = $made.Output.Substring($made.Output.LastIndexOf("-----END $PrivateKeyLabel-----") + 1)
    Assert ($afterCopy -notmatch [regex]::Escape($keyBody)) 'the key is not shown again once the copy matches'
    $signingKey = Import-SigningKey $pem
    try {
        $point = $signingKey.ExportParameters($false).Q
        $prefix = [byte[]] @(0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE,
            0x3D, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04)
        $spki = [byte[]] ($prefix + $point.X + $point.Y)
        $printed = [regex]::Match($made.Output, '-----BEGIN PUBLIC KEY-----(?<b>[\s\S]+?)-----END PUBLIC KEY-----').Groups['b'].Value -replace '\s', ''
        Assert ($printed -eq [Convert]::ToBase64String($spki) -and $made.Output -match 'ReleaseKey\.FromPem') 'the public key printed for ReleaseKeys.cs is the stored key''s'
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $id = -join ($sha.ComputeHash($spki)[0..7] | ForEach-Object { $_.ToString('x2') })
        $sha.Dispose()
        Assert ($made.Output -match "Release signing key $id is stored") "with its id, $id"
        $publicText = @($made.Left | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join ''
        $saved = [regex]::Match($publicText, '-----BEGIN PUBLIC KEY-----(?<b>[\s\S]+?)-----END PUBLIC KEY-----').Groups['b'].Value -replace '\s', ''
        Assert ($leftNames -contains "HC360-Release-Key-$id-public.txt" -and $saved -eq [Convert]::ToBase64String($spki) -and $publicText -notmatch $PrivateKeyLabel) 'and its file holds that public key and id, and nothing private'
        $publicAt = $made.Output.IndexOf('-----BEGIN PUBLIC KEY-----')
        Assert ($publicAt -ge 0 -and $publicAt -lt $made.Output.IndexOf("Release signing key $id is stored")) 'the public key is shown before the key is stored, so a failure there does not lose it'
    }
    finally { $signingKey.Dispose() }

    $notStored = Invoke-NewKey -Answer { param($lines, $shows) $lines } -FailSet
    Assert ($notStored.ExitCode -ne 0 -and $notStored.Output -match 'NOT stored' -and $notStored.Output -match 'Must have admin rights') "when GitHub CLI cannot store it, it says the key is NOT stored, and why (exit code $($notStored.ExitCode))"
    Assert ($notStored.Output -match '-----BEGIN PUBLIC KEY-----' -and @($notStored.Left | Where-Object { $_.Name -like '*-public.txt' }).Count -eq 1 -and $null -eq $notStored.Secret) 'and the public key is shown and kept in its file all the same'

    Write-Host 'It does not start where PowerShell keeps a copy of the window'
    $scriptAst = [System.Management.Automation.Language.Parser]::ParseFile($signer, [ref] $null, [ref] $null)
    $policyCheck = $scriptAst.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-LoggingPolicyProblem' }, $true)
    . ([scriptblock]::Create($policyCheck.Extent.Text))
    $policies = 'HKCU:\Software\HC360-Test-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    try {
        Assert ($null -eq (Get-LoggingPolicyProblem @($policies))) 'with no policy it goes on'
        $transcription = "$policies\Microsoft\Windows\PowerShell\Transcription"
        New-Item -Path $transcription -Force | Out-Null
        New-ItemProperty -LiteralPath $transcription -Name EnableTranscripting -Value 0 -PropertyType DWord | Out-Null
        Assert ($null -eq (Get-LoggingPolicyProblem @($policies))) 'transcription turned off does not stop it'
        Set-ItemProperty -LiteralPath $transcription -Name EnableTranscripting -Value 1
        Assert ("$(Get-LoggingPolicyProblem @($policies))" -match 'Transcription\\EnableTranscripting') 'Windows PowerShell transcription turned on does'
        Set-ItemProperty -LiteralPath $transcription -Name EnableTranscripting -Value 0
        $moduleLogging = "$policies\Microsoft\PowerShellCore\ModuleLogging"
        New-Item -Path $moduleLogging -Force | Out-Null
        New-ItemProperty -LiteralPath $moduleLogging -Name EnableModuleLogging -Value 1 -PropertyType DWord | Out-Null
        Assert ("$(Get-LoggingPolicyProblem @($policies))" -match 'PowerShellCore\\ModuleLogging') 'and so does PowerShell 7 module logging'
    }
    finally { Remove-Item -LiteralPath $policies -Recurse -Force -ErrorAction SilentlyContinue }

    Write-Host 'The release workflow signs the HC360 Desktop package with it'
    $release = New-Artifacts 'signed'
    $summary = Join-Path $root 'signed-summary.md'
    $outputs = Join-Path $root 'signed-outputs.txt'
    $signed = Invoke-Signer @('-ArtifactsDir', $release.Artifacts, '-SummaryPath', $summary, '-OutputPath', $outputs) -Key $pem
    Assert ($signed.ExitCode -eq 0) "signing succeeds (exit code $($signed.ExitCode)) $($signed.Output)"
    $manifestPath = Join-Path $release.Artifacts "HC360-Desktop-$($release.Version)-win-x64.manifest.json"
    $signaturePath = Join-Path $release.Artifacts "HC360-Desktop-$($release.Version)-win-x64.manifest.sig"
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $signature = Get-Content -LiteralPath $signaturePath -Raw | ConvertFrom-Json
    $numbers = $release.Version -split '\.'
    Assert ($manifest.format -eq 1 -and $manifest.product -eq 'HC360 Desktop' -and $manifest.version -eq $release.Version) 'the manifest names the product and version'
    Assert ($manifest.file -eq (Split-Path -Leaf $release.Zip) -and $manifest.size -eq (Get-Item -LiteralPath $release.Zip).Length) 'and the file, with its size'
    Assert ($manifest.sha256 -eq (Get-FileHash -LiteralPath $release.Zip -Algorithm SHA256).Hash.ToLowerInvariant()) 'and its SHA-256'
    Assert ($manifest.minimumServerVersion -eq "$($numbers[0]).$($numbers[1]).0") 'and the oldest server it works with'
    Assert ([System.IO.File]::ReadAllBytes($manifestPath)[0] -eq [byte][char]'{') 'the manifest has no byte order mark'

    $key = Import-SigningKey $pem
    try {
        $bytes = [System.IO.File]::ReadAllBytes($manifestPath)
        $raw = [Convert]::FromBase64String($signature.signature)
        Assert ($signature.algorithm -eq 'ECDSA-P256-SHA256' -and $signature.keyId -match '^[0-9a-f]{16}$') 'the signature names its algorithm and key'
        Assert ($key.VerifyData($bytes, $raw, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) 'the signature verifies with the key'
        $changed = [System.Text.Encoding]::UTF8.GetBytes(([System.Text.Encoding]::UTF8.GetString($bytes)).Replace($release.Version, '99.0.0'))
        Assert (-not $key.VerifyData($changed, $raw, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) 'a changed manifest does not'
    }
    finally { $key.Dispose() }
    Assert ($signed.Output -match [regex]::Escape($signature.keyId)) 'the output names the key it signed with'
    Assert ((Get-Content -LiteralPath $outputs -Raw) -match 'signed=true' -and (Get-Content -LiteralPath $outputs -Raw) -match [regex]::Escape("package=$($release.Zip)")) 'the next steps are told it is signed, and which package'
    Assert ((Get-Content -LiteralPath $summary -Raw) -match 'signed with release key') 'the job summary says it is signed'
    Assert ($signed.Output -notmatch [regex]::Escape($keyBody) -and (Get-Content -LiteralPath $summary -Raw) -notmatch [regex]::Escape($keyBody)) 'the key appears in no output'

    Write-Host 'Without the key the release is built unsigned, and says so'
    $unsignedRelease = New-Artifacts 'unsigned'
    $unsignedSummary = Join-Path $root 'unsigned-summary.md'
    $unsignedOutputs = Join-Path $root 'unsigned-outputs.txt'
    $unsigned = Invoke-Signer @('-ArtifactsDir', $unsignedRelease.Artifacts, '-SummaryPath', $unsignedSummary, '-OutputPath', $unsignedOutputs)
    Assert ($unsigned.ExitCode -eq 0) "the release goes on (exit code $($unsigned.ExitCode))"
    Assert (@(Get-ChildItem -LiteralPath $unsignedRelease.Artifacts -Filter '*.manifest.*').Count -eq 0) 'no manifest or signature is written'
    Assert ((Get-Content -LiteralPath $unsignedSummary -Raw) -match 'NOT signed') 'the job summary says plainly that it is not signed'
    Assert ((Get-Content -LiteralPath $unsignedOutputs -Raw) -match 'signed=false') 'the next steps are told it is not signed'

    Write-Host 'A release that is not right is not signed'
    $wrongVersion = New-Artifacts 'wrong-version' -Version '1.0.0'
    $refused = Invoke-Signer @('-ArtifactsDir', $wrongVersion.Artifacts, '-SummaryPath', (Join-Path $root 'x.md'), '-OutputPath', (Join-Path $root 'x.txt')) -Key $pem
    Assert ($refused.ExitCode -ne 0 -and $refused.Output -match 'not 1\.0\.0') 'a package whose HC360Desktop.exe is another version than its name'
    Assert (@(Get-ChildItem -LiteralPath $wrongVersion.Artifacts -Filter '*.manifest.*').Count -eq 0) 'and nothing is signed for it'
    $notAKey = Invoke-Signer @('-ArtifactsDir', $release.Artifacts, '-SummaryPath', (Join-Path $root 'y.md'), '-OutputPath', (Join-Path $root 'y.txt')) -Key 'not a key'
    Assert ($notAKey.ExitCode -ne 0 -and $notAKey.Output -match 'not a PKCS#8 private key') 'a secret that is not a private key'
    Copy-Item -LiteralPath $release.Zip -Destination (Join-Path $release.Artifacts 'HC360-Desktop-0.9.0-win-x64.zip')
    $two = Invoke-Signer @('-ArtifactsDir', $release.Artifacts, '-SummaryPath', (Join-Path $root 'z.md'), '-OutputPath', (Join-Path $root 'z.txt')) -Key $pem
    Assert ($two.ExitCode -ne 0 -and $two.Output -match 'found 2') 'two HC360 Desktop packages in one release'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

# Review: -NewKey stores the key only in an environment that keeps it to releases. GitHub makes an environment without
# rules when a workflow names one that is not there, so its being there says nothing.
Write-Host '-NewKey stores the key only in an environment kept to releases'
$signerAst = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '..\..\tools\release\Sign-HC360Release.ps1'), [ref] $null, [ref] $null)
$environmentCheck = @($signerAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-EnvironmentProblem' }, $true))
Assert ($environmentCheck.Count -eq 1) 'Sign-HC360Release.ps1 checks the environment (Get-EnvironmentProblem)'
if ($environmentCheck.Count -eq 1) {
    . ([scriptblock]::Create($environmentCheck[0].Extent.Text))
    $kept = '{"can_admins_bypass":false,"protection_rules":[{"type":"required_reviewers","prevent_self_review":true,"reviewers":[{"type":"User"}]}],"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}'
    $tagOnly = '{"branch_policies":[{"name":"v*.*.*","type":"tag"}]}'
    Assert ($null -eq (Get-EnvironmentProblem 'release-signing' $kept $tagOnly)) 'one with a required reviewer, the tag v*.*.* alone, and no administrators'' bypass'
    $made = '{"can_admins_bypass":true,"protection_rules":[],"deployment_branch_policy":null}'
    $problem = Get-EnvironmentProblem 'release-signing' $made '{"branch_policies":[]}'
    Assert ($problem -match 'no required reviewers' -and $problem -match 'selected tags alone' -and $problem -match 'pass its rules by') "never one as GitHub makes it unasked (found: $problem)"
    Assert ($null -ne (Get-EnvironmentProblem 'release-signing' ($kept -replace '"can_admins_bypass":false', '"can_admins_bypass":true') $tagOnly)) 'nor one administrators may pass by'
    Assert ((Get-EnvironmentProblem 'release-signing' ($kept -replace '"prevent_self_review":true', '"prevent_self_review":false') $tagOnly) -match 'Prevent self-review') 'nor one whose reviewers may approve a release they started'
    Assert ($null -ne (Get-EnvironmentProblem 'release-signing' $kept '{"branch_policies":[{"name":"v*.*.*","type":"tag"},{"name":"main","type":"branch"}]}')) 'nor one that admits a branch too'
    Assert ($null -ne (Get-EnvironmentProblem 'release-signing' $kept '{"branch_policies":[{"name":"*","type":"tag"}]}')) 'nor one that admits any tag'
    Assert ($null -ne (Get-EnvironmentProblem 'release-signing' ($kept -replace '"custom_branch_policies":true', '"custom_branch_policies":false') $tagOnly)) 'nor one open to every branch'
    $signerText = $signerAst.Extent.Text
    Assert ($signerText.IndexOf('Get-EnvironmentProblem $Environment') -lt $signerText.IndexOf("'secret', 'set'")) 'it checks before anything is stored'
}

# A release candidate's HC360 Desktop package must be one its own server takes. HC360 orders 1.0.0-rc.1 before 1.0.0, so a
# manifest saying "servers 1.0.0 and later" made the candidate's server refuse it (ReleasePackages.CheckServer).
Write-Host 'The oldest server a package works with, by default'
$minimumCheck = @($signerAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-MinimumServerVersion' }, $true))
Assert ($minimumCheck.Count -eq 1) 'Sign-HC360Release.ps1 works it out in one place (Get-MinimumServerVersion)'
if ($minimumCheck.Count -eq 1) {
    . ([scriptblock]::Create($minimumCheck[0].Extent.Text))
    foreach ($case in @(
            @('1.0.0', '1.0.0', 'a release works with every server of its minor version'),
            @('1.0.3', '1.0.0', 'so does a patch release'),
            @('1.2.0.0', '1.2.0', 'and a version with a fourth number of 0'),
            @('1.0.0-rc.1', '1.0.0-rc.1', 'a release candidate of 1.0.0 needs its own server, which comes before 1.0.0'),
            @('1.3.0-beta.2', '1.3.0-beta.2', 'and so does any pre-release of a .0 version'),
            @('1.0.1-rc.1', '1.0.0', 'a pre-release of a patch works with every server of its minor version'),
            @('1.2.0.4-rc.1', '1.2.0', 'and so does one with a fourth number'))) {
        $found = Get-MinimumServerVersion $case[0]
        Assert ($found -ceq $case[1]) "$($case[0]): $($case[1]), $($case[2]) (found: $found)"
    }
}

# Review DK-5: the key was a repository secret, which a workflow run on any branch of the repository could read, and the
# release workflow runs for pull requests. Now only the signing job reads it, from the release-signing environment, which
# the repository's settings limit to tags; that job runs only for a tag's push.
Write-Host 'Only the signing job, in the release-signing environment and for a tag, has the key'
$workflow = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\.github\workflows\release.yml')) -replace "`r`n", "`n"
# Each job's text, from its name under jobs: to the next job's.
$jobsAt = $workflow.IndexOf("`njobs:`n")
$jobs = [ordered]@{}
foreach ($match in [regex]::Matches($workflow.Substring($jobsAt), '(?m)^  (?<name>[a-z][a-z0-9-]*):\n(?<body>(?:(?:    .*)?\n)*)')) {
    $jobs[$match.Groups['name'].Value] = $match.Groups['body'].Value
}
Assert ((@($jobs.Keys) -join ',') -eq 'package,sign,rehearse,bundle,release') "the jobs: package, sign, rehearse, bundle, release (found: $(@($jobs.Keys) -join ','))"
$withKey = @($jobs.Keys | Where-Object { $jobs[$_] -match 'secrets\.HC360_RELEASE_SIGNING_KEY' })
Assert ((@($withKey) -join ',') -eq 'sign') "only the signing job names the key (found in: $(@($withKey) -join ','))"
Assert ($workflow.Substring(0, $jobsAt) -notmatch 'secrets\.') 'no secret at the workflow''s level'
if ($jobs.Contains('sign')) {
    Assert ($jobs['sign'] -match '(?m)^    environment: release-signing$') 'the signing job runs in the release-signing environment'
    Assert ($jobs['sign'] -match "(?m)^    if: github\.event_name == 'push' && startsWith\(github\.ref, 'refs/tags/v'\)$") 'and only for a tag''s push'
    Assert ($jobs['sign'] -notmatch 'contents: write') 'and cannot write to the repository'
}
# The rehearsal signs with a throwaway key of its own: never the release's, never in its environment, never for a tag.
if ($jobs.Contains('rehearse')) {
    Assert ($jobs['rehearse'] -notmatch 'secrets\.' -and $jobs['rehearse'] -notmatch '(?m)^    environment:') 'the rehearsal has no secret and no environment'
    Assert ($jobs['rehearse'] -match "(?m)^    if: github\.event_name != 'push'$") 'and never runs for a tag''s push'
    Assert ($jobs['rehearse'] -notmatch 'contents: write' -and $jobs['rehearse'] -notmatch 'GITHUB_ENV') 'and cannot write to the repository, nor pass its key to another step'
    Assert ($jobs['rehearse'] -match 'Test-ReleaseFiles\.ps1 -ArtifactsDir artifacts -RequireSigned -PublicKeyPem') 'and checks what it signed with the throwaway key''s public key'
}
Assert ($workflow.Substring(0, $jobsAt) -match "(?m)^permissions:\n  contents: read\n") 'the workflow may only read the repository, unless a job says otherwise'
$writers = @($jobs.Keys | Where-Object { $jobs[$_] -match 'contents: write' })
Assert ((@($writers) -join ',') -eq 'release') "only the release job may write (found: $(@($writers) -join ','))"
if ($jobs.Contains('release')) {
    Assert ($jobs['release'] -match "(?m)^    if: github\.event_name == 'push' && startsWith\(github\.ref, 'refs/tags/v'\)$") 'and it runs only for a tag''s push'
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
