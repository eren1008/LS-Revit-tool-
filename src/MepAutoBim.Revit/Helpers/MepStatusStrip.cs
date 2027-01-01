using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace MepAutoBim.Revit.Helpers
{
    /// <summary>
    /// Non-intrusive, out-of-process IDM-style green progress bar overlay with smoothed ETA
    /// and audible completion alert sound (v3.3.1).
    /// - Writes throttled (500ms) status lines: stage|percent|startTicks|isDone to %TEMP%\mep_auto_bim_status.txt
    /// - Never touches Revit's UI thread, never calls DoEvents(), and never affects Revit Transactions
    /// - Swallows all I/O, process, and audio exceptions so generation can never fail
    /// </summary>
    public static class MepStatusStrip
    {
        private static readonly object SyncLock = new object();
        private static readonly string StatusFilePath = Path.Combine(Path.GetTempPath(), "mep_auto_bim_status.txt");
        private static readonly string OverlayScriptPath = Path.Combine(Path.GetTempPath(), "mep_auto_bim_overlay.ps1");

        private static bool _isActive = false;
        private static long _startTicks = 0L;
        private static long _lastWriteUtcTicks = 0L;
        private static int _lastPercent = -1;
        private static string _lastStage = "";

        public static void Start(string initialStage)
        {
            try
            {
                lock (SyncLock)
                {
                    _startTicks = DateTime.UtcNow.Ticks;
                    _lastWriteUtcTicks = 0L;
                    _lastPercent = 0;
                    _lastStage = SanitizeStage(string.IsNullOrWhiteSpace(initialStage) ? "Starting MEP AUTO BIM..." : initialStage);
                    _isActive = true;

                    WriteStatusFileUnlocked(_lastStage, 0, _startTicks, 0);
                    EnsureOverlayScriptWrittenUnlocked();
                    LaunchOverlayProcessUnlocked(_startTicks);
                }
            }
            catch { }
        }

        public static void Report(string stage, int percent)
        {
            try
            {
                lock (SyncLock)
                {
                    if (!_isActive) return;

                    int clamped = percent < 0 ? 0 : (percent > 99 ? 99 : percent);
                    string cleanStage = SanitizeStage(string.IsNullOrWhiteSpace(stage) ? _lastStage : stage);

                    long nowTicks = DateTime.UtcNow.Ticks;
                    bool elapsedEnough = (nowTicks - _lastWriteUtcTicks) >= (500L * TimeSpan.TicksPerMillisecond);
                    bool bigJump = Math.Abs(clamped - _lastPercent) >= 5;
                    bool stageChanged = !string.Equals(cleanStage, _lastStage, StringComparison.Ordinal);

                    if (!elapsedEnough && !bigJump && !stageChanged)
                        return;

                    _lastPercent = clamped;
                    _lastStage = cleanStage;
                    _lastWriteUtcTicks = nowTicks;

                    WriteStatusFileUnlocked(cleanStage, clamped, _startTicks, 0);
                }
            }
            catch { }
        }

        public static void Report(string stage, int current, int total)
        {
            if (total <= 0)
            {
                Report(stage, 0);
                return;
            }
            int pct = (int)Math.Round((Math.Max(0, current) * 99.0) / total);
            Report(stage, pct);
        }

        public static void ReportRange(string stage, int current, int total, int minPct, int maxPct)
        {
            int lo = minPct < 0 ? 0 : (minPct > 99 ? 99 : minPct);
            int hi = maxPct < lo ? lo : (maxPct > 99 ? 99 : maxPct);
            if (total <= 0)
            {
                Report(stage, lo);
                return;
            }
            double ratio = Math.Max(0.0, Math.Min(1.0, (double)current / total));
            int pct = lo + (int)Math.Round(ratio * (hi - lo));
            Report(stage, pct);
        }

        public static void Complete(string finalStage = "Completed!", bool isError = false)
        {
            try
            {
                lock (SyncLock)
                {
                    if (!_isActive) return;

                    string cleanStage = SanitizeStage(string.IsNullOrWhiteSpace(finalStage)
                        ? (isError ? "Operation Stopped" : "Completed!")
                        : finalStage);
                    int finalPct = isError ? Math.Max(0, _lastPercent) : 100;
                    int doneFlag = isError ? -1 : 1;

                    WriteStatusFileUnlocked(cleanStage, finalPct, _startTicks, doneFlag);
                    _isActive = false;
                }
            }
            catch { }
        }

        private static string SanitizeStage(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Working...";
            string s = raw.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > 72 ? (s.Substring(0, 69) + "...") : s;
        }

        private static void WriteStatusFileUnlocked(string stage, int percent, long startTicks, int isDone)
        {
            try
            {
                string line = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1}|{2}|{3}",
                    stage, percent, startTicks, isDone);

                File.WriteAllText(StatusFilePath, line, new UTF8Encoding(false));
            }
            catch { }
        }

        private static void EnsureOverlayScriptWrittenUnlocked()
        {
            try
            {
                File.WriteAllText(OverlayScriptPath, OverlayPowerShellScript, new UTF8Encoding(true));
            }
            catch { }
        }

        private static void LaunchOverlayProcessUnlocked(long runTicks)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = string.Format(
                        CultureInfo.InvariantCulture,
                        "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" -StatusPath \"{1}\" -RunTicks \"{2}\"",
                        OverlayScriptPath,
                        StatusFilePath,
                        runTicks),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            catch { }
        }

        private const string OverlayPowerShellScript = @"param(
    [string]$StatusPath,
    [string]$RunTicks
)

$ErrorActionPreference = 'SilentlyContinue'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$csCode = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

public class MepIdmOverlayForm : Form
{
    public string StageText = ""Starting..."";
    public string EtaText = ""Calculating..."";
    public int Percent = 0;
    public bool IsError = false;
    public bool IsCompleted = false;

    public MepIdmOverlayForm()
    {
        this.FormBorderStyle = FormBorderStyle.None;
        this.StartPosition = FormStartPosition.Manual;
        this.TopMost = true;
        this.ShowInTaskbar = false;
        this.DoubleBuffered = true;
        this.Size = new Size(412, 68);
        this.BackColor = Color.FromArgb(22, 27, 34);
    }

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW (hide from Alt+Tab)
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle full = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
        using (SolidBrush bg = new SolidBrush(Color.FromArgb(22, 27, 34)))
            g.FillRectangle(bg, full);

        Color borderColor = IsError
            ? Color.FromArgb(220, 68, 68)
            : (IsCompleted ? Color.FromArgb(34, 197, 94) : Color.FromArgb(56, 68, 84));
        using (Pen bp = new Pen(borderColor, 1.5f))
            g.DrawRectangle(bp, 0, 0, this.Width - 1, this.Height - 1);

        // Top accent strip
        Color accent = IsError ? Color.FromArgb(239, 68, 68) : Color.FromArgb(34, 197, 94);
        using (SolidBrush ab = new SolidBrush(accent))
            g.FillRectangle(ab, 1, 1, this.Width - 2, 2);

        // Top Row: Stage (Left) + Smoothed ETA (Right)
        Rectangle stageRect = new Rectangle(12, 9, this.Width - 144, 19);
        Rectangle etaRect = new Rectangle(this.Width - 130, 10, 118, 18);

        using (Font stageFont = new Font(""Segoe UI"", 8.8f, FontStyle.Bold))
        using (SolidBrush stageBrush = new SolidBrush(Color.FromArgb(240, 246, 252)))
        using (StringFormat sfLeft = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(StageText ?? ""Working..."", stageFont, stageBrush, stageRect, sfLeft);

        Color etaCol = IsCompleted ? Color.FromArgb(74, 222, 128) : (IsError ? Color.FromArgb(248, 113, 113) : Color.FromArgb(148, 163, 184));
        using (Font etaFont = new Font(""Segoe UI"", 8.4f, IsCompleted ? FontStyle.Bold : FontStyle.Regular))
        using (SolidBrush etaBrush = new SolidBrush(etaCol))
        using (StringFormat sfRight = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(EtaText ?? """", etaFont, etaBrush, etaRect, sfRight);

        // Bottom Row: Custom-Painted IDM-Style Vibrant Green Progress Bar
        Rectangle trackRect = new Rectangle(12, 34, this.Width - 24, 22);
        using (SolidBrush trackBg = new SolidBrush(Color.FromArgb(13, 17, 23)))
            g.FillRectangle(trackBg, trackRect);

        int pct = Math.Max(0, Math.Min(100, Percent));
        int fillW = (int)Math.Round((trackRect.Width - 2) * (pct / 100.0));
        if (fillW > 0)
        {
            Rectangle fillRect = new Rectangle(trackRect.X + 1, trackRect.Y + 1, fillW, trackRect.Height - 2);
            Color cTop = IsError ? Color.FromArgb(248, 113, 113) : Color.FromArgb(74, 222, 128);
            Color cMid = IsError ? Color.FromArgb(220, 38, 38) : Color.FromArgb(34, 197, 94);
            Color cBot = IsError ? Color.FromArgb(153, 27, 27) : Color.FromArgb(21, 128, 61);

            using (LinearGradientBrush lgb = new LinearGradientBrush(fillRect, cTop, cBot, LinearGradientMode.Vertical))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new Color[] { cTop, cMid, cBot };
                cb.Positions = new float[] { 0.0f, 0.52f, 1.0f };
                lgb.InterpolationColors = cb;
                g.FillRectangle(lgb, fillRect);
            }

            // Glossy top shine + subtle IDM-style vertical block segments every 10px
            Rectangle glossRect = new Rectangle(fillRect.X, fillRect.Y, fillRect.Width, Math.Max(2, fillRect.Height / 2));
            using (SolidBrush gb = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
                g.FillRectangle(gb, glossRect);

            using (Pen segPen = new Pen(Color.FromArgb(55, 10, 40, 20), 1f))
            {
                for (int sx = fillRect.X + 10; sx < fillRect.Right; sx += 10)
                    g.DrawLine(segPen, sx, fillRect.Y, sx, fillRect.Bottom);
            }
        }

        using (Pen trackBorder = new Pen(Color.FromArgb(48, 54, 61), 1f))
            g.DrawRectangle(trackBorder, trackRect);

        // Bold Centered Percentage Text with crisp shadow
        string pctLabel = pct.ToString() + ""%"";
        using (Font pctFont = new Font(""Segoe UI"", 9.2f, FontStyle.Bold))
        using (StringFormat sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            Rectangle shadowRect = new Rectangle(trackRect.X + 1, trackRect.Y + 1, trackRect.Width, trackRect.Height);
            using (SolidBrush shBrush = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
                g.DrawString(pctLabel, pctFont, shBrush, shadowRect, sfCenter);
            using (SolidBrush txBrush = new SolidBrush(Color.White))
                g.DrawString(pctLabel, pctFont, txBrush, trackRect, sfCenter);
        }
    }
}
'@

try {
    Add-Type -TypeDefinition $csCode -ReferencedAssemblies System.Windows.Forms, System.Drawing -ErrorAction Stop
} catch {
    exit 0
}

function Play-CompletionChime {
    param([bool]$IsError)
    try {
        if ($IsError) {
            [System.Media.SystemSounds]::Hand.Play()
            return
        }
        $wavCandidates = @(
            'C:\Windows\Media\tada.wav',
            'C:\Windows\Media\Ring06.wav',
            'C:\Windows\Media\chimes.wav',
            'C:\Windows\Media\notify.wav'
        )
        foreach ($wav in $wavCandidates) {
            if (Test-Path $wav) {
                $sp = New-Object System.Media.SoundPlayer $wav
                $sp.Play()
                return
            }
        }
        [System.Media.SystemSounds]::Exclamation.Play()
        [console]::Beep(880, 140)
        [console]::Beep(1175, 140)
        [console]::Beep(1568, 280)
    } catch {
        try { [console]::Beep(1046, 220) } catch { }
    }
}

$form = New-Object MepIdmOverlayForm
$wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$form.Location = New-Object System.Drawing.Point(($wa.Right - $form.Width - 16), ($wa.Bottom - $form.Height - 14))

$script:smoothedRemSec = -1.0
$script:finishing = $false
$script:finishUtc = [DateTime]::MaxValue
$script:lastFileWriteUtc = [DateTime]::UtcNow

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 250

$timer.Add_Tick({
    try {
        $nowUtc = [DateTime]::UtcNow

        if ($script:finishing) {
            if ($nowUtc -ge $script:finishUtc) {
                $timer.Stop()
                $form.Close()
            }
            return
        }

        # Safety exit if Revit closed or status file stalled for > 10 minutes
        $revitProcs = Get-Process -Name 'Revit' -ErrorAction SilentlyContinue
        if (-not $revitProcs -or ($nowUtc - $script:lastFileWriteUtc).TotalMinutes -gt 10) {
            $timer.Stop()
            $form.Close()
            return
        }

        if (-not (Test-Path $StatusPath)) { return }

        $fi = Get-Item $StatusPath -ErrorAction SilentlyContinue
        if ($fi) { $script:lastFileWriteUtc = $fi.LastWriteTimeUtc }

        $raw = [System.IO.File]::ReadAllText($StatusPath, [System.Text.Encoding]::UTF8)
        if ([string]::IsNullOrWhiteSpace($raw)) { return }

        $parts = $raw.Trim().Split('|')
        if ($parts.Length -lt 4) { return }

        $stage = $parts[0]
        $pct = 0
        [void][int]::TryParse($parts[1], [ref]$pct)
        $fileTicksStr = $parts[2].Trim()
        $doneFlag = 0
        [void][int]::TryParse($parts[3], [ref]$doneFlag)

        # If a newer Revit run started, close this old overlay immediately
        if ($RunTicks -and $fileTicksStr -and ($fileTicksStr -ne $RunTicks)) {
            $timer.Stop()
            $form.Close()
            return
        }

        $form.StageText = $stage

        if ($doneFlag -eq 1) {
            $form.Percent = 100
            $form.IsCompleted = $true
            $form.IsError = $false
            $form.EtaText = 'Done!'
            $form.Refresh()
            Play-CompletionChime -IsError:$false
            $script:finishing = $true
            $script:finishUtc = $nowUtc.AddMilliseconds(2800)
            return
        }

        if ($doneFlag -eq -1) {
            $form.Percent = $pct
            $form.IsError = $true
            $form.IsCompleted = $false
            $form.EtaText = 'Stopped'
            $form.Refresh()
            Play-CompletionChime -IsError:$true
            $script:finishing = $true
            $script:finishUtc = $nowUtc.AddMilliseconds(2000)
            return
        }

        $form.Percent = $pct

        # Compute smoothed ETA (EMA) when percent >= 3%
        $startTicksVal = [long]0
        if ([long]::TryParse($fileTicksStr, [ref]$startTicksVal) -and $pct -ge 3) {
            $elapsedSec = ($nowUtc.Ticks - $startTicksVal) / 10000000.0
            if ($elapsedSec -gt 0.4) {
                $estTotalSec = $elapsedSec * (100.0 / $pct)
                $rawRem = [Math]::Max(0.0, $estTotalSec - $elapsedSec)
                if ($script:smoothedRemSec -lt 0) {
                    $script:smoothedRemSec = $rawRem
                } else {
                    $script:smoothedRemSec = ($script:smoothedRemSec * 0.72) + ($rawRem * 0.28)
                }
                $remSpan = [TimeSpan]::FromSeconds([Math]::Ceiling($script:smoothedRemSec))
                if ($remSpan.TotalHours -ge 1) {
                    $form.EtaText = ('Remaining: {0:00}:{1:00}:{2:00}' -f [int]$remSpan.TotalHours, $remSpan.Minutes, $remSpan.Seconds)
                } else {
                    $form.EtaText = ('Remaining: {0:00}:{1:00}' -f $remSpan.Minutes, $remSpan.Seconds)
                }
            }
        } else {
            $form.EtaText = 'Calculating...'
        }

        $form.Invalidate()
    } catch { }
})

$timer.Start()
[void][System.Windows.Forms.Application]::Run($form)
";
    }
}
