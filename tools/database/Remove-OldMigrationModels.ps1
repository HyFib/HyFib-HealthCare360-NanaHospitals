<#
.SYNOPSIS
    Removes the tables from the copy of the database model in the Designer file of every migration except the first and
    the newest three, so the server project stays small enough to compile.

.DESCRIPTION
    `dotnet ef migrations add` writes each migration as two files: the migration itself, with its Up and Down methods,
    and a .Designer.cs whose BuildTargetModel method holds a full copy of the EF model after it, about 2.4 MB of nested
    lambdas for HC360. With 172 migrations the copies came to 325 MB, 98% of the server project: compiling it took 70
    minutes and more than 12 GB of memory, and in November 2026 CI's Windows runners stopped finishing it.

    Applying a migration needs only the model's own settings, not its tables. EF reads ProductVersion above all: without
    it EF does not trust the migration's record of a column's old type, and alters the type again. So the script keeps
    the settings and removes the entity definitions, the 98%. That was checked when the script was added: the full up
    and down scripts EF generates, and the schema of a new database, are identical before and after. The script keeps
    the whole model where it is used:
    - in the first migration, which MigrationBaseline uses to adopt a database created before migrations existed;
    - in the newest three, which `dotnet ef migrations remove` uses to check and restore the snapshot;
    - in a migration that changes data (InsertData, UpdateData, DeleteData), and in the one before it. EF reads the
      tables to generate SQL that changes rows: which columns are identities, so that it moves their sequences past the
      rows it inserts, and each column's type. It generates a migration's Down with the previous migration's model.
    HospitalDbContextModelSnapshot.cs, the model `dotnet ef migrations add` compares with, is never touched. Every
    migration keeps its id ([Migration]), its context ([DbContext]) and its Up and Down methods, so a database that has
    applied it is unaffected.

    Every file is checked before any is written. A file not in the shape `dotnet ef` generates is refused, with the
    reason, and then nothing is changed. Run the script after `dotnet ef migrations add`: the architecture tests fail
    until it has run.

.PARAMETER Migrations
    The migrations folder. Defaults to the server project's.

.EXAMPLE
    .\tools\database\Remove-OldMigrationModels.ps1

    Removes the tables no longer used, and lists the migrations that keep their whole model.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string] $Migrations = (Join-Path $PSScriptRoot '../../src/server/HyFib.HealthCare360.Server/Persistence/Migrations')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The newest migrations that keep their whole model; the first keeps its own as well. MigrationModelTests in
# tests/HyFib.HealthCare360.ArchitectureTests checks the same number.
$newest = 3
$method = '        protected override void BuildTargetModel(ModelBuilder modelBuilder)'
$entity = '            modelBuilder.Entity('
$note = @(
    "            // Only the model's own settings are kept here, not its tables: EF reads them, ProductVersion above all, to",
    '            // generate the same SQL for this migration (tools/database/Remove-OldMigrationModels.ps1).')
$strict = New-Object System.Text.UTF8Encoding($false, $true)

$folder = (Resolve-Path -LiteralPath $Migrations).Path
[string[]] $designers = @(Get-ChildItem -LiteralPath $folder -Filter '*.Designer.cs' -File | ForEach-Object { $_.FullName })
if ($designers.Count -eq 0) {
    throw "There are no migrations (*.Designer.cs) in $folder."
}
[System.Array]::Sort($designers, [System.StringComparer]::Ordinal)

$keep = @{}
$keep[$designers[0]] = $true
for ($i = [Math]::Max(1, $designers.Count - $newest); $i -lt $designers.Count; $i++) {
    $keep[$designers[$i]] = $true
}

# A migration that changes data keeps its whole model, and so does the one before it, whose model EF uses for its Down.
for ($i = 0; $i -lt $designers.Count; $i++) {
    $migration = $designers[$i] -replace '\.Designer\.cs$', '.cs'
    if ((Test-Path -LiteralPath $migration) -and ([System.IO.File]::ReadAllText($migration) -cmatch '\.(InsertData|UpdateData|DeleteData)\(')) {
        $keep[$designers[$i]] = $true
        if ($i -gt 0) { $keep[$designers[$i - 1]] = $true }
    }
}

function Test-Tables([string] $Text) {
    return $Text.Contains("`n$entity")
}

# The file without the tables in its model, or $null when it has none already. Throws when the file is not in the shape
# dotnet ef generates: the attributes, the class, and BuildTargetModel as its only member, with the model's settings
# first and then its entities; then the end of the class and of the namespace.
function Get-WithoutTables([string] $Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $skip = 0
    if ($bom) { $skip = 3 }
    $text = $strict.GetString($bytes, $skip, $bytes.Length - $skip)
    if (-not (Test-Tables $text)) {
        return $null
    }

    $newline = "`n"
    if ($text.Contains("`r`n")) { $newline = "`r`n" }
    [string[]] $lines = $text.Split([string[]] @($newline), [System.StringSplitOptions]::None)
    $start = [System.Array]::IndexOf($lines, $method)
    $last = $lines.Length - 1
    $first = -1
    if ($start -ge 0) {
        for ($i = $start + 3; $i -lt $last; $i++) {
            if ($lines[$i].StartsWith($entity, [System.StringComparison]::Ordinal)) { $first = $i; break }
        }
    }

    $reason = $null
    if ([regex]::Matches($text, 'BuildTargetModel').Count -ne 1) {
        $reason = 'BuildTargetModel appears more than once'
    }
    elseif ($start -lt 5) {
        $reason = "it has no line '$($method.Trim())' after its class"
    }
    elseif ($lines[$start - 1] -cne '        /// <inheritdoc />' -or $lines[$start - 2] -cne '    {' -or
        $lines[$start - 3] -cnotmatch '^    partial class \w+$' -or
        $lines[$start - 4] -cnotmatch '^    \[Migration\("[^"]+"\)\]$' -or
        $lines[$start - 5] -cnotmatch '^    \[DbContext\(typeof\(\w+\)\)\]$') {
        $reason = 'the lines before BuildTargetModel are not the two attributes, the class and its brace'
    }
    elseif ($lines[$start + 1] -cne '        {' -or $lines[$start + 2] -cne '#pragma warning disable 612, 618') {
        $reason = 'BuildTargetModel does not start the way dotnet ef writes it'
    }
    elseif ($last -lt $start + 7 -or $lines[$last] -cne '' -or $lines[$last - 1] -cne '}' -or $lines[$last - 2] -cne '    }' -or
        $lines[$last - 3] -cne '        }' -or $lines[$last - 4] -cne '#pragma warning restore 612, 618') {
        $reason = 'the file does not end with BuildTargetModel, then the end of the class and of the namespace'
    }
    elseif ($first -lt 0 -or $first -ge $last - 4) {
        $reason = 'its entities are not inside BuildTargetModel'
    }
    elseif (-not ((@($lines[($start + 3)..($first - 1)]) -join "`n").Contains('.HasAnnotation("ProductVersion", "'))) {
        $reason = 'its model has no ProductVersion before the entities, which EF needs to generate the same SQL'
    }
    else {
        for ($i = $first; $i -lt $last - 4; $i++) {
            if ($lines[$i] -cmatch '^            \S' -and -not $lines[$i].StartsWith($entity, [System.StringComparison]::Ordinal)) {
                $reason = "something other than an entity follows the first entity, at line $($i + 1)"
                break
            }
        }
    }
    if ($reason) {
        throw "$([System.IO.Path]::GetFileName($Path)) is not in the shape dotnet ef generates: $reason. Nothing was changed; remove its entities by hand."
    }

    # The model's settings, without the blank line that separated them from the entities, then the note and the end.
    $end = $first - 1
    while ($lines[$end] -ceq '') { $end-- }
    [string[]] $kept = @($lines[0..$end]) + @('') + $note + @($lines[($last - 4)..$last])
    return [pscustomobject] @{
        Content  = [string]::Join($newline, $kept)
        Encoding = New-Object System.Text.UTF8Encoding($bom)
    }
}

# Every file is checked before any is written.
$changes = New-Object System.Collections.Generic.List[object]
$already = 0
foreach ($path in $designers) {
    if ($keep.ContainsKey($path)) {
        continue
    }

    $without = Get-WithoutTables $path
    if ($null -eq $without) {
        $already++
        continue
    }

    $changes.Add([pscustomobject] @{ Path = $path; Content = $without.Content; Encoding = $without.Encoding })
}

$written = 0
foreach ($change in $changes) {
    if ($PSCmdlet.ShouldProcess([System.IO.Path]::GetFileName($change.Path), "Remove the tables from the model's copy")) {
        [System.IO.File]::WriteAllText($change.Path, $change.Content, $change.Encoding)
        $written++
    }
}

$kept = @()
foreach ($path in $designers) {
    if (-not $keep.ContainsKey($path)) {
        continue
    }

    $name = [System.IO.Path]::GetFileName($path) -replace '\.Designer\.cs$', ''
    $kept += $name
    if (-not (Test-Tables ([System.IO.File]::ReadAllText($path)))) {
        Write-Warning "$name has no tables in its model, though it is one of the migrations that keep theirs. Restore its .Designer.cs from git."
    }
}

Write-Host "Removed the tables from the model in $written migration(s); $already had none already. Whole model kept in: $($kept -join ', ')."
