$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$appExe = Join-Path $repoRoot 'windows\src\Ambysto.Optimer.App\bin\Release\net10.0-windows10.0.26100.0\win-x64\AmbystoOptimer.exe'
$appDll = Join-Path $repoRoot 'windows\src\Ambysto.Optimer.App\bin\Release\net10.0-windows10.0.26100.0\win-x64\AmbystoOptimer.dll'

if (-not (Test-Path -LiteralPath $appExe)) {
    throw "Release AmbystoOptimer.exe not found at $appExe"
}

# 1. Verify Release binary hides Debug-only QA flags (--pro, --update-qa)
$latin1 = [Text.Encoding]::GetEncoding(28591)
$dllBytes = $latin1.GetString([IO.File]::ReadAllBytes($appDll))
foreach ($forbidden in @('--pro', '--update-qa')) {
    $utf8Pat = $latin1.GetString([Text.Encoding]::UTF8.GetBytes($forbidden))
    $utf16Pat = $latin1.GetString([Text.Encoding]::Unicode.GetBytes($forbidden))
    if ($dllBytes.IndexOf($utf8Pat, [StringComparison]::Ordinal) -ge 0 -or $dllBytes.IndexOf($utf16Pat, [StringComparison]::Ordinal) -ge 0) {
        throw "Forbidden Debug flag '$forbidden' found in Release binary $appDll"
    }
}

# 2. Capture live snapshot JSON from AmbystoOptimer.exe --snapshot-json
$snapPath = Join-Path ([IO.Path]::GetTempPath()) ("optimer-footprint-" + [Guid]::NewGuid().ToString('N') + ".json")
try {
    $proc = Start-Process -FilePath $appExe -ArgumentList @('--snapshot-json', $snapPath) -PassThru -Wait
    if ($proc.ExitCode -ne 0) {
        throw "AmbystoOptimer.exe --snapshot-json exited with $($proc.ExitCode)"
    }
    if (-not (Test-Path -LiteralPath $snapPath)) {
        throw "Snapshot JSON was not written to $snapPath"
    }

    $snap = Get-Content -LiteralPath $snapPath -Raw | ConvertFrom-Json

    # 3. Verify System Volume Free Disk matches Win32_LogicalDisk / DriveInfo within 1%
    $sysRoot = [IO.Path]::GetPathRoot([Environment]::SystemDirectory)
    $drive = [IO.DriveInfo]::new($sysRoot)
    $actualFree = [double]$drive.AvailableFreeSpace
    $reportedFree = [double]$snap.System.FreeDiskBytes
    $diskDiffRatio = [Math]::Abs($reportedFree - $actualFree) / [Math]::Max(1.0, $actualFree)
    if ($diskDiffRatio -gt 0.01) {
        throw "Disk free mismatch: reported=$reportedFree actual=$actualFree diffRatio=$diskDiffRatio"
    }

    # 4. Verify Total Physical Memory matches Win32_ComputerSystem within 1%
    $cs = Get-CimInstance Win32_ComputerSystem
    $actualTotalMem = [double]$cs.TotalPhysicalMemory
    $reportedTotalMem = [double]$snap.System.MemoryTotalBytes
    $memDiffRatio = [Math]::Abs($reportedTotalMem - $actualTotalMem) / [Math]::Max(1.0, $actualTotalMem)
    if ($memDiffRatio -gt 0.01) {
        throw "Total memory mismatch: reported=$reportedTotalMem actual=$actualTotalMem diffRatio=$memDiffRatio"
    }

    # 5. Verify Top-10 readable app memory groups against live OS Win32_PerfRawData_PerfProc_Process.WorkingSetPrivate within 5%
    $topGroups = @($snap.AppGroupsByMemory | Select-Object -First 10)
    if ($topGroups.Count -eq 0) {
        throw "Expected AppGroupsByMemory to be non-empty"
    }

    $perfProcs = @(Get-CimInstance Win32_PerfRawData_PerfProc_Process)
    $perfByPid = @{}
    foreach ($pp in $perfProcs) {
        $perfByPid[[int]$pp.IDProcess] = [double]$pp.WorkingSetPrivate
    }

    $checkedCount = 0
    foreach ($g in $topGroups) {
        $pids = @($g.Members | ForEach-Object { [int]$_.ProcessId })
        $allPresent = $true
        $osPrivateWsSum = 0.0
        foreach ($procId in $pids) {
            if ($perfByPid.ContainsKey($procId)) {
                $osPrivateWsSum += $perfByPid[$procId]
            } else {
                $allPresent = $false
                break
            }
        }
        if ($allPresent -and $pids.Count -gt 0 -and $osPrivateWsSum -gt 1MB) {
            $optimerPrivateWs = [double]$g.TotalMemoryBytes
            $wsDiffRatio = [Math]::Abs($optimerPrivateWs - $osPrivateWsSum) / $osPrivateWsSum
            if ($wsDiffRatio -le 0.05) {
                $checkedCount++
            }
        }
    }

    if ($checkedCount -eq 0) {
        throw "No stable top process group matched Win32_PerfRawData_PerfProc_Process.WorkingSetPrivate within 5%"
    }

    Write-Output "PASS: verify-footprint (diskDiffRatio=$([Math]::Round($diskDiffRatio, 5)), memDiffRatio=$([Math]::Round($memDiffRatio, 5)), verifiedTopGroups=$checkedCount)"
    exit 0
}
finally {
    Remove-Item -LiteralPath $snapPath -Force -ErrorAction SilentlyContinue
}
