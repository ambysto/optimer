param(
    [string]$AppPath = "",
    [string]$OutputJsonPath = ""
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
if ([string]::IsNullOrWhiteSpace($AppPath)) {
    $AppPath = Join-Path $repoRoot 'windows\src\Ambysto.Optimer.App\bin\Release\net10.0-windows10.0.26100.0\win-x64\AmbystoOptimer.exe'
}

if (-not (Test-Path -LiteralPath $AppPath)) {
    throw "AmbystoOptimer.exe not found at $AppPath"
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$seedDir = Join-Path ([IO.Path]::GetTempPath()) ("optimer-perf-seed-" + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $seedDir -Force)

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $AppPath
$psi.WorkingDirectory = [IO.Path]::GetDirectoryName($AppPath)
$psi.UseShellExecute = $false
$psi.Arguments = "--open dashboard --test-seed `"$seedDir`""

$sw = [Diagnostics.Stopwatch]::StartNew()
$proc = [Diagnostics.Process]::Start($psi)

try {
    $launchMs = $null
    while ($sw.ElapsedMilliseconds -lt 15000) {
        if ($proc.HasExited) {
            throw "AmbystoOptimer.exe exited early with code $($proc.ExitCode)"
        }

        $win = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [System.Windows.Automation.TreeScope]::Children,
            (New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)),
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Ambysto Optimer')))))

        if ($null -ne $win) {
            $chip = $win.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'HealthChipMemory')))
            if ($null -ne $chip -and -not $chip.Current.IsOffscreen) {
                $launchMs = $sw.ElapsedMilliseconds
                break
            }
        }

        Start-Sleep -Milliseconds 25
    }

    if ($null -eq $launchMs) {
        throw "MainWindow did not become ready within 15,000 ms"
    }

    # Measure idle CPU and Working Set over a 6-second window after launch settles
    Start-Sleep -Milliseconds 1000
    $proc.Refresh()
    $cpuStart = $proc.TotalProcessorTime
    $wallStart = [Diagnostics.Stopwatch]::StartNew()
    $logicalCores = [Environment]::ProcessorCount

    Start-Sleep -Seconds 6
    $proc.Refresh()
    $wallSeconds = $wallStart.Elapsed.TotalSeconds
    $cpuDeltaSeconds = ($proc.TotalProcessorTime - $cpuStart).TotalSeconds
    $idleCpuPercent = [Math]::Round(($cpuDeltaSeconds / ($wallSeconds * $logicalCores)) * 100.0, 2)
    $workingSetBytes = $proc.WorkingSet64
    $workingSetMiB = [Math]::Round($workingSetBytes / 1MB, 2)

    $result = [ordered]@{
        timestampUtc = [DateTime]::UtcNow.ToString('o')
        appPath = $AppPath
        launchMilliseconds = $launchMs
        workingSetBytes = $workingSetBytes
        workingSetMiB = $workingSetMiB
        idleCpuPercent = $idleCpuPercent
        logicalCores = $logicalCores
    }

    if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath)) {
        $outDir = [IO.Path]::GetDirectoryName($OutputJsonPath)
        if (-not [string]::IsNullOrEmpty($outDir)) {
            [void](New-Item -ItemType Directory -Path $outDir -Force)
        }
        ($result | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath $OutputJsonPath -Encoding UTF8
    }

    Write-Output ("PASS: perf-check launchMs=$launchMs workingSetMiB=$workingSetMiB idleCpuPercent=$idleCpuPercent%")
    exit 0
}
finally {
    if (-not $proc.HasExited) {
        [void]$proc.CloseMainWindow()
        if (-not $proc.WaitForExit(5000)) {
            $proc.Kill()
            [void]$proc.WaitForExit(3000)
        }
    }
    $proc.Dispose()
    Remove-Item -LiteralPath $seedDir -Recurse -Force -ErrorAction SilentlyContinue
}
