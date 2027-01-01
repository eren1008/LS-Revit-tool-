using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;

namespace MepAutoBim.Revit.Engines
{
    public class FullProjectFireOptions
    {
        public bool AutoDetectRiserLocation { get; set; } = true; // true = Auto-align shaft across all floors | false = Client picks point
        public FireHazardClass HazardClass { get; set; } = FireHazardClass.OrdinaryHazard;
        public double FeedMainDnMm { get; set; } = 150.0;
        public double SubMainSpacingM { get; set; } = 20.0;
        public double SubMainDnMm { get; set; } = 80.0;
        public double MaxBranchDnMm { get; set; } = 50.0;
        public double OverrideSprinklerCeilingLevelM { get; set; } = 2.80;
        public double OverrideMainPipeLevelM { get; set; } = 3.50;
        public bool GenerateCorridorFhc { get; set; } = true;
        public double FhcBranchDnMm { get; set; } = 50.0;
        public bool GenerateExtinguishers { get; set; } = true;
        public bool GenerateCleanAgentRooms { get; set; } = true;
        public bool Co2DeepSeated50Pct { get; set; } = false;
        public bool ExportHtmlReport { get; set; } = true;
    }

    public class FullProjectFireReport
    {
        public string RunTag { get; set; } = "";
        public int FloorsProcessed { get; set; }
        public int SprinklerRoomsCount { get; set; }
        public int CleanAgentRoomsCount { get; set; }
        public int UnprotectedRoomsCount { get; set; }
        public string RiserModeLabel { get; set; } = "";
        public FireNetwork3DReport WaterFireReport { get; set; }
        public CleanAgent3DReport CleanAgentReport { get; set; }
        public string ExportedReportPath { get; set; } = "";
        public List<MepRoomModel> RoomSchedule { get; } = new List<MepRoomModel>();
    }

    /// <summary>
    /// Full-Building Multi-Floor Fire Protection Coordinator (v3.1.0):
    /// • Reads all rooms across all floors with per-room protection (Sprinklers / CO2 / FM-200 / Novec 1230 / None)
    /// • Rooms set to None receive NO sprinklers and stay blank in the protection column
    /// • Auto-detects optimal aligned vertical 6" Riser shaft across all floors (or uses client-picked point)
    /// • Auto-discovers Corridors on every floor for FHC (30m, 5cm proud) & Fire Extinguishers (22m + rooms > 22m)
    /// • Runs Clean Agent 3D systems for any rooms assigned to CO2 / FM-200 / Novec 1230!
    /// </summary>
    public static class AutoFullProjectFireEngine
    {
        public static XYZ ComputeOptimalBuildingRiserPointFeet(
            IList<MepFloorPlanItem> selectedFloors, ArchScanResult scan)
        {
            if (scan == null || scan.Rooms == null || scan.Rooms.Count == 0)
                return XYZ.Zero;

            var selIds = new HashSet<long>(selectedFloors.Select(f0 => f0.LevelElementId));
            var allRooms = scan.Rooms.Where(r0 => selIds.Contains(r0.LevelElementId) && r0.OuterBoundary != null && r0.OuterBoundary.IsValid).ToList();
            if (allRooms.Count == 0) return XYZ.Zero;

            // Prefer corridor/stair intersection aligned across multiple floors!
            var stairs = scan.Stairs?.Where(s0 => s0.Footprint != null && s0.Footprint.IsValid).ToList() ?? new List<MepStairModel>();
            if (stairs.Count > 0)
            {
                var st = stairs[0];
                return new XYZ(RevitUnitHelper.MmToFeet(st.CenterMm.X + 450.0), RevitUnitHelper.MmToFeet(st.CenterMm.Y), 0.0);
            }

            var corridors = allRooms.Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby).ToList();
            if (corridors.Count > 0)
            {
                var cor = corridors[0];
                cor.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                var ctr = EngineeringCodeCore.ComputeTrueInteriorCenter(cor.OuterBoundary);
                MepPt2D edgePt = (x2 - x1) >= (y2 - y1)
                    ? new MepPt2D(x1 + Math.Min(1200.0, (x2 - x1) * 0.15), ctr.Y)
                    : new MepPt2D(ctr.X, y1 + Math.Min(1200.0, (y2 - y1) * 0.15));
                MepPt2D safe = EngineeringCodeCore.FindSafeInteriorPointInPolygon(cor.OuterBoundary, edgePt, 300.0);
                return new XYZ(RevitUnitHelper.MmToFeet(safe.X), RevitUnitHelper.MmToFeet(safe.Y), 0.0);
            }

            double avgX = allRooms.Average(r0 => r0.OuterBoundary.GetCentroid().X);
            double avgY = allRooms.Average(r0 => r0.OuterBoundary.GetCentroid().Y);
            return new XYZ(RevitUnitHelper.MmToFeet(avgX), RevitUnitHelper.MmToFeet(avgY), 0.0);
        }

        public static FullProjectFireReport BuildFullBuildingFireProtection(
            Document doc,
            XYZ clientPickedRiserFeet,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsSnapshot,
            ArchScanResult scan,
            FullProjectFireOptions opts,
            DedicatedRunSession fireSession = null)
        {
            if (opts == null) opts = new FullProjectFireOptions();
            var report = new FullProjectFireReport
            {
                RunTag = fireSession != null ? fireSession.RunTag : "FF-FULL",
                FloorsProcessed = selectedFloors?.Count ?? 0
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
                return report;

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            // Sync user room protection overrides (Sprinklers / CO2 / FM200 / Novec1230 / None)
            var ovMap = new Dictionary<long, MepRoomModel>();
            if (editedRoomsSnapshot != null)
            {
                foreach (var er in editedRoomsSnapshot)
                    ovMap[er.SourceElementId] = er;
            }

            var excludedFromSprinklers = new HashSet<long>();
            var selIds = new HashSet<long>(selectedFloors.Select(f0 => f0.LevelElementId));

            foreach (var rm in scan.Rooms.Where(r0 => selIds.Contains(r0.LevelElementId)))
            {
                if (ovMap.TryGetValue(rm.SourceElementId, out MepRoomModel ov))
                {
                    rm.RoomFireProtection = ov.RoomFireProtection;
                    rm.CustomRoomHeightM = ov.CustomRoomHeightM;
                }

                if (rm.RoomFireProtection == RoomFireProtectionKind.Sprinklers)
                {
                    report.SprinklerRoomsCount++;
                }
                else if (rm.RoomFireProtection == RoomFireProtectionKind.None)
                {
                    report.UnprotectedRoomsCount++;
                    excludedFromSprinklers.Add(rm.SourceElementId);
                }
                else
                {
                    report.CleanAgentRoomsCount++;
                    excludedFromSprinklers.Add(rm.SourceElementId);
                }
                report.RoomSchedule.Add(rm);
            }

            // 1) Resolve single aligned vertical 6" Fire Riser across ALL floors (Auto or Client Picked)
            XYZ riserPt = (!opts.AutoDetectRiserLocation && clientPickedRiserFeet != null)
                ? clientPickedRiserFeet
                : ComputeOptimalBuildingRiserPointFeet(selectedFloors, scan);
            report.RiserModeLabel = (!opts.AutoDetectRiserLocation && clientPickedRiserFeet != null)
                ? "Client-Picked Riser"
                : "Auto-Aligned Multi-Floor Riser";

            // 2) Build Water Sprinkler Tree + Corridor FHC (30m) + Extinguishers (22m) across ALL floors on same Riser!
            var waterOpts = new FireNetwork3DOptions
            {
                HazardClass = opts.HazardClass,
                UseThreeLevelTreeDistribution = true,
                FeedMainDnMm = opts.FeedMainDnMm,
                SubMainSpacingM = opts.SubMainSpacingM,
                SubMainDnMm = opts.SubMainDnMm,
                MaxBranchDnMm = opts.MaxBranchDnMm,
                OverrideSprinklerCeilingLevelM = opts.OverrideSprinklerCeilingLevelM,
                OverrideMainPipeLevelM = opts.OverrideMainPipeLevelM,
                GenerateSprinklers = report.SprinklerRoomsCount > 0,
                GenerateFhcNetwork = opts.GenerateCorridorFhc,
                FhcBranchDnMm = opts.FhcBranchDnMm,
                FhcCoverageSpacingM = 30.0,
                GenerateFireExtinguishers = opts.GenerateExtinguishers,
                ExtinguisherMaxTravelM = 22.0,
                PlaceZcvTdvPrvBreeching = false,
                ExcludedCleanAgentRoomIds = excludedFromSprinklers
            };

            MepStatusStrip.Report("Full Fire: Generating Water Sprinklers, FHC & Extinguishers...", 15);
            report.WaterFireReport = AutoFireFighting3DEngine.BuildCompleteNetworkFromRiser(
                doc, riserPt, selectedFloors, scan, waterOpts, fireSession);

            // 3) Build Clean Agent 3D Systems (CO2 / FM-200 / Novec 1230) for any gas-assigned rooms!
            if (opts.GenerateCleanAgentRooms && report.CleanAgentRoomsCount > 0)
            {
                MepStatusStrip.Report("Full Fire: Generating Clean Agent (CO2 / FM-200 / Novec) rooms...", 88);
                var gasOpts = new CleanAgentOptions
                {
                    AmbientTempC = 22.0,
                    Co2DeepSeated50Pct = opts.Co2DeepSeated50Pct,
                    IncludeReserveCylinders = false,
                    AutoOpenHtmlReport = false
                };
                report.CleanAgentReport = AutoCleanAgentSuppressionEngine.BuildCleanAgent3DSystems(
                    doc, selectedFloors, editedRoomsSnapshot, scan, gasOpts, fireSession);
            }

            if (opts.ExportHtmlReport)
                report.ExportedReportPath = ExportFullFireScheduleHtmlReport(report, openInBrowser: true);

            return report;
        }

        public static string ExportFullFireScheduleHtmlReport(FullProjectFireReport rep, bool openInBrowser = true)
        {
            if (rep == null) return "";
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
                desktop = Path.GetTempPath();

            string path = Path.Combine(desktop, $"MEP_AUTO_BIM_FullProject_Fire_Report_{DateTime.Now:yyyyMMdd_HHmmss}.html");
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='en' dir='ltr'><head><meta charset='utf-8'/>");
            sb.AppendLine("<title>MEP AUTO BIM — Full Building Fire Protection Schedule</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',Tahoma,Arial,sans-serif;background:#f8fafc;color:#0f172a;margin:0;padding:24px;}");
            sb.AppendLine(".wrap{max-width:1100px;margin:auto;background:#fff;padding:26px 30px;border-radius:10px;box-shadow:0 4px 18px rgba(0,0,0,.08);}");
            sb.AppendLine("h1{margin:0 0 6px;font-size:21px;color:#991b1b;} .sub{color:#475569;font-size:13px;margin-bottom:16px;}");
            sb.AppendLine(".kpis{display:grid;grid-template-columns:repeat(4,1fr);gap:10px;margin-bottom:18px;}");
            sb.AppendLine(".kpi{background:#fef2f2;border:1px solid #fecaca;border-left:4px solid #dc2626;border-radius:6px;padding:10px;}");
            sb.AppendLine(".kpi b{display:block;font-size:18px;color:#991b1b;} .kpi span{font-size:12px;color:#475569;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:12.5px;}");
            sb.AppendLine("th{background:#7f1d1d;color:#fff;padding:8px;border:1px solid #991b1b;text-align:center;}");
            sb.AppendLine("td{padding:7px;border:1px solid #cbd5e1;text-align:center;} tr:nth-child(even){background:#f8fafc;}");
            sb.AppendLine(".foot{margin-top:20px;padding-top:10px;border-top:1px solid #cbd5e1;font-size:12px;color:#64748b;display:flex;justify-content:space-between;}");
            sb.AppendLine("</style></head><body><div class='wrap'>");
            sb.AppendLine("<h1>Full Building Fire Protection Schedule (Sprinklers, Corridor FHC, Extinguishers & Gas Systems)</h1>");
            sb.AppendLine($"<div class='sub'>MEP AUTO BIM v{LicenseConfig.CurrentVersion} | {LicenseConfig.PreparedByCredit} | Run: {Esc(rep.RunTag)} | Riser: {Esc(rep.RiserModeLabel)} | {DateTime.Now:yyyy-MM-dd HH:mm}</div>");

            int spkCnt = rep.WaterFireReport?.SprinklersPlaced ?? 0;
            int fhcCnt = rep.WaterFireReport?.FhcPlaced ?? 0;
            int extCnt = rep.WaterFireReport?.ExtinguishersPlaced ?? 0;
            int cylCnt = rep.CleanAgentReport?.CylindersPlaced ?? 0;

            sb.AppendLine("<div class='kpis'>");
            sb.AppendLine($"<div class='kpi'><b>{spkCnt}</b><span>Sprinklers ({rep.SprinklerRoomsCount} rooms)</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{fhcCnt}</b><span>Corridor Fire Hose Cabinets (30m)</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{extCnt}</b><span>Fire Extinguishers (22m)</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{cylCnt} Cyls</b><span>Clean Agent Rooms ({rep.CleanAgentRoomsCount})</span></div>");
            sb.AppendLine("</div>");

            sb.AppendLine("<table><thead><tr><th>Floor</th><th>Room</th><th>Area (m²)</th><th>Occupancy</th><th>Fire Protection System</th></tr></thead><tbody>");
            foreach (var rm in rep.RoomSchedule)
            {
                // Rooms not requiring sprinklers stay blank (per client specification)!
                string sysLabel = rm.FireProtectionDisplay;
                sb.AppendLine($"<tr><td>{Esc(rm.LevelName)}</td><td><b>{Esc(rm.RoomName)}</b></td><td>{rm.AreaM2:0.1}</td><td>{rm.Activity}</td><td>{Esc(sysLabel)}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");
            sb.AppendLine($"<div class='foot'><span>{LicenseConfig.PreparedByCredit}</span><span>Email: {LicenseConfig.OwnerEmail}</span></div>");
            sb.AppendLine("</div></body></html>");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            if (openInBrowser)
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
            }
            return path;
        }

        private static string Esc(string s) =>
            (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
