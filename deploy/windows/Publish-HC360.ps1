#Requires -Version 5.1
<#
.SYNOPSIS
    Builds, tests and packages a HyFib HealthCare360 release.

.DESCRIPTION
    Produces, in .\artifacts:
      HC360-Server-<version>-win-x64.zip   server (self-contained, web apps included) + deployment scripts + the
                                           documents the installation follows (docs\, the go-live checklist among them)
      HC360-Desktop-<version>-win-x64.zip  HC360 Desktop (self-contained) + its updater + workstation installer
      HC360-LabAgent-<version>-win-x64.zip HC360 lab agent (self-contained) + installer, for PCs with serial analysers
      HC360-Setup-<version>-win-x64.exe    the double-click start of the server's installation from the hospital
                                           bundle (one self-contained file): it runs the guided installer
      SHA256SUMS.txt                       checksums to verify the downloads on the hospital network
    The release workflow then signs the HC360 Desktop package (tools/release/Sign-HC360Release.ps1), so that workstations
    can update themselves from the Server Node (SRS DED-18).

.EXAMPLE
    .\deploy\windows\Publish-HC360.ps1
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [string] $Runtime = 'win-x64',
    [string] $OutputDir,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $OutputDir) { $OutputDir = Join-Path $repo 'artifacts' }
[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = $props.SelectSingleNode('//Version').InnerText

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }
function Invoke-Checked([string] $Description, [scriptblock] $Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Description failed (exit code $LASTEXITCODE)." }
}

# Each package carries its own .NET runtime, so the runtime's security patches reach the hospital only through the SDK
# that built it: stop when a program carries a runtime older than the ASP.NET Core packages HC360 is built with.
function Assert-BundledRuntime([string] $PublishDir, [string] $Program) {
    Invoke-Checked "The runtime check of $Program" {
        & (Join-Path $repo 'tools\release\Test-BundledRuntime.ps1') -PublishDir $PublishDir -Program $Program
    }
}

Push-Location $repo
try {
    if (Test-Path $OutputDir) { Remove-Item $OutputDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    Write-Step "Web apps (version $version)"
    Push-Location (Join-Path $repo 'src\web')
    try {
        Invoke-Checked 'pnpm install' { pnpm install --frozen-lockfile }
        Invoke-Checked 'Type checking' { pnpm -r typecheck }
        if (-not $SkipTests) { Invoke-Checked 'Web tests' { pnpm -r test } }
        Invoke-Checked 'Web build' { pnpm -r --filter './apps/**' build }
    }
    finally { Pop-Location }

    if (-not $SkipTests) {
        Write-Step '.NET tests'
        Invoke-Checked '.NET tests' { dotnet test --solution HyFib.HealthCare360.slnx -c $Configuration }
    }

    Write-Step 'Publishing the server'
    $serverOut = Join-Path $OutputDir 'server'
    Invoke-Checked 'Server publish' {
        dotnet publish src\server\HyFib.HealthCare360.Server\HyFib.HealthCare360.Server.csproj -c $Configuration -r $Runtime --self-contained true -o $serverOut `
            -p:DebugType=None -p:DebugSymbols=false
    }

    # The developer's settings (backups and MFA off, demonstration data on) must not reach a hospital: the project leaves
    # them out of a publish, and this stops the release if that ever stops being true.
    if (Test-Path (Join-Path $serverOut 'appsettings.Development.json')) {
        throw 'The server publish contains appsettings.Development.json (developer settings: backups and MFA off). Remove it from the publish before packaging.'
    }
    Assert-BundledRuntime $serverOut 'HyFib.HealthCare360.Server'

    Write-Step 'Publishing HC360 Desktop'
    $desktopOut = Join-Path $OutputDir 'desktop'
    Invoke-Checked 'Desktop publish' {
        dotnet publish src\desktop\HyFib.HealthCare360.Desktop\HyFib.HealthCare360.Desktop.csproj -c $Configuration -r $Runtime --self-contained true -o $desktopOut `
            -p:DebugType=None -p:DebugSymbols=false
    }
    Assert-BundledRuntime $desktopOut 'HC360Desktop'
    Copy-Item (Join-Path $PSScriptRoot 'Install-HC360Desktop.ps1') $desktopOut

    # The updater installs HC360 Desktop's updates as SYSTEM (SRS DED-18): one self-contained file, so it can replace
    # HC360 Desktop's folder from a folder of its own, and itself.
    Write-Step 'Publishing the HC360 Desktop updater'
    $updaterOut = Join-Path $OutputDir 'desktop-updater'
    Invoke-Checked 'Desktop updater publish' {
        dotnet publish src\desktop\HyFib.HealthCare360.DesktopUpdater\HyFib.HealthCare360.DesktopUpdater.csproj -c $Configuration -r $Runtime --self-contained true -o $updaterOut `
            -p:DebugType=None -p:DebugSymbols=false
    }
    # One self-contained file embeds its runtimeconfig.json, so the publish folder has none to read. The build the publish
    # made (bin\<Configuration>\<TFM>\<Runtime>) wrote the same file: the updater runs as SYSTEM, so its runtime is
    # checked there like the other programs'.
    $updaterConfig = Get-ChildItem (Join-Path $repo "src\desktop\HyFib.HealthCare360.DesktopUpdater\bin\$Configuration") -Recurse -Filter 'HC360DesktopUpdater.runtimeconfig.json' |
        Where-Object { $_.Directory.Name -eq $Runtime } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $updaterConfig) {
        throw "The HC360 Desktop updater's runtimeconfig.json is not under its build output for $Runtime, so the runtime it carries cannot be checked."
    }
    Assert-BundledRuntime $updaterConfig.DirectoryName 'HC360DesktopUpdater'
    Copy-Item (Join-Path $updaterOut 'HC360DesktopUpdater.exe') $desktopOut

    Write-Step 'Publishing the HC360 lab agent'
    $agentOut = Join-Path $OutputDir 'labagent'
    Invoke-Checked 'Lab agent publish' {
        dotnet publish src\agent\HyFib.HealthCare360.LabAgent\HyFib.HealthCare360.LabAgent.csproj -c $Configuration -r $Runtime --self-contained true -o $agentOut `
            -p:DebugType=None -p:DebugSymbols=false
    }
    Assert-BundledRuntime $agentOut 'HC360LabAgent'
    Copy-Item (Join-Path $PSScriptRoot 'Install-HC360LabAgent.ps1') $agentOut

    # HC360-Setup.exe starts the server's installation from the hospital bundle with a double-click: Windows asks for
    # Administrator rights, and it runs the guided installer from the server package. One self-contained file, so its
    # runtime is checked in its build output, as the updater's is.
    Write-Step 'Publishing HC360-Setup.exe'
    $setupOut = Join-Path $OutputDir 'setup'
    Invoke-Checked 'Setup publish' {
        dotnet publish src\setup\HyFib.HealthCare360.Setup\HyFib.HealthCare360.Setup.csproj -c $Configuration -r $Runtime --self-contained true -o $setupOut `
            -p:DebugType=None -p:DebugSymbols=false
    }
    $setupConfig = Get-ChildItem (Join-Path $repo "src\setup\HyFib.HealthCare360.Setup\bin\$Configuration") -Recurse -Filter 'HC360-Setup.runtimeconfig.json' |
        Where-Object { $_.Directory.Name -eq $Runtime } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $setupConfig) {
        throw "HC360-Setup's runtimeconfig.json is not under its build output for $Runtime, so the runtime it carries cannot be checked."
    }
    Assert-BundledRuntime $setupConfig.DirectoryName 'HC360-Setup'

    Write-Step 'Packaging'
    $deployOut = Join-Path $OutputDir 'deploy'
    New-Item -ItemType Directory -Force -Path $deployOut | Out-Null
    Get-ChildItem $PSScriptRoot -Filter '*.ps1' | Where-Object Name -ne 'Publish-HC360.ps1' | Copy-Item -Destination $deployOut
    # The SQL the installer and Restore-HC360.ps1 run (the two database accounts).
    Get-ChildItem $PSScriptRoot -Filter '*.sql' | Copy-Item -Destination $deployOut
    # The rollout profiles (docs/deployment/MODULE-ROLLOUT-PLAN.md, section 3.5), as deploy\rollout\<site>\wave-<N>.json:
    # the guided installer starts a new live server's database with the first wave's.
    Copy-Item (Join-Path $repo 'deploy\rollout') (Join-Path $deployOut 'rollout') -Recurse
    Copy-Item (Join-Path $repo 'docs\deployment\DEPLOYMENT.md') $deployOut -ErrorAction SilentlyContinue
    # The documents the installation follows, at their paths in the repository so that their links work offline: the
    # go-live checklist that Invoke-HC360Deployment.ps1 points to (docs\deployment\NANA-THENI-GO-LIVE-CHECKLIST.md),
    # DEPLOYMENT.md, LOAD-TESTS.md and the pages they link.
    $docsOut = Join-Path $OutputDir 'docs'
    Copy-Item (Join-Path $repo 'docs') $docsOut -Recurse

    $serverZip = Join-Path $OutputDir "HC360-Server-$version-$Runtime.zip"
    $desktopZip = Join-Path $OutputDir "HC360-Desktop-$version-$Runtime.zip"
    $agentZip = Join-Path $OutputDir "HC360-LabAgent-$version-$Runtime.zip"
    Compress-Archive -Path $serverOut, $deployOut, $docsOut -DestinationPath $serverZip
    Compress-Archive -Path (Join-Path $desktopOut '*') -DestinationPath $desktopZip
    Compress-Archive -Path (Join-Path $agentOut '*') -DestinationPath $agentZip
    Copy-Item (Join-Path $setupOut 'HC360-Setup.exe') (Join-Path $OutputDir "HC360-Setup-$version-$Runtime.exe")

    Get-ChildItem $OutputDir -File | Where-Object { $_.Extension -in '.zip', '.exe' } | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    } | Set-Content (Join-Path $OutputDir 'SHA256SUMS.txt') -Encoding ASCII

    Write-Host ''
    Write-Host "Release $version packaged in $OutputDir" -ForegroundColor Green
}
finally { Pop-Location }
