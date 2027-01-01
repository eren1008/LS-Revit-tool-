using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MepAutoBim.Core.Licensing;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace MepAutoBim.Revit.Licensing
{
    public class RevitRemoteUpdateManifest
    {
        public string Version { get; set; } = "";
        public string ReleaseDate { get; set; } = "";
        public string Notes { get; set; } = "";
        public string InstallerUrl { get; set; } = "";
        public Dictionary<string, string> YearZipUrls { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// محرك التحديث الصامت التلقائي بالكامل لإضافة Revit (Always-On Windows Agent + In-App Sync):
    /// • يثبّت وكيل ويندوز خفياً (Scheduled Task كل 5 دقائق + عند تشغيل الويندوز) يعمل حتى لو كان الريفت مغلقاً تماماً!
    /// • فور نشر أي إصدار جديد على GitHub يحمّله ويستبدل ملفات الـ DLL تلقائياً بدون فتح الريفت وبدون Check Update!
    /// • ولو كان الريفت مفتوحاً: يفحص كل 5 دقائق بالخلفية ويحمّل النسخة ويطبّقها فور إغلاق الريفت.
    /// </summary>
    public static class RevitSilentAutoUpdater
    {
        private const string WindowsTaskName = "MepAutoBimRevit_AlwaysOnUpdater";
        private static readonly object _syncLock = new object();
        private static bool _started = false;
        private static bool _checkRunning = false;
        private static string _stagedVersion = "";
        private static string _currentRevitYear = "";
        private static Timer _periodicTimer;

        private static string AddinsRootDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Autodesk", "Revit", "Addins");

        private static string SharedUpdaterDir => Path.Combine(AddinsRootDir, "MepAutoBim_Updater");
        private static string UpdateLogPath => Path.Combine(SharedUpdaterDir, "revit_autoupdate_log.txt");
        private static string AppliedMarkerPath => Path.Combine(SharedUpdaterDir, "revit_last_auto_update.txt");
        private static string ConfigJsonPath => Path.Combine(SharedUpdaterDir, "updater_config.json");

        public static string StagedVersion => _stagedVersion;
        public static string LastAppliedVersionNotice { get; private set; } = "";

        public static bool IsNewerVersion(string currentVer, string remoteVer)
        {
            Version cur = NormalizeVersion(currentVer);
            Version rem = NormalizeVersion(remoteVer);
            return rem > cur;
        }

        private static Version NormalizeVersion(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return new Version(0, 0, 0, 0);
            string s = v.Trim().TrimStart('v', 'V');
            string[] raw = s.Split('.');
            int[] p = new int[4];
            for (int i = 0; i < Math.Min(4, raw.Length); i++)
            {
                Match m = Regex.Match(raw[i], @"\d+");
                if (m.Success) int.TryParse(m.Value, out p[i]);
            }
            return new Version(p[0], p[1], p[2], p[3]);
        }

        private static void WriteLog(string msg)
        {
            try
            {
                Directory.CreateDirectory(SharedUpdaterDir);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}";
                File.AppendAllText(UpdateLogPath, line, Encoding.UTF8);
            }
            catch { }
        }

        public static void Start(string revitYearNumber)
        {
            lock (_syncLock)
            {
                if (_started) return;
                _started = true;
                _currentRevitYear = ExtractYearDigits(revitYearNumber);
            }

            ConsumeAppliedMarkerIfAny();

            if (string.IsNullOrWhiteSpace(LicenseConfig.UpdateManifestUrl))
            {
                WriteLog("Silent auto-updater skipped: UpdateManifestUrl is empty.");
                return;
            }

            Task.Run(() => EnsureWindowsBackgroundAgentInstalled());

            _periodicTimer = new Timer(
                _ => { var ignored = RunSilentBackgroundUpdateCycleAsync(); },
                null,
                TimeSpan.FromSeconds(3),
                TimeSpan.FromMinutes(5));
        }

        public static void Stop()
        {
            try
            {
                _periodicTimer?.Dispose();
                _periodicTimer = null;
            }
            catch { }
        }

        public static void EnsureWindowsBackgroundAgentInstalled()
        {
            try
            {
                string dir = SharedUpdaterDir;
                Directory.CreateDirectory(dir);

                string cfgJson =
                    "{\r\n" +
                    $"  \"manifestUrl\": \"{JsonEsc(LicenseConfig.UpdateManifestUrl)}\",\r\n" +
                    $"  \"installedVersion\": \"{JsonEsc(LicenseConfig.CurrentVersion)}\",\r\n" +
                    $"  \"addinsRoot\": \"{JsonEsc(AddinsRootDir)}\"\r\n" +
                    "}\r\n";
                File.WriteAllText(ConfigJsonPath, cfgJson, new UTF8Encoding(false));

                string agentPs1 = Path.Combine(dir, "MepRevitAutoUpdateAgent.ps1");
                string vbsPath = Path.Combine(dir, "RunAgentHidden.vbs");
                string regPs1 = Path.Combine(dir, "RegisterAgentTask.ps1");

                File.WriteAllText(agentPs1, GetEmbeddedAgentScript(), new UTF8Encoding(false));

                string vbsBody =
                    "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
                    "sh.Run \"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"\"" + agentPs1 + "\"\"\", 0, False\r\n";
                File.WriteAllText(vbsPath, vbsBody, Encoding.ASCII);

                string regScript =
                    "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                    $"$tn = '{WindowsTaskName}'\r\n" +
                    $"$vbs = '{vbsPath.Replace("'", "''")}'\r\n" +
                    "try {\r\n" +
                    "  $act = New-ScheduledTaskAction -Execute 'wscript.exe' -Argument \"//B //Nologo `\"$vbs`\"\"\r\n" +
                    "  $t1 = New-ScheduledTaskTrigger -AtLogOn\r\n" +
                    "  $t2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration (New-TimeSpan -Days 3650)\r\n" +
                    "  $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 4)\r\n" +
                    "  Register-ScheduledTask -TaskName $tn -Action $act -Trigger @($t1,$t2) -Settings $set -Force | Out-Null\r\n" +
                    "} catch {\r\n" +
                    "  & schtasks.exe /Create /F /SC MINUTE /MO 5 /TN $tn /TR \"wscript.exe //B //Nologo `\"$vbs`\"\" | Out-Null\r\n" +
                    "}\r\n";
                File.WriteAllText(regPs1, regScript, new UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{regPs1}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process proc = Process.Start(psi))
                {
                    proc?.WaitForExit(8000);
                }
            }
            catch (Exception ex)
            {
                WriteLog("Background agent setup warning: " + ex.Message);
            }
        }

        private static void ConsumeAppliedMarkerIfAny()
        {
            try
            {
                if (!File.Exists(AppliedMarkerPath)) return;
                string ver = (File.ReadAllText(AppliedMarkerPath, Encoding.UTF8) ?? "").Trim();
                File.Delete(AppliedMarkerPath);
                if (!string.IsNullOrEmpty(ver))
                {
                    LastAppliedVersionNotice = $"✅ MEP AUTO BIM was automatically updated to v{LicenseConfig.CurrentVersion}";
                    WriteLog($"Confirmed silent update active: v{ver} (Running v{LicenseConfig.CurrentVersion}).");
                }
            }
            catch { }
        }

        public static async Task<bool> RunSilentBackgroundUpdateCycleAsync()
        {
            lock (_syncLock)
            {
                if (_checkRunning) return false;
                _checkRunning = true;
            }

            try
            {
                var res = await FetchManifestAsync().ConfigureAwait(false);
                if (!res.Ok || res.Manifest == null)
                {
                    WriteLog($"Silent check skipped/offline: {res.Error}");
                    return false;
                }

                RevitRemoteUpdateManifest m = res.Manifest;
                if (!IsNewerVersion(LicenseConfig.CurrentVersion, m.Version))
                {
                    WriteLog($"Up to date (Installed v{LicenseConfig.CurrentVersion}, Remote v{m.Version}).");
                    return false;
                }

                if (string.Equals(_stagedVersion, m.Version, StringComparison.OrdinalIgnoreCase))
                    return true;

                var installedTargets = DiscoverInstalledAddinFolders();
                if (installedTargets.Count == 0)
                {
                    WriteLog("Could not find any installed MepAutoBim Addins folder.");
                    return false;
                }

                string safeVer = Regex.Replace(m.Version ?? "latest", @"[^0-9A-Za-z._\-]", "");
                string stageRoot = Path.Combine(SharedUpdaterDir, "Stage", safeVer);
                Directory.CreateDirectory(stageRoot);

                var copyJobs = new List<(string SrcDir, string DstDir)>();

                foreach (var kv in installedTargets)
                {
                    string yr = kv.Key;
                    string dstDir = kv.Value;

                    if (!m.YearZipUrls.TryGetValue(yr, out string zipUrl) || string.IsNullOrWhiteSpace(zipUrl))
                    {
                        WriteLog($"No hot-update ZIP URL in version.json for Revit {yr}.");
                        continue;
                    }

                    string yrStage = Path.Combine(stageRoot, "Revit" + yr);
                    string revitDll = Path.Combine(yrStage, "MepAutoBim.Revit.dll");
                    string coreDll = Path.Combine(yrStage, "MepAutoBim.Core.dll");
                    bool alreadyValid = IsValidPeBinary(revitDll, 20480) && IsValidPeBinary(coreDll, 8192);

                    if (!alreadyValid)
                    {
                        if (Directory.Exists(yrStage)) { try { Directory.Delete(yrStage, true); } catch { } }
                        Directory.CreateDirectory(yrStage);
                        string zipLocal = Path.Combine(stageRoot, $"HotUpdate_{yr}.zip");
                        alreadyValid = await DownloadExtractAndValidateZipAsync(zipUrl, zipLocal, yrStage).ConfigureAwait(false);
                    }

                    if (alreadyValid) copyJobs.Add((yrStage, dstDir));
                    else WriteLog($"Download/validation failed for Revit {yr} ({zipUrl}).");
                }

                if (copyJobs.Count == 0) return false;

                if (LaunchHiddenSwapWatcher(m.Version, stageRoot, copyJobs))
                {
                    _stagedVersion = m.Version;
                    WriteLog($"Silent update v{m.Version} staged for {copyJobs.Count} Revit version(s) and armed for auto-apply on Revit close.");
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                WriteLog($"Silent update error: {ex.Message}");
                return false;
            }
            finally
            {
                lock (_syncLock) { _checkRunning = false; }
            }
        }

        private static Dictionary<string, string> DiscoverInstalledAddinFolders()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string dllPath = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(dllPath))
                {
                    string curDir = Path.GetDirectoryName(dllPath);
                    string yr = _currentRevitYear;
                    if (string.IsNullOrEmpty(yr))
                    {
                        var m = Regex.Match(curDir ?? "", @"\\Addins\\(20\d{2})\\", RegexOptions.IgnoreCase);
                        if (m.Success) yr = m.Groups[1].Value;
                    }
                    if (!string.IsNullOrEmpty(yr) && !string.IsNullOrEmpty(curDir) && Directory.Exists(curDir))
                        map[yr] = curDir;
                }
            }
            catch { }

            string[] supportedYears = { "2020", "2021", "2022", "2023", "2024", "2025", "2026", "2027" };
            foreach (string yr in supportedYears)
            {
                if (map.ContainsKey(yr)) continue;
                string folder = Path.Combine(AddinsRootDir, yr, "MepAutoBim");
                if (Directory.Exists(folder))
                    map[yr] = folder;
            }

            return map;
        }

        private static async Task<bool> DownloadExtractAndValidateZipAsync(string zipUrl, string localZipPath, string extractDir)
        {
            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string sep = zipUrl.Contains("?") ? "&" : "?";
                string freshUrl = $"{zipUrl}{sep}t={DateTime.UtcNow.Ticks}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepAutoBimRevit/{LicenseConfig.CurrentVersion}");
                    using (HttpResponseMessage resp = await client.GetAsync(freshUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return false;
                        using (Stream remote = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (FileStream fs = new FileStream(localZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            await remote.CopyToAsync(fs).ConfigureAwait(false);
                        }
                    }
                }

                if (!File.Exists(localZipPath) || new FileInfo(localZipPath).Length < 20480)
                    return false;

                ZipFile.ExtractToDirectory(localZipPath, extractDir);
                try { File.Delete(localZipPath); } catch { }

                string revitDll = Path.Combine(extractDir, "MepAutoBim.Revit.dll");
                string coreDll = Path.Combine(extractDir, "MepAutoBim.Core.dll");
                return IsValidPeBinary(revitDll, 20480) && IsValidPeBinary(coreDll, 8192);
            }
            catch (Exception ex)
            {
                WriteLog($"HotUpdate ZIP error: {ex.Message}");
                return false;
            }
        }

        private static bool IsValidPeBinary(string path, long minBytes)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < minBytes) return false;
                byte[] hdr = new byte[2];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Read(hdr, 0, 2) != 2) return false;
                }
                return hdr[0] == 0x4D && hdr[1] == 0x5A;
            }
            catch { return false; }
        }

        private static bool LaunchHiddenSwapWatcher(
            string targetVersion,
            string stageRoot,
            List<(string SrcDir, string DstDir)> copyJobs)
        {
            try
            {
                Directory.CreateDirectory(SharedUpdaterDir);
                int curPid = Process.GetCurrentProcess().Id;
                string scriptPath = Path.Combine(SharedUpdaterDir, "apply_revit_silent_update.ps1");

                string PsEsc(string p) => (p ?? "").Replace("'", "''");

                var sb = new StringBuilder();
                sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
                sb.AppendLine($"$revitPid = {curPid}");
                sb.AppendLine($"$logFile = '{PsEsc(UpdateLogPath)}'");
                sb.AppendLine($"$markerFile = '{PsEsc(AppliedMarkerPath)}'");
                sb.AppendLine($"$cfgFile = '{PsEsc(ConfigJsonPath)}'");
                sb.AppendLine($"$stageRoot = '{PsEsc(stageRoot)}'");
                sb.AppendLine("function Log($m) { Add-Content -Path $logFile -Value \"[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [SWAP] $m\" -Encoding UTF8 }");
                sb.AppendLine("try { Wait-Process -Id $revitPid -ErrorAction SilentlyContinue } catch {}");
                sb.AppendLine("Start-Sleep -Milliseconds 1500");
                sb.AppendLine("$allOk = $true");

                foreach (var job in copyJobs)
                {
                    sb.AppendLine($"$srcDir = '{PsEsc(job.SrcDir)}'");
                    sb.AppendLine($"$dstDir = '{PsEsc(job.DstDir)}'");
                    sb.AppendLine("if (Test-Path $srcDir) {");
                    sb.AppendLine("  if (-not (Test-Path $dstDir)) { New-Item -ItemType Directory -Force -Path $dstDir | Out-Null }");
                    sb.AppendLine("  $dlls = Get-ChildItem -LiteralPath $srcDir -Filter '*.dll'");
                    sb.AppendLine("  foreach ($f in $dlls) {");
                    sb.AppendLine("    $dstFile = Join-Path $dstDir $f.Name");
                    sb.AppendLine("    $copied = $false");
                    sb.AppendLine("    for ($i = 0; $i -lt 25; $i++) {");
                    sb.AppendLine("      try { Copy-Item -LiteralPath $f.FullName -Destination $dstFile -Force -ErrorAction Stop; $copied = $true; break }");
                    sb.AppendLine("      catch { Start-Sleep -Milliseconds 1200 }");
                    sb.AppendLine("    }");
                    sb.AppendLine("    if ($copied) { Log \"Updated: $dstFile\" } else { $allOk = $false; Log \"Locked/Failed: $dstFile\" }");
                    sb.AppendLine("  }");
                    sb.AppendLine("}");
                }

                sb.AppendLine("if ($allOk) {");
                sb.AppendLine($"  if (Test-Path $cfgFile) {{ try {{ $c = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json; $c.installedVersion = '{PsEsc(targetVersion)}'; ($c | ConvertTo-Json -Depth 3) | Set-Content $cfgFile -Encoding UTF8 }} catch {{}} }}");
                sb.AppendLine($"  Set-Content -Path $markerFile -Value '{PsEsc(targetVersion)}' -Encoding UTF8");
                sb.AppendLine("  Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue");
                sb.AppendLine($"  Log 'Revit silent update v{PsEsc(targetVersion)} applied cleanly.'");
                sb.AppendLine("}");

                File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                WriteLog($"Failed to launch hidden swap watcher: {ex.Message}");
                return false;
            }
        }

        public static async Task<(bool Ok, RevitRemoteUpdateManifest Manifest, string Error)> FetchManifestAsync()
        {
            string url = (LicenseConfig.UpdateManifestUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(url))
                return (false, null, "Update manifest URL is not configured in LicenseConfig.cs.");

            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string sep = url.Contains("?") ? "&" : "?";
                string freshUrl = $"{url}{sep}t={DateTime.UtcNow.Ticks}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepAutoBimRevit/{LicenseConfig.CurrentVersion}");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");

                    HttpResponseMessage resp = await client.GetAsync(freshUrl).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return (false, null, $"Server returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var m = new RevitRemoteUpdateManifest
                    {
                        Version = ExtractJsonString(json, "version"),
                        ReleaseDate = ExtractJsonString(json, "releaseDate"),
                        Notes = ExtractJsonString(json, "notes"),
                        InstallerUrl = ExtractJsonString(json, "installerUrl")
                    };

                    string[] years = { "2020", "2021", "2022", "2023", "2024", "2025", "2026", "2027" };
                    foreach (string yr in years)
                    {
                        string u = ExtractJsonString(json, "zip" + yr + "Url");
                        if (!string.IsNullOrWhiteSpace(u))
                            m.YearZipUrls[yr] = u;
                    }

                    if (string.IsNullOrWhiteSpace(m.Version))
                        return (false, null, "Invalid version.json manifest format.");

                    return (true, m, "");
                }
            }
            catch (Exception ex)
            {
                return (false, null, $"Could not reach update server: {ex.Message}");
            }
        }

        private static string ExtractYearDigits(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var m = Regex.Match(raw, @"(20\d{2})");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            return m.Groups[1].Value
                .Replace("\\n", "\n")
                .Replace("\\r", "")
                .Replace("\\t", "\t")
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\");
        }

        private static string JsonEsc(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");

        private static string GetEmbeddedAgentScript()
        {
            return @"# MEP AUTO BIM (Revit) — Always-On Silent Windows Auto-Updater Agent (Runs every 5 min even when Revit is CLOSED)
$ErrorActionPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

$agentDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$cfgPath    = Join-Path $agentDir 'updater_config.json'
$logPath    = Join-Path $agentDir 'revit_autoupdate_log.txt'
$markerPath = Join-Path $agentDir 'revit_last_auto_update.txt'

function Write-Log([string]$msg) {
    try {
        Add-Content -LiteralPath $logPath -Value ""[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [AGENT] $msg"" -Encoding UTF8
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
    $freshUrl = ""$manifestUrl${sep}t=$([DateTime]::UtcNow.Ticks)""

    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add('User-Agent', ""MepAutoBimRevit-Agent/$installedVer"")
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
    $stageRoot = Join-Path $agentDir (""Stage\"" + $safeVer)
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null

    $years = @('2020', '2021', '2022', '2023', '2024', '2025', '2026', '2027')
    $copyJobs = @()

    foreach ($yr in $years) {
        $dstDir = Join-Path (Join-Path $addinsRoot $yr) 'MepAutoBim'
        if (-not (Test-Path -LiteralPath $dstDir)) { continue }

        $propName = ""zip${yr}Url""
        $zipUrl = $remote.$propName
        if ([string]::IsNullOrWhiteSpace($zipUrl)) { continue }

        $yrStage = Join-Path $stageRoot (""Revit"" + $yr)
        $revitDll = Join-Path $yrStage 'MepAutoBim.Revit.dll'
        $coreDll  = Join-Path $yrStage 'MepAutoBim.Core.dll'

        if (-not ((Test-ValidPeDll $revitDll 20480) -and (Test-ValidPeDll $coreDll 8192))) {
            if (Test-Path -LiteralPath $yrStage) { Remove-Item -LiteralPath $yrStage -Recurse -Force -ErrorAction SilentlyContinue }
            New-Item -ItemType Directory -Force -Path $yrStage | Out-Null
            $zipLocal = Join-Path $stageRoot (""HotUpdate_${yr}.zip"")

            $dSep = if ($zipUrl.Contains('?')) { '&' } else { '?' }
            $dlUrl = ""$zipUrl${dSep}t=$([DateTime]::UtcNow.Ticks)""
            $dwc = New-Object System.Net.WebClient
            $dwc.Headers.Add('User-Agent', ""MepAutoBimRevit-Agent/$installedVer"")
            $dwc.DownloadFile($dlUrl, $zipLocal)
            $dwc.Dispose()

            [System.IO.Compression.ZipFile]::ExtractToDirectory($zipLocal, $yrStage)
            Remove-Item -LiteralPath $zipLocal -Force -ErrorAction SilentlyContinue
        }

        if ((Test-ValidPeDll $revitDll 20480) -and (Test-ValidPeDll $coreDll 8192)) {
            $copyJobs += ,@($yrStage, $dstDir)
        } else {
            Write-Log ""Validation failed for Revit $yr ($remoteVer).""
        }
    }

    if ($copyJobs.Count -eq 0) { exit 0 }

    $revitProcs = Get-Process -Name 'Revit' -ErrorAction SilentlyContinue
    if ($revitProcs) {
        Write-Log ""v$remoteVer downloaded & verified in Stage — waiting for Revit to close.""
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
            if (-not $copied) { $allOk = $false; Write-Log ""Locked/Failed: $dstFile"" }
        }
    }

    if ($allOk) {
        $cfg.installedVersion = $remoteVer
        ($cfg | ConvertTo-Json -Depth 3) | Set-Content -LiteralPath $cfgPath -Encoding UTF8
        Set-Content -LiteralPath $markerPath -Value $remoteVer -Encoding UTF8
        Remove-Item -LiteralPath (Join-Path $agentDir 'Stage') -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log ""SUCCESS: Updated Revit plugin to v$remoteVer automatically while Revit was closed!""
    }
}
catch {
    Write-Log ""Agent error: $($_.Exception.Message)""
}
finally {
    if ($mutex) {
        try { $mutex.ReleaseMutex() } catch {}
        try { $mutex.Dispose() } catch {}
    }
}
";
        }
    }

    public class RevitSilentUpdateStatusDialog : Window
    {
        private readonly TextBlock _lblVersions;
        private readonly TextBlock _lblStatus;
        private readonly TextBox _txtNotes;
        private readonly Button _btnSync;
        private bool _isBusy;

        public RevitSilentUpdateStatusDialog()
        {
            Title = "MEP AUTO BIM (Revit) — Always-On Silent Auto-Update Status";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = "MEP AUTO BIM — Always-On Silent Auto-Updater (Revit)",
                FontSize = 15.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });

            _lblVersions = new TextBlock
            {
                Text = $"Installed: v{LicenseConfig.CurrentVersion}  |  Windows Agent: Every 5 min (even when Revit is closed)",
                FontSize = 11.4, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 222, 240)),
                Margin = new Thickness(0, 6, 0, 10)
            };
            root.Children.Add(_lblVersions);

            _lblStatus = new TextBlock
            {
                Text = "Checking and syncing silent auto-updater...",
                FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110))
            };
            root.Children.Add(new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 85, 110)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10),
                Child = _lblStatus
            });

            _txtNotes = new TextBox
            {
                Height = 95, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                Foreground = WpfBrushes.White, BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 82, 100)),
                Text = "..."
            };
            root.Children.Add(_txtNotes);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _btnSync = new Button
            {
                Content = "Check & Sync Now", Width = 210, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 150, 105)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            _btnSync.Click += async (s, e) => await RunSyncAsync();

            var btnClose = new Button
            {
                Content = "Close", Width = 80, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnClose.Click += (s, e) => Close();

            btnRow.Children.Add(_btnSync);
            btnRow.Children.Add(btnClose);
            root.Children.Add(btnRow);
            Content = root;

            Loaded += async (s, e) => await RunSyncAsync();
        }

        private async Task RunSyncAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _btnSync.IsEnabled = false;
            _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            _lblStatus.Text = "Checking cloud release & verifying Always-On Windows Agent...";

            var ignoreAgent = Task.Run(() => RevitSilentAutoUpdater.EnsureWindowsBackgroundAgentInstalled());

            var res = await RevitSilentAutoUpdater.FetchManifestAsync();
            if (!res.Ok || res.Manifest == null)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 145, 115));
                _lblStatus.Text = res.Error;
                _txtNotes.Text = "Please check your internet connection.";
                _btnSync.IsEnabled = true;
                _isBusy = false;
                return;
            }

            var m = res.Manifest;
            _lblVersions.Text = $"Installed: v{LicenseConfig.CurrentVersion}   →   Latest on Cloud: v{m.Version} ({m.ReleaseDate})";
            _txtNotes.Text = string.IsNullOrWhiteSpace(m.Notes) ? "Always-On Windows Auto-Updater is active." : m.Notes;

            if (RevitSilentAutoUpdater.IsNewerVersion(LicenseConfig.CurrentVersion, m.Version))
            {
                bool staged = await RevitSilentAutoUpdater.RunSilentBackgroundUpdateCycleAsync();
                if (staged)
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165));
                    _lblStatus.Text = $"✅ v{m.Version} downloaded — will apply automatically when Revit closes (Always-On Windows Agent also checks every 5 min).";
                }
                else
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 185, 95));
                    _lblStatus.Text = $"v{m.Version} is available, but hot-update packages are not attached to this release yet.";
                }
            }
            else
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 210, 255));
                _lblStatus.Text = $"✅ You are up to date (v{LicenseConfig.CurrentVersion}) — Always-On Silent Windows Agent is active every 5 minutes.";
            }

            _btnSync.IsEnabled = true;
            _isBusy = false;
        }
    }
}
