# MEP AUTO BIM (Revit) — Always-On Silent Windows Auto-Updater Agent (Runs every 5 min even when Revit is CLOSED)
$ErrorActionPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

$agentDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$cfgPath    = Join-Path $agentDir 'updater_config.json'
$logPath    = Join-Path $agentDir 'revit_autoupdate_log.txt'
$markerPath = Join-Path $agentDir 'revit_last_auto_update.txt'

function Write-Log([string]$msg) {
    try {
        Add-Content -LiteralPath $logPath -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [AGENT] $msg" -Encoding UTF8
    } catch {}
}

function Parse-NormVer([string]$v) {
    if ([string]::IsNullOrWhiteSpace($v)) { return [version]'0.0.0.0' }
    $s = $v.Trim().TrimStart('v', 'V')
    $raw = $s.Split('.')
    $p = @(0, 0, 0, 0)
    for ($i = 0; $i -lt [Math]::Min(4, $raw.Length); $i++) {
        if ($raw[$i] -match '\d+') { $p[$i] = [int]$Matches[0] }
    }
    return [version]::new($p[0], $p[1], $p[2], $p[3])
}

function Test-ValidPeDll([string]$path, [long]$minBytes) {
    try {
        if (-not (Test-Path -LiteralPath $path)) { return $false }
        $fi = Get-Item -LiteralPath $path
        if ($fi.Length -lt $minBytes) { return $false }
        $fs = [System.IO.File]::OpenRead($path)
        try {
            $b0 = $fs.ReadByte()
            $b1 = $fs.ReadByte()
            return ($b0 -eq 0x4D -and $b1 -eq 0x5A)
        } finally { $fs.Dispose() }
    } catch { return $false }
}

if (-not (Test-Path -LiteralPath $cfgPath)) { exit 0 }

$mutexName = 'Global\MepAutoBimRevit_AlwaysOnUpdater_Mutex'
$createdNew = $false
$mutex = $null
try {
    $mutex = New-Object System.Threading.Mutex($true, $mutexName, [ref]$createdNew)
    if (-not $createdNew) { exit 0 }
} catch {}

try {
    $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $manifestUrl  = ($cfg.manifestUrl + '').Trim()
    $installedVer = ($cfg.installedVersion + '').Trim()
    $addinsRoot   = ($cfg.addinsRoot + '').Trim()

    if ([string]::IsNullOrWhiteSpace($manifestUrl) -or [string]::IsNullOrWhiteSpace($addinsRoot)) { exit 0 }
    if (-not (Test-Path -LiteralPath $addinsRoot)) { exit 0 }

    $sep = if ($manifestUrl.Contains('?')) { '&' } else { '?' }
    $freshUrl = "$manifestUrl${sep}t=$([DateTime]::UtcNow.Ticks)"

    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add('User-Agent', "MepAutoBimRevit-Agent/$installedVer")
    $wc.Headers.Add('Cache-Control', 'no-cache')
    $jsonText = $wc.DownloadString($freshUrl)
    $wc.Dispose()

    $remote = $jsonText | ConvertFrom-Json
    $remoteVer = ($remote.version + '').Trim()
    if ([string]::IsNullOrWhiteSpace($remoteVer)) { exit 0 }

    $vCur = Parse-NormVer $installedVer
    $vRem = Parse-NormVer $remoteVer
    if ($vRem -le $vCur) { exit 0 }

    $safeVer = ($remoteVer -replace '[^0-9A-Za-z._\-]', '')
    $stageRoot = Join-Path $agentDir ("Stage\" + $safeVer)
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null

    $years = @('2020', '2021', '2022', '2023', '2024', '2025', '2026', '2027')
    $copyJobs = @()

    foreach ($yr in $years) {
        $dstDir = Join-Path (Join-Path $addinsRoot $yr) 'MepAutoBim'
        if (-not (Test-Path -LiteralPath $dstDir)) { continue }

        $propName = "zip${yr}Url"
        $zipUrl = $remote.$propName
        if ([string]::IsNullOrWhiteSpace($zipUrl)) { continue }

        $yrStage = Join-Path $stageRoot ("Revit" + $yr)
        $revitDll = Join-Path $yrStage 'MepAutoBim.Revit.dll'
        $coreDll  = Join-Path $yrStage 'MepAutoBim.Core.dll'

        if (-not ((Test-ValidPeDll $revitDll 20480) -and (Test-ValidPeDll $coreDll 8192))) {
            if (Test-Path -LiteralPath $yrStage) { Remove-Item -LiteralPath $yrStage -Recurse -Force -ErrorAction SilentlyContinue }
            New-Item -ItemType Directory -Force -Path $yrStage | Out-Null
            $zipLocal = Join-Path $stageRoot ("HotUpdate_${yr}.zip")

            $dSep = if ($zipUrl.Contains('?')) { '&' } else { '?' }
            $dlUrl = "$zipUrl${dSep}t=$([DateTime]::UtcNow.Ticks)"
            $dwc = New-Object System.Net.WebClient
            $dwc.Headers.Add('User-Agent', "MepAutoBimRevit-Agent/$installedVer")
            $dwc.DownloadFile($dlUrl, $zipLocal)
            $dwc.Dispose()

            [System.IO.Compression.ZipFile]::ExtractToDirectory($zipLocal, $yrStage)
            Remove-Item -LiteralPath $zipLocal -Force -ErrorAction SilentlyContinue
        }

        if ((Test-ValidPeDll $revitDll 20480) -and (Test-ValidPeDll $coreDll 8192)) {
            $copyJobs += ,@($yrStage, $dstDir)
        } else {
            Write-Log "Validation failed for Revit $yr ($remoteVer)."
        }
    }

    if ($copyJobs.Count -eq 0) { exit 0 }

    $revitProcs = Get-Process -Name 'Revit' -ErrorAction SilentlyContinue
    if ($revitProcs) {
        Write-Log "v$remoteVer downloaded & verified in Stage — waiting for Revit to close."
        exit 0
    }

    $allOk = $true
    foreach ($job in $copyJobs) {
        $srcDir = $job[0]
        $dstDir = $job[1]
        $dlls = Get-ChildItem -LiteralPath $srcDir -Filter '*.dll'
        foreach ($f in $dlls) {
            $dstFile = Join-Path $dstDir $f.Name
            $copied = $false
            for ($try = 0; $try -lt 8; $try++) {
                try {
                    Copy-Item -LiteralPath $f.FullName -Destination $dstFile -Force -ErrorAction Stop
                    $copied = $true
                    break
                } catch {
                    Start-Sleep -Milliseconds 700
                }
            }
            if (-not $copied) { $allOk = $false; Write-Log "Locked/Failed: $dstFile" }
        }
    }

    if ($allOk) {
        $cfg.installedVersion = $remoteVer
        ($cfg | ConvertTo-Json -Depth 3) | Set-Content -LiteralPath $cfgPath -Encoding UTF8
        Set-Content -LiteralPath $markerPath -Value $remoteVer -Encoding UTF8
        Remove-Item -LiteralPath (Join-Path $agentDir 'Stage') -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log "SUCCESS: Updated Revit plugin to v$remoteVer automatically while Revit was closed!"
    }
}
catch {
    Write-Log "Agent error: $($_.Exception.Message)"
}
finally {
    if ($mutex) {
        try { $mutex.ReleaseMutex() } catch {}
        try { $mutex.Dispose() } catch {}
    }
}
