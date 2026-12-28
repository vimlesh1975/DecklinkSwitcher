param(
    [string]$Configuration = "Release",
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"
$projectRoot = $PSScriptRoot
if (-not (Test-Path (Join-Path $projectRoot "DecklinkSwitcher.csproj"))) {
    $projectRoot = "D:\___newp\DecklinkSwitcher"
}
$projectFile = Join-Path $projectRoot "DecklinkSwitcher.csproj"
$binDir = Join-Path $projectRoot "bin\$Configuration\net10.0-windows\win-x64"

# Close any running instances so build and cleanup don't hit file lock errors
$runningProcesses = Get-Process -Name "DecklinkSwitcher*" -ErrorAction SilentlyContinue
if ($runningProcesses) {
    foreach ($proc in $runningProcesses) {
        Write-Host "Stopping running instance: $($proc.ProcessName) (PID: $($proc.Id))..." -ForegroundColor Yellow
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    }
    Start-Sleep -Milliseconds 500
}

Write-Host "Building DecklinkSwitcher ($Configuration)..." -ForegroundColor Cyan
& dotnet build $projectFile -c $Configuration

if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed with exit code $LASTEXITCODE."
    exit $LASTEXITCODE
}

$destExe = $null
$origExe = Join-Path $binDir "DecklinkSwitcher.exe"
if (Test-Path $origExe) {
    $timestamp = Get-Date -Format "dd-MM-yyyy_HH-mm-ss"
    $destExe = Join-Path $binDir "DecklinkSwitcher_$timestamp.exe"
    
    # Remove previous timestamped executables
    $oldExes = Get-ChildItem -Path $binDir -Filter "DecklinkSwitcher_*.exe" -ErrorAction SilentlyContinue
    foreach ($old in $oldExes) {
        try {
            Remove-Item -Path $old.FullName -Force -ErrorAction Stop
            Write-Host "Deleted old executable: $($old.Name)" -ForegroundColor Yellow
        }
        catch {
            Write-Warning "Could not delete old executable '$($old.Name)': $($_.Exception.Message)"
        }
    }

    Copy-Item -Path $origExe -Destination $destExe -Force
    Write-Host "Created: DecklinkSwitcher_$timestamp.exe" -ForegroundColor Green
    
    Remove-Item -Path $origExe -Force
    Write-Host "Deleted original DecklinkSwitcher.exe" -ForegroundColor Yellow

    Write-Host "`nBuild complete. Latest executable:" -ForegroundColor Cyan
    Write-Host "  $destExe" -ForegroundColor White
}

# Ensure external runtime binaries (ffmpeg.exe, Processing.NDI.Lib.x64.dll) are present in non-Debug output
$debugBinDir = Join-Path $projectRoot "bin\Debug\net10.0-windows\win-x64"
if ($Configuration -ne "Debug" -and (Test-Path $debugBinDir)) {
    foreach ($extFile in @("ffmpeg.exe", "Processing.NDI.Lib.x64.dll", "yt-dlp.exe")) {
        $srcExt = Join-Path $debugBinDir $extFile
        $dstExt = Join-Path $binDir $extFile
        if ((Test-Path $srcExt) -and -not (Test-Path $dstExt)) {
            Copy-Item -Path $srcExt -Destination $dstExt -Force
            Write-Host "Copied $extFile to $Configuration output." -ForegroundColor Green
        }
    }
}

# Prune non-win-x64 native runtime folders (e.g. win-arm64, win-x86, osx, linux) to keep output win-x64 only
$runtimesDir = Join-Path $binDir "runtimes"
if (Test-Path $runtimesDir) {
    Get-ChildItem -Path $runtimesDir -Directory | Where-Object { $_.Name -ne "win-x64" } | ForEach-Object {
        Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Pruned unused runtime folder: runtimes\$($_.Name)" -ForegroundColor Yellow
    }
}

if (-not $NoLaunch -and $destExe -and (Test-Path $destExe)) {
    Write-Host "Launching $destExe..." -ForegroundColor Cyan
    $launchedPid = $null
    try {
        # Launch via WMI Win32_Process.Create so the GUI app is fully detached from the shell/job object
        $res = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
            CommandLine      = "`"$destExe`""
            CurrentDirectory = $binDir
        } -ErrorAction Stop
        if ($res.ReturnValue -eq 0 -and $res.ProcessId) {
            $launchedPid = [int]$res.ProcessId
        }
    }
    catch {
        # Fallback to explorer.exe (also detached from shell job object)
        Start-Process -FilePath "explorer.exe" -ArgumentList "`"$destExe`""
    }

    try {
        $exeBaseName = [System.IO.Path]::GetFileNameWithoutExtension($destExe)
        $deadline = (Get-Date).AddSeconds(10)
        $proc = $null
        while ((Get-Date) -lt $deadline) {
            $proc = if ($launchedPid) {
                Get-Process -Id $launchedPid -ErrorAction SilentlyContinue
            } else {
                Get-Process -Name $exeBaseName -ErrorAction SilentlyContinue | Select-Object -First 1
            }
            if ($proc -and $proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 150
        }
        if ($proc -and $proc.MainWindowHandle -ne [IntPtr]::Zero) {
            Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class BuildLaunchWinApi {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
"@ -ErrorAction SilentlyContinue
            $hwnd = $proc.MainWindowHandle
            [BuildLaunchWinApi]::ShowWindow($hwnd, 9) | Out-Null
            [BuildLaunchWinApi]::SetWindowPos($hwnd, [IntPtr](-1), 0, 0, 0, 0, 0x0003) | Out-Null
            [BuildLaunchWinApi]::SetWindowPos($hwnd, [IntPtr](-2), 0, 0, 0, 0, 0x0003) | Out-Null
            [BuildLaunchWinApi]::SetForegroundWindow($hwnd) | Out-Null
        }
    }
    catch {
        # Non-fatal if window activation is blocked
    }
}
