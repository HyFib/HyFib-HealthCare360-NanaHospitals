<#
.SYNOPSIS
    Checks Install-HC360Server.ps1's -RolloutProfile (docs/deployment/MODULE-ROLLOUT-PLAN.md, section 3.5): only a
    hospital database the installer makes takes the profile, and one that was there already keeps its feature switches.
    CI runs it in Windows PowerShell 5.1 and in PowerShell 7, the two the installer runs in.

.DESCRIPTION
    Takes Get-RolloutProfileProblem and Get-RolloutProfileStep from the installer (running it would install HC360), and
    checks when a profile is refused before anything changes and what becomes of it once the service has started. Reads
    the installer's syntax tree too: the database counts as made in this run only where the installer creates it, the
    package's server checks the profile before the server files are copied, and "features apply" runs after the service
    has started and before it changes how it signs in to the database. Then reads the release's profiles: each parses,
    names the site and the wave of its file, and keeps what the wave before it turned on. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$installer = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Server.ps1')).Path
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installer, [ref] $null, [ref] $parseErrors)
if ($parseErrors) { throw "Install-HC360Server.ps1 does not parse: $($parseErrors[0].Message)" }

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Get-FunctionText([string] $Name) {
    $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $false))
    if ($found.Count -ne 1) { throw "Install-HC360Server.ps1 no longer defines $Name." }
    return $found[0].Extent.Text
}

# The commands whose elements, in order, begin with $Elements (wrap the call in @(): one comes back alone).
function Find-Commands([string[]] $Elements) {
    @($ast.FindAll({
        param($node)
        if ($node -isnot [System.Management.Automation.Language.CommandAst] -or $node.CommandElements.Count -le $Elements.Count) { return $false }
        for ($i = 0; $i -lt $Elements.Count; $i++) {
            if ($node.CommandElements[$i + 1].Extent.Text -ne $Elements[$i]) { return $false }
        }
        return $true
    }, $true))
}

. ([scriptblock]::Create((Get-FunctionText 'Get-RolloutProfileProblem')))
. ([scriptblock]::Create((Get-FunctionText 'Get-RolloutProfileStep')))

Write-Host 'The parameter'
$parameter = @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'RolloutProfile' })
Assert ($parameter.Count -eq 1 -and $parameter[0].StaticType -eq [string]) 'the installer takes -RolloutProfile, a file'

Write-Host 'A profile is refused before anything changes where it cannot be applied'
$wave0 = 'D:\HC360\deploy\rollout\nana-theni\wave-0.json'
Assert ($null -eq (Get-RolloutProfileProblem '' $false $false $false $false)) 'none given: nothing to refuse'
Assert ($null -eq (Get-RolloutProfileProblem $wave0 $true $false $false $true)) 'a profile with -CreateDatabase goes'
$problem = Get-RolloutProfileProblem $wave0 $false $false $false $true
Assert ($null -ne $problem -and $problem -match '-CreateDatabase') 'without -CreateDatabase it is refused: a database HC360 runs on keeps its switches'
Assert ($null -ne (Get-RolloutProfileProblem $wave0 $true $true $false $true)) 'with -Standby it is refused: the standby''s database is the primary''s copy'
Assert ($null -ne (Get-RolloutProfileProblem $wave0 $true $false $true $true)) 'with -NoStart it is refused: nothing would apply it'
$problem = Get-RolloutProfileProblem $wave0 $true $false $false $false
Assert ($null -ne $problem -and $problem.Contains($wave0)) 'a file that is not there is refused, and named'

Write-Host 'Once the service has started, only a database made in this run takes the profile'
Assert ((Get-RolloutProfileStep $false $true $true) -eq 'none') 'without a profile, nothing'
Assert ((Get-RolloutProfileStep $true $true $true) -eq 'apply') 'a database made in this run, with the server ready: applied'
Assert ((Get-RolloutProfileStep $true $false $true) -eq 'keep') 'a database that was there already keeps its switches'
Assert ((Get-RolloutProfileStep $true $false $false) -eq 'keep') 'kept as well when the server is not ready'
Assert ((Get-RolloutProfileStep $true $true $false) -eq 'not-ready') 'a new database with the server not ready: not applied, and said'

Write-Host 'The installer''s steps, in order'
$made = @($ast.FindAll({
    param($node)
    $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -eq '$databaseCreated' -and $node.Right.Extent.Text -eq '$true'
}, $true))
$inCreate = $made.Count -eq 1
if ($inCreate) {
    $inCreate = $false
    for ($parent = $made[0].Parent; $null -ne $parent; $parent = $parent.Parent) {
        if ($parent -is [System.Management.Automation.Language.IfStatementAst] -and $parent.Clauses[0].Item1.Extent.Text -eq '$exists -ne ''1''') { $inCreate = $true; break }
    }
}
Assert $inCreate 'the database counts as made in this run only where CREATE DATABASE runs (if ($exists -ne ''1''))'

$checks = @(Find-Commands @('features', 'check', '--profile', '$RolloutProfile'))
$copies = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'robocopy' }, $true))
Assert ($checks.Count -eq 1 -and $checks[0].CommandElements[0].Extent.Text -eq '(Join-Path $PackagePath $ExeName)') 'the package''s own server checks the profile'
Assert ($checks.Count -eq 1 -and $copies.Count -ge 1 -and $checks[0].Extent.StartOffset -lt $copies[0].Extent.StartOffset) 'before the server files are copied, so nothing has changed when it is refused'

$applies = @(Find-Commands @('features', 'apply', '--profile', '$RolloutProfile'))
$starts = @($ast.FindAll({
    param($node)
    $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Start-Service' -and
        @($node.CommandElements | Where-Object { $_.Extent.Text -eq '$ServiceName' }).Count -gt 0
}, $true) | Sort-Object { $_.Extent.StartOffset })
$signIns = @(Find-Commands @('database', 'sign-in', 'windows') | Sort-Object { $_.Extent.StartOffset })
Assert ($applies.Count -eq 1 -and $applies[0].CommandElements[0].Extent.Text -eq '$exe') 'the installed server applies it (features apply)'
Assert ($applies.Count -eq 1 -and $starts.Count -ge 1 -and $starts[0].Extent.StartOffset -lt $applies[0].Extent.StartOffset) 'after the service has started, and made the database''s tables'
Assert ($applies.Count -eq 1 -and $signIns.Count -ge 1 -and $applies[0].Extent.StartOffset -lt $signIns[0].Extent.StartOffset) 'before the service signs in with its Windows account, while the settings still say how the command signs in'

Write-Host 'The release''s profiles'
$profiles = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\rollout') -Recurse -Filter '*.json')
Assert ($profiles.Count -ge 8) "the eight waves of Nana Hospitals, Theni, are there (found $($profiles.Count) profiles)"
$sites = $profiles | Group-Object { $_.Directory.Name }
foreach ($site in $sites) {
    $before = @()
    $waves = @($site.Group | Sort-Object { [int] ($_.BaseName -replace '^wave-', '') })
    for ($i = 0; $i -lt $waves.Count; $i++) {
        $file = $waves[$i]
        $read = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        $on = @($read.on | Where-Object { $_ })
        $named = "$($site.Name)\$($file.Name)"
        Assert ($file.BaseName -eq "wave-$i" -and $read.site -eq $site.Name -and $read.wave -eq $i) "$named names its site and its wave"
        Assert ("$($read.needsVersion)" -match '^\d+\.\d+\.\d+$') "$named names the version it needs ($($read.needsVersion))"
        Assert (@($on | Select-Object -Unique).Count -eq $on.Count) "$named names each switch once"
        $dropped = @($before | Where-Object { $on -notcontains $_ })
        Assert ($dropped.Count -eq 0) "$named keeps what the wave before it turned on (dropped: $($dropped -join ', '))"
        if ($i -eq 0) { Assert ($on.Count -eq 0) "$named turns nothing on: the machine, the backups and the masters come first" }
        $before = $on
    }
}

if ($script:failures -gt 0) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'All checks passed.' -ForegroundColor Green
