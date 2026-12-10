# Aquila Helper installer: lets this PC's graphics card help Aquila on your main computer.
# What it does: puts AquilaHelper.exe in C:\AquilaHelper, lets it through Windows Firewall for your home network
# only, makes it start when you sign in, and starts it. Windows asks once for permission (for the firewall).

$ErrorActionPreference = 'Stop'
$branch = 'claude/skin-colour-179686450830002-build'
$base = "https://raw.githubusercontent.com/kagetora87/Aquila_Local/$branch/helper"
$dir = 'C:\AquilaHelper'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Windows will ask for permission (to let Aquila Helper through the firewall). Click Yes.'
    Start-Process powershell -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit
}

try {
    Write-Host ''
    Write-Host '  Installing Aquila Helper...'
    New-Item -ItemType Directory -Force $dir | Out-Null
    Get-Process AquilaHelper -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    $manifest = (Invoke-WebRequest -UseBasicParsing "$base/manifest.txt").Content -split "`n" | Where-Object { $_.Trim() }
    $parts = [int](($manifest | Where-Object { $_ -like 'parts *' }) -replace 'parts ', '')
    $sha = (($manifest | Where-Object { $_ -like 'sha256 *' }) -replace 'sha256 ', '').Trim()
    $tmp = Join-Path $dir 'AquilaHelper.exe.download'
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
    $out = [IO.File]::Open($tmp, 'Create')
    try {
        for ($i = 0; $i -lt $parts; $i++) {
            Write-Host "  Downloading part $($i + 1) of $parts..."
            $bytes = (Invoke-WebRequest -UseBasicParsing "$base/AquilaHelper.exe.part$i").Content
            $out.Write($bytes, 0, $bytes.Length)
        }
    } finally { $out.Close() }
    $got = (Get-FileHash $tmp -Algorithm SHA256).Hash
    if ($got -ne $sha) { throw "The download didn't match its fingerprint ($got), so it wasn't installed. Try again in a minute." }
    Move-Item $tmp (Join-Path $dir 'AquilaHelper.exe') -Force

    Write-Host '  Letting it through Windows Firewall (home network only)...'
    Get-NetFirewallRule -DisplayName 'Aquila Helper*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName 'Aquila Helper' -Direction Inbound -Action Allow -Program (Join-Path $dir 'AquilaHelper.exe') -Profile Any -RemoteAddress LocalSubnet | Out-Null
    New-NetFirewallRule -DisplayName 'Aquila Helper (shared model)' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 50052 -Profile Any -RemoteAddress LocalSubnet | Out-Null

    Write-Host '  Making it start when you sign in...'
    $startup = [Environment]::GetFolderPath('Startup')
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $startup 'Aquila Helper.lnk'))
    $link.TargetPath = Join-Path $dir 'AquilaHelper.exe'
    $link.WorkingDirectory = $dir
    $link.WindowStyle = 7
    $link.Save()

    Write-Host '  Starting it...'
    # Through Explorer, so it runs as you rather than as administrator.
    Start-Process explorer.exe -ArgumentList "`"$(Join-Path $dir 'AquilaHelper.exe')`""
    Write-Host ''
    Write-Host '  Done. A window called "Aquila Helper" opened. It shows this PC''s pairing code.' -ForegroundColor Green
    Write-Host '  The first time, it also downloads its engine (about 680 MB); that runs by itself.'
} catch {
    Write-Host ''
    Write-Host ('  Something went wrong: ' + $_.Exception.Message) -ForegroundColor Red
}
Write-Host ''
Read-Host '  Press Enter to close this window'

