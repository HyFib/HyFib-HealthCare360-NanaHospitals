<#
.SYNOPSIS
    Checks what the restore drill (deploy/windows/Invoke-HC360RestoreDrill.ps1) decides from what it reads: the row
    counts psql prints, the summary 'backup check-documents' prints, the comparison with the live server's counts, and
    a copy of the OneDrive folder checked against its manifest. CI runs it in Windows PowerShell 5.1 and in
    PowerShell 7, the two the script runs in.

.DESCRIPTION
    Takes the drill's functions from the script itself (running the script would restore a database) and checks them.
    The summary line is the one DocumentIntegrityCheck.Summary writes, which DocumentIntegrityCheckTests pins on the
    server's side. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$drill = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Invoke-HC360RestoreDrill.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($drill, [ref] $null, [ref] $null)
foreach ($name in 'ConvertFrom-RowCountLines', 'ConvertFrom-DocumentCheck', 'Compare-RowCounts', 'Test-RowCountsFail',
    'Get-BackupSetManifestPath', 'Resolve-BackupSetPath', 'Test-BackupSetFile', 'Test-BackupSetCopy') {
    $function = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true))
    if ($function.Count -ne 1) { throw "Invoke-HC360RestoreDrill.ps1 no longer defines $name." }
    . ([scriptblock]::Create($function[0].Extent.Text))
}

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

Write-Host 'Row counts as psql prints them'
$counts = ConvertFrom-RowCountLines @('clinical.encounters|1250', '', 'patients.patients|431', 'platform.stored_files|0')
Assert ($counts.Count -eq 3) 'three tables, the blank line skipped'
Assert ($counts['patients.patients'] -eq 431) 'a count is read as a number'
Assert ($counts['platform.stored_files'] -eq 0) 'an empty table counts 0'
$threw = $false
try { ConvertFrom-RowCountLines @('not a row count') | Out-Null } catch { $threw = $true }
Assert $threw 'a line that is not "table|count" stops the drill'

Write-Host 'The documents check'
$passed = ConvertFrom-DocumentCheck @('some log line', 'Documents checked: 1520; missing: 0; unreadable: 0; not as saved: 0; without a recorded hash: 3.')
Assert ($null -ne $passed) 'the summary is found among other lines'
Assert ($passed.Checked -eq 1520 -and $passed.WithoutHash -eq 3) 'its numbers are read'
Assert ($passed.Ok) 'nothing missing, unreadable or changed passes'
$failed = ConvertFrom-DocumentCheck @('Documents checked: 1520; missing: 2; unreadable: 0; not as saved: 1; without a recorded hash: 0.')
Assert (-not $failed.Ok) 'a missing or changed document fails'
Assert ($null -eq (ConvertFrom-DocumentCheck @('The server could not be reached.'))) 'no summary is no result, not a pass'

Write-Host 'Comparing with the live server'
$reference = [ordered]@{ 'a.same' = 10L; 'a.fewer' = 20L; 'a.more' = 5L; 'a.missing' = 7L }
$restored = [ordered]@{ 'a.same' = 10L; 'a.fewer' = 18L; 'a.more' = 6L; 'a.new' = 1L }
$comparison = @(Compare-RowCounts $reference $restored)
function StatusOf([string] $Table) { return @($comparison | Where-Object { $_.Table -eq $Table })[0].Status }
Assert ((StatusOf 'a.same') -eq 'same') 'the same count is the same'
Assert ((StatusOf 'a.fewer') -eq 'fewer (added after the backup?)') 'fewer rows are reported, as rows added after the backup'
Assert ((StatusOf 'a.more') -eq 'more than the live server') 'more rows than the live server had are flagged'
Assert ((StatusOf 'a.missing') -eq 'missing') 'a table missing is flagged'
Assert ((StatusOf 'a.new') -eq 'not in the reference') 'a table only in the restored database is reported'
Assert (Test-RowCountsFail $comparison) 'a missing table or more rows fails the drill'
Assert (-not (Test-RowCountsFail @(Compare-RowCounts ([ordered]@{ 'a.x' = 3L; 'a.y' = 4L }) ([ordered]@{ 'a.x' = 3L; 'a.y' = 2L })))) 'fewer rows alone do not'

# A backup in a synced folder's layout (SRS BKS-03), as the server writes it: the archive and its list of documents in
# db\, its manifest in db\manifests\, a list of documents and a document in files\.
Write-Host 'A copy of the OneDrive folder, or one the lab agent wrote out of its vault, against its manifest'
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-drill-' + [guid]::NewGuid().ToString('N'))
function Write-SetFile([string] $Relative, [byte[]] $Bytes) {
    $path = [System.IO.Path]::Combine([string[]] (@($root) + $Relative.Split('/')))
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    [System.IO.File]::WriteAllBytes($path, $Bytes)
    return [pscustomobject]@{ path = $Relative; size = $Bytes.Length; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant(); quickXorHash = 'AAAAAAAAAAAAAAAAAAAAAAAAAAA=' }
}
function Write-SetJson([string] $Relative, $Value) {
    return Write-SetFile $Relative ([System.Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 5)))
}
try {
    $id = 'hc360-20270115-013000-scheduled'
    $archive = Write-SetFile "db/$id.hc360bak" ([byte[]] (1..200 | ForEach-Object { $_ % 256 }))
    $refs = Write-SetFile "db/$id.refs" ([System.Text.Encoding]::ASCII.GetBytes('refs'))
    $document = Write-SetFile 'files/blobs/ab/cd/abcd0001.blob' ([byte[]] (1..64))
    $list = Write-SetJson 'files/lists/list1.json' ([ordered]@{ format = 1; files = @($document) })
    $manifest = [ordered]@{ format = 1; backupId = $id; installation = 'x'; kind = 'scheduled'; startedAt = '2027-01-15T01:30:00+05:30'; writtenAt = '2027-01-15T01:50:00+05:30'
        files = @($archive, $refs); documentLists = @($list); documents = 1; documentBytes = 64 }
    $null = Write-SetJson "db/manifests/$id.manifest.json" $manifest
    $backupFile = [System.IO.Path]::Combine($root, 'db', "$id.hc360bak")

    Assert ((Get-BackupSetManifestPath $backupFile) -like "*manifests*$id.manifest.json") 'the manifest is found beside the archive in db'
    $whole = Test-BackupSetCopy $backupFile
    Assert ($whole.Problems.Count -eq 0) "a whole copy is as the server wrote it ($($whole.Problems -join '; '))"
    Assert ($whole.Files -eq 4 -and $whole.Documents -eq 1 -and $whole.DocumentsHere) 'the archive, its list of documents, the document list and the document are each checked'
    Assert ($whole.Bytes -eq 200 + 4 + $list.size + 64) 'and their bytes counted'

    $blob = [System.IO.Path]::Combine($root, 'files', 'blobs', 'ab', 'cd', 'abcd0001.blob')
    [System.IO.File]::WriteAllBytes($blob, [byte[]] (2..65))
    $changed = Test-BackupSetCopy $backupFile
    Assert (@($changed.Problems) -contains 'files/blobs/ab/cd/abcd0001.blob is not what the server wrote: its SHA-256 differs.') 'a document changed since is found'
    [System.IO.File]::WriteAllBytes($blob, [byte[]] (1..63))
    Assert (@((Test-BackupSetCopy $backupFile).Problems) -contains 'files/blobs/ab/cd/abcd0001.blob holds 63 bytes, not the 64 the server wrote.') 'and one cut short'
    Remove-Item -LiteralPath $blob
    Assert (@((Test-BackupSetCopy $backupFile).Problems) -contains 'files/blobs/ab/cd/abcd0001.blob is not in this copy.') 'and one missing'

    Remove-Item -LiteralPath ([System.IO.Path]::Combine($root, 'files')) -Recurse -Force
    $databaseOnly = Test-BackupSetCopy $backupFile
    Assert (-not $databaseOnly.DocumentsHere -and $databaseOnly.Problems.Count -eq 1 -and $databaseOnly.Problems[0] -like 'This copy holds none of the backup''s 1 documents*') 'a copy of db alone is told to need the documents from another copy'
    Assert ($databaseOnly.Files -eq 2) 'and its own files are still checked'

    $manifest.files = @($archive, [pscustomobject]@{ path = 'db/../../outside.txt'; size = 1; sha256 = $archive.sha256; quickXorHash = 'A' })
    $null = Write-SetJson "db/manifests/$id.manifest.json" $manifest
    Assert (@((Test-BackupSetCopy $backupFile).Problems) -contains "'db/../../outside.txt' is not a path in the backup's folder: the manifest is not one HC360 wrote.") 'a path out of the folder is never read'
    Assert ($null -eq (Resolve-BackupSetPath $root 'C:/Windows/win.ini') -and $null -eq (Resolve-BackupSetPath $root 'db\x') -and $null -eq (Resolve-BackupSetPath $root '/etc/passwd')) 'nor one with a drive, a backslash or a leading /'

    $manifest.backupId = 'hc360-20270114-013000-scheduled'
    $null = Write-SetJson "db/manifests/$id.manifest.json" $manifest
    Assert (@((Test-BackupSetCopy $backupFile).Problems)[0] -like '*is the manifest of hc360-20270114-013000-scheduled, not of*') 'another backup''s manifest is refused'
    [System.IO.File]::WriteAllText([System.IO.Path]::Combine($root, 'db', 'manifests', "$id.manifest.json"), 'not json')
    Assert (@((Test-BackupSetCopy $backupFile).Problems)[0] -like '*is not one HC360 wrote*') 'and one that does not read'

    Remove-Item -LiteralPath ([System.IO.Path]::Combine($root, 'db', 'manifests')) -Recurse -Force
    Assert ($null -eq (Test-BackupSetCopy $backupFile)) 'a backup in a USB disk''s or NAS share''s folder has no manifest to check against'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
