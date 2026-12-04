param(
    [Parameter(Mandatory = $true)][string]$DownloadedZip,
    [ValidateSet('drawing', 'leaf', 'unauthorized')][string]$Scenario = 'drawing'
)
$ErrorActionPreference = 'Stop'
# Only edits a fresh copy of the synthetic UI fixture ZIP, never a real CAD file or downloaded original.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$taskTarget = Join-Path $env:TEMP ('swpdm_dev017_upload_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskTarget | Out-Null
$taskOutput = Join-Path $taskTarget ($Scenario + '.zip')
Copy-Item -LiteralPath $DownloadedZip -Destination $taskOutput
$taskArchive = [System.IO.Compression.ZipFile]::Open($taskOutput, 'Update')
try {
    $taskEntry = @($taskArchive.Entries | Where-Object { if($Scenario -eq 'drawing'){$_.Name -like '*WORK-D*.slddrw'}elseif($Scenario -eq 'leaf'){$_.Name -like '*WORK-A*.sldprt'}else{$_.Name -like '*WORK-REF*.sldprt'} })
    if($taskEntry.Count -ne 1){ throw 'Expected a unique synthetic fixture file.' }
    $taskReader = [System.IO.StreamReader]::new($taskEntry[0].Open())
    try { $taskText = $taskReader.ReadToEnd() } finally { $taskReader.Dispose() }
    $taskDocument = $taskText | ConvertFrom-Json
    if($taskDocument.PartNumber -notlike 'WORK-*'){ throw 'Not the synthetic workflow fixture; refusing to modify.' }
    $taskName = $taskEntry[0].FullName
    $taskEntry[0].Delete()
    $taskWriter = [System.IO.StreamWriter]::new($taskArchive.CreateEntry($taskName).Open(), [System.Text.UTF8Encoding]::new($false))
    try { $taskWriter.Write($taskText + " `n") } finally { $taskWriter.Dispose() }
} finally { $taskArchive.Dispose() }
Write-Output $taskOutput
