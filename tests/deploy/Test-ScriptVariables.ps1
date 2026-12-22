<#
.SYNOPSIS
    Checks that no deploy script gives one variable two spellings at script scope.

.DESCRIPTION
    PowerShell's variable names ignore case: $hc360Service is $HC360Service. Enable-HC360Replication.ps1 named the HC360
    service $HC360Service and, further down, put Windows' record of it in $hc360Service, which replaced the name: on a
    machine without the service the account became 'NT SERVICE\', and -Synchronous stopped (CI's failover found it); on a
    hospital server, PostgreSQL's restart no longer stopped and started HC360 around it. A script's own variables (its
    parameters and what it assigns outside functions and script blocks, which have scopes of their own) are each spelled
    one way here. Exit code 1 when one is not.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Test-InScriptScope($Node) {
    for ($parent = $Node.Parent; $parent; $parent = $parent.Parent) {
        if ($parent -is [System.Management.Automation.Language.FunctionDefinitionAst] -or $parent -is [System.Management.Automation.Language.ScriptBlockExpressionAst]) {
            return $false
        }
    }
    return $true
}

# The spellings of each of a script's own variables, by the name PowerShell reads.
function Get-ScriptVariableSpellings([string] $Path) {
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref] $null, [ref] $null)
    $spellings = @{}
    $names = New-Object System.Collections.Generic.List[string]
    if ($ast.ParamBlock) { foreach ($parameter in $ast.ParamBlock.Parameters) { $names.Add($parameter.Name.VariablePath.UserPath) } }
    foreach ($assignment in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true)) {
        if (-not (Test-InScriptScope $assignment)) { continue }
        foreach ($variable in $assignment.Left.FindAll({ param($node) $node -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {
            if ($variable.VariablePath.UserPath -notmatch ':') { $names.Add($variable.VariablePath.UserPath) }
        }
    }
    foreach ($loop in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.ForEachStatementAst] }, $true)) {
        if (Test-InScriptScope $loop) { $names.Add($loop.Variable.VariablePath.UserPath) }
    }
    foreach ($name in $names) {
        $key = $name.ToLowerInvariant()
        if (-not $spellings.ContainsKey($key)) { $spellings[$key] = New-Object System.Collections.Generic.SortedSet[string] ([System.StringComparer]::Ordinal) }
        [void] $spellings[$key].Add($name)
    }
    return $spellings
}

# Those spelled more than one way. (Not the hashtable's .Values: when the script has a variable $values, that is its entry.)
function Get-SpellingClashes([string] $Path) {
    (Get-ScriptVariableSpellings $Path).GetEnumerator() | Where-Object { $_.Value.Count -gt 1 } | ForEach-Object { '$' + (@($_.Value) -join ' / $') }
}

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

Write-Host 'The check finds a variable spelled two ways'
$sample = Join-Path ([System.IO.Path]::GetTempPath()) ("hc360-spellings-" + [guid]::NewGuid().ToString('N') + '.ps1')
[System.IO.File]::WriteAllText($sample, "param([string] `$Service)`n`$Port = 1`nif (`$true) { `$service = Get-Item . }`nfunction F { `$port = 2 }`n`$x = { `$PORT = 3 }`n`$values = 4`n")
try {
    $found = Get-ScriptVariableSpellings $sample
    Assert ((@($found['service']) -join ',') -ceq 'Service,service') 'a parameter and a variable assigned in an if block at script scope'
    Assert ($found['port'].Count -eq 1) 'not one in a function, or in a script block, which have scopes of their own'
    Assert ((@(Get-SpellingClashes $sample) -join '; ') -ceq '$Service / $service') 'and names it, in a script with a variable called $values too'
}
finally {
    Remove-Item -LiteralPath $sample -Force -ErrorAction SilentlyContinue
}

Write-Host 'Each deploy script spells each of its own variables one way'
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows') -Filter '*.ps1' | Sort-Object Name) {
    $clashes = @(Get-SpellingClashes $file.FullName)
    Assert ($clashes.Count -eq 0) "$($file.Name)$(if ($clashes.Count) { ': ' + ($clashes -join '; ') })"
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
