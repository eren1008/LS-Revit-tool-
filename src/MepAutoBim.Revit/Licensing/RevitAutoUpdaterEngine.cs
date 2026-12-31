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
    /// محرك التحديث الصامت التلقائي بالكامل لإضافة Revit (Zero-Click / Zero-Popup / Zero-UAC):
    /// • يعمل تلقائياً في الخلفية بعد 5 ثوانٍ من فتح Revit ثم كل 4 ساعات بدون أي تدخل أو نوافذ مزعجة
    /// • يفحص version.json على GitHub Releases ويحمّل حزمة Hot-Update ZIP لكل إصدار Revit مثبّت (2020-2027)
    /// • يتحقق من سلامة ملفي MepAutoBim.Revit.dll و MepAutoBim.Core.dll (الحجم + ترويسة PE 'MZ')
    /// • يطلق مراقباً خفياً (0% CPU، بدون أي نافذة أو UAC) ينتظر إغلاق Revit.exe ويستبدل الملفات تلقائياً
    /// • عند فتح Revit في المرة التالية يشتغل الإصدار الجديد مباشرةً!
    /// </summary>
    public static class RevitSilentAutoUpdater
    {
        private static readonly object _syncLock = new object();
        private static bool _started = false;
        private static bool _checkRunning = false;
        private static string _stagedVersion = "";
        private static string _currentRevitYear = "";
        private static Timer _periodicTimer;

        private static string LocalDataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepAutoBim");

        private static string UpdateLogPath => Path.Combine(LocalDataDir, "revit_autoupdate_log.txt");
        private static string AppliedMarkerPath => Path.Combine(LocalDataDir, "revit_last_auto_update.txt");

        public static string StagedVersion => _stagedVersion;
        public static string LastAppliedVersionNotice { get; private set; } = "";

        public static bool IsNewerVersion(string currentVer, string remoteVer)
        {
            if (Version.TryParse(CleanVer(currentVer), out Version cur) &&
                Version.TryParse(CleanVer(remoteVer), out Version rem))
            {
                return rem > cur;
            }
            return !string.IsNullOrWhiteSpace(remoteVer) &&
                   !string.Equals(CleanVer(currentVer), CleanVer(remoteVer), StringComparison.OrdinalIgnoreCase);
        }

        private static string CleanVer(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return "0.0.0";
            string s = v.Trim().TrimStart('v', 'V');
            string[] parts = s.Split('.');
            if (parts.Length == 2) s += ".0";
            return s;
        }

        private static void WriteLog(string msg)
        {
            try
            {
                Directory.CreateDirectory(LocalDataDir);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}";
                File.AppendAllText(UpdateLogPath, line, Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// يبدأ التحديث التلقائي الصامت — يُستدعى تلقائياً من RevitPluginApp.OnStartup
        /// </summary>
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

            // أول فحص صامت بعد 5 ثوانٍ من فتح الريفت ثم كل 4 ساعات تلقائياً
            _periodicTimer = new Timer(
                _ => { var ignored = RunSilentBackgroundUpdateCycleAsync(); },
                null,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromHours(4));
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

        private static void ConsumeAppliedMarkerIfAny()
        {
            try
            {
                if (!File.Exists(AppliedMarkerPath)) return;
                string ver = (File.ReadAllText(AppliedMarkerPath, Encoding.UTF8) ?? "").Trim();
                File.Delete(AppliedMarkerPath);
                if (!string.IsNullOrEmpty(ver))
                {
                    LastAppliedVersionNotice = $"✅ تم تحديث MEP AUTO BIM تلقائياً إلى الإصدار v{LicenseConfig.CurrentVersion}";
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

                // تحديد كل مجلدات Revit المثبّت فيها MepAutoBim (بما فيها الإصدار المفتوح حالياً)
                var installedTargets = DiscoverInstalledAddinFolders();
                if (installedTargets.Count == 0)
                {
                    WriteLog("Could not find any installed MepAutoBim Addins folder.");
                    return false;
                }

                string safeVer = Regex.Replace(m.Version ?? "latest", @"[^0-9A-Za-z._\-]", "");
                string stageRoot = Path.Combine(LocalDataDir, "SilentStage", safeVer);
                if (Directory.Exists(stageRoot))
                {
                    try { Directory.Delete(stageRoot, true); } catch { }
                }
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
                    Directory.CreateDirectory(yrStage);
                    string zipLocal = Path.Combine(stageRoot, $"HotUpdate_{yr}.zip");

                    bool ok = await DownloadExtractAndValidateZipAsync(zipUrl, zipLocal, yrStage).ConfigureAwait(false);
                    if (ok)
                    {
                        copyJobs.Add((yrStage, dstDir));
                    }
                    else
                    {
                        WriteLog($"Download/validation failed for Revit {yr} ({zipUrl}).");
                    }
                }

                if (copyJobs.Count == 0)
                {
                    WriteLog($"New version v{m.Version} found, but no valid hot-update package was staged.");
                    return false;
                }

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

            // 1. المجلد الذي تعمل منه الإضافة حالياً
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

            // 2. فحص جميع نسخ Revit المثبّتة في ProgramData\Autodesk\Revit\Addins\<Year>\MepAutoBim
            string addinsRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", "Revit", "Addins");

            string[] supportedYears = { "2020", "2021", "2022", "2023", "2024", "2025", "2026", "2027" };
            foreach (string yr in supportedYears)
            {
                if (map.ContainsKey(yr)) continue;
                string folder = Path.Combine(addinsRoot, yr, "MepAutoBim");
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

                // التحقق الصارم من وجود وسلامة ملفي الـ DLL الأساسيين (ترويسة MZ صالحة)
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
                return hdr[0] == 0x4D && hdr[1] == 0x5A; // 'M' 'Z'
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
                Directory.CreateDirectory(LocalDataDir);
                int curPid = Process.GetCurrentProcess().Id;
                string scriptPath = Path.Combine(LocalDataDir, "apply_revit_silent_update.ps1");

                string PsEsc(string p) => (p ?? "").Replace("'", "''");

                var sb = new StringBuilder();
                sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
                sb.AppendLine($"$revitPid = {curPid}");
                sb.AppendLine($"$logFile = '{PsEsc(UpdateLogPath)}'");
                sb.AppendLine($"$markerFile = '{PsEsc(AppliedMarkerPath)}'");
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

                sb.AppendLine($"if ($allOk) {{ Set-Content -Path $markerFile -Value '{PsEsc(targetVersion)}' -Encoding UTF8; Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue; Log 'Revit silent update v{PsEsc(targetVersion)} applied cleanly.' }}");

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
                return (false, null, "رابط التحديث غير مضبوط بعد في LicenseConfig.cs.");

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
                        return (false, null, $"السيرفر أعاد HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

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
                        return (false, null, "صيغة version.json غير صالحة.");

                    return (true, m, "");
                }
            }
            catch (Exception ex)
            {
                return (false, null, $"تعذر الاتصال بسيرفر التحديث: {ex.Message}");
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
    }

    /// <summary>
    /// نافذة حالة التحديث التلقائي الصامت (تفتح فقط عند طلب المستخدم يدوياً من تبويب About — ولا تظهر أبداً من تلقاء نفسها)
    /// </summary>
    public class RevitSilentUpdateStatusDialog : Window
    {
        private readonly TextBlock _lblVersions;
        private readonly TextBlock _lblStatus;
        private readonly TextBox _txtNotes;
        private readonly Button _btnSync;
        private bool _isBusy;

        public RevitSilentUpdateStatusDialog()
        {
            Title = "MEP AUTO BIM (Revit) — Silent Auto-Update Status";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = "MEP AUTO BIM — Automatic Silent Updater (Revit)",
                FontSize = 15.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });

            _lblVersions = new TextBlock
            {
                Text = $"Installed: v{LicenseConfig.CurrentVersion}  |  Mode: Automatic Background Sync",
                FontSize = 11.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 222, 240)),
                Margin = new Thickness(0, 6, 0, 10)
            };
            root.Children.Add(_lblVersions);

            _lblStatus = new TextBlock
            {
                Text = "جاري فحص ومزامنة التحديث التلقائي في الخلفية...",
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
                Content = "Check & Sync Now (فحص ومزامنة)", Width = 210, Height = 34, Margin = new Thickness(0, 0, 8, 0),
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
            _lblStatus.Text = "جاري فحص السحابة ومزامنة أحدث إصدار تلقائياً...";

            var res = await RevitSilentAutoUpdater.FetchManifestAsync();
            if (!res.Ok || res.Manifest == null)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 145, 115));
                _lblStatus.Text = res.Error;
                _txtNotes.Text = "تأكد من الاتصال بالإنترنت.";
                _btnSync.IsEnabled = true;
                _isBusy = false;
                return;
            }

            var m = res.Manifest;
            _lblVersions.Text = $"Installed: v{LicenseConfig.CurrentVersion}   →   Latest on Cloud: v{m.Version} ({m.ReleaseDate})";
            _txtNotes.Text = string.IsNullOrWhiteSpace(m.Notes) ? "Automatic background update ready." : m.Notes;

            if (RevitSilentAutoUpdater.IsNewerVersion(LicenseConfig.CurrentVersion, m.Version))
            {
                bool staged = await RevitSilentAutoUpdater.RunSilentBackgroundUpdateCycleAsync();
                if (staged)
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165));
                    _lblStatus.Text = $"✅ تم تحميل الإصدار v{m.Version} تلقائياً بالخلفية — سيُطبّق فوراً عند إغلاق Revit بدون أي تثبيت يدوي!";
                }
                else
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 185, 95));
                    _lblStatus.Text = $"يوجد إصدار v{m.Version}، لكن حزم الـ Hot-Update غير متوفرة بعد في هذا الإصدار.";
                }
            }
            else
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 210, 255));
                _lblStatus.Text = $"✅ لديك أحدث إصدار (v{LicenseConfig.CurrentVersion}) — التحديث التلقائي الصامت يعمل بالخلفية.";
            }

            _btnSync.IsEnabled = true;
            _isBusy = false;
        }
    }
}
