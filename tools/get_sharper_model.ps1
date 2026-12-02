# Downloads the sharper model (Gemma 4 31B ARA-heretic Q6_K, about 26 GB) much faster than the app does, by
# fetching 8 pieces at once instead of one long stream. Carries on from what the app already downloaded,
# checks the file's fingerprint, and puts it where the app looks. Afterwards press "Download the sharper model"
# in Other PCs once more: it sees the finished file and switches to it straight away.
# Close the Other PCs window (or Aquila) first so the app's own download isn't writing to the same file.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'mradermacher/gemma-4-31B-it-ARA-heretic-GGUF'
$name = 'gemma-4-31B-it-ARA-heretic.Q6_K.gguf'
$pieces = 8
$app = 'C:\Aquila\Aquila Local 2.1'

$folder = Join-Path $app 'models'
try {
    $s = Get-Content (Join-Path $app 'Data\settings.json') -Raw | ConvertFrom-Json
    if ($s.ModelPath -and (Test-Path (Split-Path $s.ModelPath))) { $folder = Split-Path $s.ModelPath }
} catch { }
New-Item -ItemType Directory -Force $folder | Out-Null

Write-Host "Asking Hugging Face for the file..."
$tree = Invoke-RestMethod "https://huggingface.co/api/models/$repo/tree/main"
$f = $tree | Where-Object { $_.path -eq $name } | Select-Object -First 1
if (-not $f) { throw "Hugging Face doesn't list $name right now." }
$size = [int64]$f.lfs.size
$sha = ($f.lfs.oid -replace '^sha256:', '').ToUpperInvariant()
$url = "https://huggingface.co/$repo/resolve/main/$name"

$target = Join-Path $folder $name
$part = "$target.part"
if ((Test-Path $target) -and (Get-Item $target).Length -eq $size) {
    Write-Host "Already downloaded: $target"
    Write-Host "DONE. In Aquila, open Other PCs and press 'Download the sharper model' once more."
    exit 0
}
$have = if (Test-Path $part) { (Get-Item $part).Length } else { 0 }
if ($have -gt $size) { Remove-Item $part; $have = 0 }
$free = (Get-PSDrive ($folder.Substring(0, 1))).Free
if ($free -lt ($size - $have) * 2 + 2GB) { throw ("Not enough free space: needs about {0:N0} GB free." -f ((($size - $have) * 2) / 1GB + 2)) }
Write-Host ("Keeping the {0:N1} GB the app already downloaded; fetching the other {1:N1} GB in $pieces pieces at once." -f ($have / 1GB), (($size - $have) / 1GB))

$chunkDir = "$target.pieces"
New-Item -ItemType Directory -Force $chunkDir | Out-Null
$left = $size - $have
$step = [int64][math]::Ceiling($left / $pieces)
$chunks = @()
for ($i = 0; $i -lt $pieces; $i++) {
    $a = $have + $i * $step
    if ($a -ge $size) { break }
    $b = [math]::Min($size - 1, $a + $step - 1)
    $chunks += [pscustomobject]@{ File = (Join-Path $chunkDir "piece$i"); From = $a; To = $b; Bytes = $b - $a + 1 }
}

for ($round = 1; $round -le 5; $round++) {
    $todo = @($chunks | Where-Object { -not ((Test-Path $_.File) -and (Get-Item $_.File).Length -eq $_.Bytes) })
    if ($todo.Count -eq 0) { break }
    if ($round -gt 1) { Write-Host "Retrying $($todo.Count) piece(s) that didn't finish..." }
    $procs = foreach ($c in $todo) {
        Start-Process curl.exe -NoNewWindow -PassThru -ArgumentList @('-L', '-s', '-S', '--retry', '10', '--retry-delay', '5', '-r', "$($c.From)-$($c.To)", '-o', "`"$($c.File)`"", $url)
    }
    $t0 = Get-Date; $done0 = ($chunks | ForEach-Object { if (Test-Path $_.File) { (Get-Item $_.File).Length } else { 0 } } | Measure-Object -Sum).Sum
    while (@($procs | Where-Object { -not $_.HasExited }).Count -gt 0) {
        Start-Sleep 5
        $done = ($chunks | ForEach-Object { if (Test-Path $_.File) { (Get-Item $_.File).Length } else { 0 } } | Measure-Object -Sum).Sum
        $rate = ($done - $done0) / [math]::Max(1, ((Get-Date) - $t0).TotalSeconds)
        $mins = if ($rate -gt 0) { [math]::Ceiling(($left - $done) / $rate / 60) } else { '?' }
        Write-Host ("  {0:N1} of {1:N1} GB  ({2:N0} MB/s, about {3} min left)" -f (($have + $done) / 1GB), ($size / 1GB), ($rate / 1MB), $mins)
    }
}
$bad = @($chunks | Where-Object { -not ((Test-Path $_.File) -and (Get-Item $_.File).Length -eq $_.Bytes) })
if ($bad.Count -gt 0) { throw "Some pieces didn't download. Run this again: it keeps the finished pieces." }

Write-Host "Joining the pieces..."
$out = [System.IO.File]::Open($part, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
try {
    foreach ($c in $chunks) {
        $in = [System.IO.File]::OpenRead($c.File)
        try { $in.CopyTo($out, 4MB) } finally { $in.Close() }
    }
} finally { $out.Close() }
if ((Get-Item $part).Length -ne $size) { throw "The joined file is the wrong size. Tell Claude." }
Remove-Item -Recurse -Force $chunkDir

Write-Host "Checking the file's fingerprint (a couple of minutes)..."
$got = (Get-FileHash $part -Algorithm SHA256).Hash
if ($got -ne $sha) {
    Remove-Item $part
    throw "The fingerprint didn't match, so the file was thrown away. Run this again."
}
Move-Item -Force $part $target
Write-Host "Fingerprint OK: $target"
Write-Host "DONE. In Aquila, open Other PCs and press 'Download the sharper model' once more."
