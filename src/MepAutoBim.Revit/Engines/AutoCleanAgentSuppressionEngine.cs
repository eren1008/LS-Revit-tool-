using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class CleanAgentOptions
    {
        public double AmbientTempC { get; set; } = 22.0;
        public bool IncludeReserveCylinders { get; set; } = false;
        public bool Co2DeepSeated50Pct { get; set; } = false; // false = NFPA 12 Surface 34% (0.8-1.0 kg/m³) | true = Deep-Seated 50% (1.33 kg/m³)
        public double OverrideNozzleSpacingM { get; set; } = 0.0; // 0 = Auto by Code (CO2: 6.1m / FM200 & Novec: 9.1m)
        public bool AutoOpenHtmlReport { get; set; } = true;
    }

    public class CleanAgent3DReport
    {
        public string RunTag { get; set; } = "";
        public int RoomsProtected { get; set; }
        public int CylindersPlaced { get; set; }
        public int NozzlesPlaced { get; set; }
        public int PipesCreated { get; set; }
        public int TeesAndElbowsCreated { get; set; }
        public int SmokeDetectorsPlaced { get; set; }
        public int HeatDetectorsPlaced { get; set; }
        public int PanelsAndStationsPlaced { get; set; }
        public string ExportedReportPath { get; set; } = "";
        public List<CleanAgentDesignResult> RoomCalculations { get; } = new List<CleanAgentDesignResult>();
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Gaseous Fire Suppression (CO2 / FM-200 / Novec 1230)  |  Run: {RunTag}");
            sb.AppendLine($"• Protected Rooms: {RoomsProtected}  |  Total Cylinders (Outside Door): {CylindersPlaced}  |  360° Nozzles: {NozzlesPlaced}");
            sb.AppendLine($"• Piping Segments: {PipesCreated} (Tees/Elbows: {TeesAndElbowsCreated})");
            sb.AppendLine($"• Cross-Zone Alarm: Smoke SD={SmokeDetectorsPlaced} | Heat HD={HeatDetectorsPlaced} | Panels/Stations={PanelsAndStationsPlaced}");

            foreach (var r in RoomCalculations)
            {
                sb.AppendLine(
                    $"  ▸ [{r.LevelName} - {r.RoomName}] {r.AgentDisplayName} | V={r.VolumeM3:0.1} m³ | " +
                    $"Agent={r.TotalAgentWeightKg:0} kg | Cylinders={r.TotalCylinderCount}x{r.CylinderCapacityKg:0}kg | Nozzles={r.NozzleCount} | SD={r.SmokeDetectorCount}+HD={r.HeatDetectorCount}");
            }

            if (!string.IsNullOrEmpty(ExportedReportPath))
                sb.AppendLine($"\n📄 Engineering Report Exported:\n  {ExportedReportPath}");
            if (CreatedSheets.Count > 0)
                sb.AppendLine("\n• Dedicated Sheets:\n  - " + string.Join("\n  - ", CreatedSheets));
            if (Notes.Count > 0)
                sb.AppendLine("\nNotes:\n- " + string.Join("\n- ", Notes.Take(5)));
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// محرك أنظمة الإطفاء الأخرى (CO2 / FM-200 / Novec 1230 — NFPA 12 / NFPA 2001 / SBC 801):
    /// يحسب ويوزّع في الـ 3D: الأسطوانات + Manifold + المواسير المتعامدة + النوزلات + كواشف Cross-Zone (SD + HD)
    /// + لوحة الإطفاء الغازي + مفتاح الإطلاق اليدوي والإلغاء + سرينة التحذير + إصدار تقرير هندسي كامل (HTML/PDF)!
    /// </summary>
    public static class AutoCleanAgentSuppressionEngine
    {
        public static List<CleanAgentDesignResult> ComputeRoomCalculationsOnly(
            IList<MepRoomModel> roomsSnapshot, CleanAgentOptions opts)
        {
            var list = new List<CleanAgentDesignResult>();
            if (roomsSnapshot == null) return list;
            if (opts == null) opts = new CleanAgentOptions();

            foreach (var rm in roomsSnapshot.Where(r0 => r0 != null && r0.IsCleanAgentRoom))
            {
                list.Add(EngineeringCodeCore.CalculateCleanAgentSuppression(
                    rm.RoomName, rm.LevelName, rm.SuppressionAgent,
                    rm.AreaM2, rm.CustomRoomHeightM, opts.AmbientTempC, opts.IncludeReserveCylinders, opts.Co2DeepSeated50Pct, opts.OverrideNozzleSpacingM));
            }
            return list;
        }

        public static CleanAgent3DReport BuildCleanAgent3DSystems(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsSnapshot,
            ArchScanResult scan,
            CleanAgentOptions opts,
            DedicatedRunSession runSession = null)
        {
            if (opts == null) opts = new CleanAgentOptions();
            var report = new CleanAgent3DReport
            {
                RunTag = runSession != null ? runSession.RunTag : "GS-DIRECT"
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var overrideMap = new Dictionary<long, MepRoomModel>();
            if (editedRoomsSnapshot != null)
            {
                foreach (var er in editedRoomsSnapshot)
                    overrideMap[er.SourceElementId] = er;
            }

            var profile = FamilyMappingProfile.LoadOrDefault();
            PipeType basePt = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .FirstOrDefault(p0 => p0.Name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().FirstOrDefault();
            PipeType pipeType = MepNetworkConnectivityHelper.EnsureAllSizeFirePipeType(doc, basePt);
            PipingSystemType sysType = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                .FirstOrDefault(s0 => s0.SystemClassification == MEPSystemClassification.FireProtectOther)
                ?? new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                    .FirstOrDefault(s0 => s0.SystemClassification == MEPSystemClassification.FireProtectWet)
                ?? new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().FirstOrDefault();

            string runTag = report.RunTag;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int gasFloorIdx = 0;

            foreach (var fp in orderedFloors)
            {
                gasFloorIdx++;
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                MepStatusStrip.ReportRange($"Gas Suppression: Floor {fp.LevelName} ({gasFloorIdx}/{orderedFloors.Count})...", gasFloorIdx - 1, orderedFloors.Count, 18, 90);

                ViewPlan floorView = runSession != null
                    ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan)
                    : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                double floorZMm = fp.ElevationM * 1000.0;

                foreach (var rm in levelRooms)
                {
                    if (overrideMap.TryGetValue(rm.SourceElementId, out MepRoomModel ov))
                    {
                        rm.SuppressionAgent = ov.SuppressionAgent;
                        rm.CustomRoomHeightM = ov.CustomRoomHeightM;
                    }

                    if (!rm.IsCleanAgentRoom || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid)
                        continue;

                    var calc = EngineeringCodeCore.CalculateCleanAgentSuppression(
                        rm.RoomName, rm.LevelName, rm.SuppressionAgent,
                        rm.AreaM2, rm.CustomRoomHeightM, opts.AmbientTempC, opts.IncludeReserveCylinders,
                        opts.Co2DeepSeated50Pct, opts.OverrideNozzleSpacingM);
                    report.RoomsProtected++;

                    string shortAgent = calc.Agent == SuppressionSystemKind.CO2
                        ? "CO2"
                        : (calc.Agent == SuppressionSystemKind.FM200 ? "FM200" : "NOVEC");

                    double roomCeilZMm = floorZMm + (calc.HeightM * 1000.0);
                    double pipeZMm = roomCeilZMm + 280.0;
                    double pipeZFt = RevitUnitHelper.MmToFeet(pipeZMm);

                    // 1) تحديد موقع باب الغرفة والاتجاه الخارجي (Out of the Door) لوضع الأسطوانات واللوحة خارج الغرفة 100%!
                    ComputeOutsideDoorGeometry(
                        rm, levelDoors,
                        out MepPt2D doorPtMm, out double doorWidthMm,
                        out MepPt2D wallAlongUnit, out MepPt2D outwardUnit, out double wallRotRad);

                    // 2) وضع بنك الأسطوانات (Cylinder Bank) خارج باب الغرفة (Out of the Door) على الجدار الخارجي في الطرقة!
                    double halfDoorClearMm = (Math.Max(900.0, doorWidthMm) * 0.5) + 420.0;
                    MepPt2D cylStartMm = new MepPt2D(
                        doorPtMm.X + outwardUnit.X * 420.0 + wallAlongUnit.X * halfDoorClearMm,
                        doorPtMm.Y + outwardUnit.Y * 420.0 + wallAlongUnit.Y * halfDoorClearMm);

                    var cylTopPtsFt = new List<XYZ>();
                    int maxPerRow = Math.Min(6, Math.Max(1, calc.TotalCylinderCount));
                    for (int c = 0; c < calc.TotalCylinderCount; c++)
                    {
                        int colIdx = c % maxPerRow;
                        int rowIdx = c / maxPerRow;
                        double cxMm = cylStartMm.X + wallAlongUnit.X * (colIdx * 340.0) + outwardUnit.X * (rowIdx * 360.0);
                        double cyMm = cylStartMm.Y + wallAlongUnit.Y * (colIdx * 340.0) + outwardUnit.Y * (rowIdx * 360.0);

                        XYZ cylPt = new XYZ(RevitUnitHelper.MmToFeet(cxMm), RevitUnitHelper.MmToFeet(cyMm), RevitUnitHelper.MmToFeet(floorZMm));
                        string bankRole = c < calc.MainCylinderCount ? "MAIN" : "RESERVE";
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.GasCylinderBank, "",
                            cylPt, lvl, wallRotRad, $"{shortAgent}-CYL-{c + 1:00}",
                            $"{calc.AgentDisplayName} (OUTSIDE DOOR) | {bankRole} {calc.CylinderCapacityKg:0}kg ({calc.CylinderSizeLiters:0}L) | {rm.RoomName}",
                            runTag) != null)
                        {
                            report.CylindersPlaced++;
                            cylTopPtsFt.Add(cylPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(1480.0)));
                        }
                    }

                    // 3) توزيع النوزلات 360° بالتباعد القياسي للكود بالضبط (CO2 = 6.1m [20ft/400ft² NFPA 12] | FM200 & Novec = 9.1m [30ft/900ft² NFPA 2001])
                    double nzlMaxSpM = Math.Max(2.5, calc.NozzleMaxSpacingM);
                    var nzlGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, nzlMaxSpM, nzlMaxSpM, levelCols, 350.0);
                    var placedNozzles = new List<(XYZ TopConnPt, Connector Conn)>();

                    for (int n = 0; n < nzlGrid.Points.Count; n++)
                    {
                        var np = nzlGrid.Points[n];
                        XYZ nPt = new XYZ(RevitUnitHelper.MmToFeet(np.X), RevitUnitHelper.MmToFeet(np.Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        Element nEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.GasDischargeNozzle, "",
                            nPt, lvl, 0.0, $"{shortAgent}-NZL-{n + 1:00}",
                            $"{calc.AgentDisplayName} 360° Nozzle (Max {nzlMaxSpM:0.1}m) | {rm.RoomName}", runTag);
                        if (nEl != null)
                        {
                            report.NozzlesPlaced++;
                            Connector nConn = MepNetworkConnectivityHelper.GetPrimaryConnector(nEl, Domain.DomainPiping);
                            placedNozzles.Add((nConn != null ? nConn.Origin : (nPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(60.0))), nConn));
                        }
                    }
                    calc.NozzleCount = Math.Max(1, placedNozzles.Count);

                    // 4) شبكة مواسير الغاز المتعامدة 90° (Manifold خارج الباب -> صعود فوق الباب -> دخول الغرفة -> هيدر النوزلات!)
                    if (pipeType != null && sysType != null && cylTopPtsFt.Count > 0 && placedNozzles.Count > 0)
                    {
                        // ربط جميع الأسطوانات الخارجية بماسورة Manifold أفقية عند ارتفاع 1.55م
                        if (cylTopPtsFt.Count >= 2)
                        {
                            XYZ mStart = cylTopPtsFt[0] + new XYZ(0, 0, RevitUnitHelper.MmToFeet(90.0));
                            XYZ mEnd = cylTopPtsFt[cylTopPtsFt.Count - 1] + new XYZ(0, 0, RevitUnitHelper.MmToFeet(90.0));
                            Pipe manifold = CreateGasPipeSafe(doc, sysType.Id, pipeType.Id, lvl.Id, mStart, mEnd, calc.HeaderPipeDnMm, runTag, $"{shortAgent} Cylinder Manifold DN{calc.HeaderPipeDnMm:0}");
                            if (manifold != null) report.PipesCreated++;
                        }

                        BuildCleanAgentDistributionPiping(
                            doc, lvl, sysType.Id, pipeType.Id,
                            cylTopPtsFt[0], pipeZFt, placedNozzles,
                            calc.HeaderPipeDnMm, calc.BranchPipeDnMm, shortAgent, runTag, report);
                    }

                    // 5) كواشف الـ Cross-Zone المفصولة والمتبادلة وفق NFPA 72 (دخان 9.0 م + حرارة 7.0 م — غير ملتصقة أبداً بمسافة فصل >= 2.0 م!)
                    ComputeStaggeredCrossZoneDetectors(
                        rm.OuterBoundary, calc.SmokeSpacingM, calc.HeatSpacingM, levelCols,
                        out List<MepPt2D> sdPts, out List<MepPt2D> hdPts);

                    for (int s = 0; s < sdPts.Count; s++)
                    {
                        XYZ spPt = new XYZ(RevitUnitHelper.MmToFeet(sdPts[s].X), RevitUnitHelper.MmToFeet(sdPts[s].Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SmokeDetector, profile.SmokeDetectorFamily,
                            spPt, lvl, 0.0, $"{shortAgent}-SD-Z1-{s + 1:00}",
                            $"Cross-Zone 1 Smoke Detector (NFPA 72: {calc.SmokeSpacingM:0}m) | {rm.RoomName}", runTag) != null)
                            report.SmokeDetectorsPlaced++;
                    }
                    calc.SmokeDetectorCount = sdPts.Count;

                    for (int h = 0; h < hdPts.Count; h++)
                    {
                        XYZ hpPt = new XYZ(RevitUnitHelper.MmToFeet(hdPts[h].X), RevitUnitHelper.MmToFeet(hdPts[h].Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.HeatDetector, profile.HeatDetectorFamily,
                            hpPt, lvl, 0.0, $"{shortAgent}-HD-Z2-{h + 1:00}",
                            $"Cross-Zone 2 Heat Detector (NFPA 72: {calc.HeatSpacingM:0}m) | {rm.RoomName}", runTag) != null)
                            report.HeatDetectorsPlaced++;
                    }
                    calc.HeatDetectorCount = hdPts.Count;
                    report.RoomCalculations.Add(calc);

                    // 6) لوحة الإطفاء الغازي (GRCP) + مفتاح الإطلاق اليدوي/الإلغاء (@ 1.40m) + سرينة التحذير (@ 2.20m) خارج باب الغرفة (على الجهة المقابلة للأسطوانات!)
                    MepPt2D panelSideMm = new MepPt2D(
                        doorPtMm.X + outwardUnit.X * 180.0 - wallAlongUnit.X * (halfDoorClearMm + 150.0),
                        doorPtMm.Y + outwardUnit.Y * 180.0 - wallAlongUnit.Y * (halfDoorClearMm + 150.0));

                    XYZ panelPt = new XYZ(RevitUnitHelper.MmToFeet(panelSideMm.X), RevitUnitHelper.MmToFeet(panelSideMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 1500.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.GasReleasingPanel, "",
                        panelPt, lvl, wallRotRad, $"{shortAgent}-GRCP",
                        $"{calc.ReleasingPanelSpec} | {rm.RoomName}", runTag) != null)
                        report.PanelsAndStationsPlaced++;

                    MepPt2D mrsSideMm = new MepPt2D(
                        panelSideMm.X - wallAlongUnit.X * 520.0,
                        panelSideMm.Y - wallAlongUnit.Y * 520.0);
                    XYZ mrsPt = new XYZ(RevitUnitHelper.MmToFeet(mrsSideMm.X), RevitUnitHelper.MmToFeet(mrsSideMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 1400.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.ManualReleaseAbort, "",
                        mrsPt, lvl, wallRotRad, $"{shortAgent}-MRS/ABT",
                        $"Manual Release & Abort Switch @ 1.40m (OUTSIDE DOOR) | {rm.RoomName}", runTag) != null)
                        report.PanelsAndStationsPlaced++;

                    MepPt2D hornSideMm = new MepPt2D(
                        panelSideMm.X - wallAlongUnit.X * 260.0,
                        panelSideMm.Y - wallAlongUnit.Y * 260.0);
                    XYZ hornPt = new XYZ(RevitUnitHelper.MmToFeet(hornSideMm.X), RevitUnitHelper.MmToFeet(hornSideMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 2200.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.HornStrobeSiren, profile.HornStrobeSirenFamily,
                        hornPt, lvl, wallRotRad, $"{shortAgent}-EVAC",
                        $"Gas Pre-Discharge Warning Horn/Strobe @ 2.20m (OUTSIDE DOOR) | {rm.RoomName}", runTag) != null)
                        report.PanelsAndStationsPlaced++;
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            if (report.RoomCalculations.Count > 0)
            {
                report.ExportedReportPath = ExportCleanAgentHtmlReport(report.RoomCalculations, opts.AutoOpenHtmlReport);
            }
            else
            {
                report.Notes.Add("No rooms assigned to CO2, FM-200, or Novec 1230 — select a system in the table first.");
            }

            return report;
        }

        private static void BuildCleanAgentDistributionPiping(
            Document doc, Level lvl, ElementId sysTypeId, ElementId pipeTypeId,
            XYZ cylTopPt, double headerZFt,
            List<(XYZ TopConnPt, Connector Conn)> nozzles,
            double headerDnMm, double branchDnMm, string shortAgent, string runTag, CleanAgent3DReport report)
        {
            // 1) رايزر صاعد من بنك الأسطوانات حتى منسوب الهيدر العلوي فوق السقف
            XYZ riserTop = new XYZ(cylTopPt.X, cylTopPt.Y, headerZFt);
            Pipe riser = CreateGasPipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, cylTopPt, riserTop, headerDnMm, runTag, $"{shortAgent} Manifold Riser DN{headerDnMm:0}");
            if (riser != null) report.PipesCreated++;

            double headerYFt = nozzles.Average(n0 => n0.TopConnPt.Y);
            double minX = Math.Min(cylTopPt.X, nozzles.Min(n0 => n0.TopConnPt.X));
            double maxX = Math.Max(cylTopPt.X, nozzles.Max(n0 => n0.TopConnPt.X));

            // 2) توصيلة متعامدة 90° من أعلى الرايزر إلى محور الهيدر
            XYZ headerEntry = new XYZ(cylTopPt.X, headerYFt, headerZFt);
            Pipe riserToHeader = null;
            if (Math.Abs(headerYFt - cylTopPt.Y) > RevitUnitHelper.MmToFeet(120.0))
            {
                riserToHeader = CreateGasPipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, riserTop, headerEntry, headerDnMm, runTag, $"{shortAgent} Feed Leg DN{headerDnMm:0}");
                if (riserToHeader != null)
                {
                    report.PipesCreated++;
                    doc.Regenerate();
                    if (riser != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, riser, riserToHeader, riserTop))
                        report.TeesAndElbowsCreated++;
                }
            }

            // 3) الهيدر الرئيسي المستمر فوق النوزلات
            var headerSegs = new List<Pipe>();
            if (maxX - minX > RevitUnitHelper.MmToFeet(120.0))
            {
                Pipe hdr = CreateGasPipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                    new XYZ(minX, headerYFt, headerZFt),
                    new XYZ(maxX, headerYFt, headerZFt),
                    headerDnMm, runTag, $"{shortAgent} Distribution Header DN{headerDnMm:0}");
                if (hdr != null)
                {
                    report.PipesCreated++;
                    headerSegs.Add(hdr);
                    doc.Regenerate();
                    Pipe feedToJoin = riserToHeader ?? riser;
                    if (feedToJoin != null && OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, headerSegs, feedToJoin, headerEntry, out _))
                        report.TeesAndElbowsCreated++;
                }
            }

            // 4) تفريعات 90° + Drops لكل نوزل + ربط بكونكتور النوزل
            foreach (var nzl in nozzles)
            {
                XYZ hNode = new XYZ(nzl.TopConnPt.X, headerYFt, headerZFt);
                XYZ nTop = new XYZ(nzl.TopConnPt.X, nzl.TopConnPt.Y, headerZFt);

                Pipe drop = CreateGasPipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                    new XYZ(nTop.X, nTop.Y, headerZFt - RevitUnitHelper.MmToFeet(35.0)),
                    nzl.TopConnPt, branchDnMm, runTag, $"{shortAgent} Nozzle Drop DN{branchDnMm:0}");
                if (drop != null) report.PipesCreated++;

                Pipe attachPipe = drop;
                if (Math.Abs(nzl.TopConnPt.Y - headerYFt) > RevitUnitHelper.MmToFeet(100.0))
                {
                    double sArm = nzl.TopConnPt.Y >= headerYFt ? 1.0 : -1.0;
                    Pipe arm = CreateGasPipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                        new XYZ(nTop.X, headerYFt + sArm * RevitUnitHelper.MmToFeet(55.0), headerZFt),
                        nTop, branchDnMm, runTag, $"{shortAgent} Nozzle Arm-Over DN{branchDnMm:0}");
                    if (arm != null)
                    {
                        report.PipesCreated++;
                        attachPipe = arm;
                        if (drop != null)
                        {
                            doc.Regenerate();
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, arm, drop, nTop))
                                report.TeesAndElbowsCreated++;
                        }
                    }
                }

                if (attachPipe != null && headerSegs.Count > 0)
                {
                    doc.Regenerate();
                    if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, headerSegs, attachPipe, hNode, out _))
                        report.TeesAndElbowsCreated++;
                }

                if (drop != null && nzl.Conn != null)
                    MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, drop, nzl.Conn);
            }
        }

        /// <summary>
        /// يحدد بدقة موقع باب الغرفة واتجاه السهم الخارجي (Out of the Door — خارج مضلع الغرفة 100%)
        /// حتى تُوضع الأسطوانات ولوحة الإطفاء ومفتاح الإطلاق اليدوي خارج الغرفة وليس داخلها!
        /// </summary>
        private static void ComputeOutsideDoorGeometry(
            MepRoomModel rm,
            List<MepDoorModel> levelDoors,
            out MepPt2D doorPtMm,
            out double doorWidthMm,
            out MepPt2D wallAlongUnit,
            out MepPt2D outwardUnit,
            out double wallRotRad)
        {
            doorWidthMm = 1000.0;
            wallAlongUnit = new MepPt2D(1.0, 0.0);
            outwardUnit = new MepPt2D(0.0, -1.0);
            wallRotRad = 0.0;

            var poly = rm.OuterBoundary;
            var pts = poly.Points;
            var ctr = EngineeringCodeCore.ComputeTrueInteriorCenter(poly);

            MepDoorModel roomDoor = levelDoors?
                .Where(d0 => poly.DistanceToEdgesMm(d0.LocationMm.To2D()) < 1000.0)
                .OrderBy(d0 => poly.DistanceToEdgesMm(d0.LocationMm.To2D()))
                .FirstOrDefault();

            MepPt2D refPt = roomDoor != null ? roomDoor.LocationMm.To2D() : new MepPt2D(pts[0].X, pts[0].Y);
            if (roomDoor != null) doorWidthMm = Math.Max(850.0, roomDoor.WidthMm);

            // إيجاد الضلع الأقرب للباب (أو أطول ضلع إن لم يوجد باب)
            int bestEdge = 0;
            double bestMetric = double.MaxValue;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                double len = a.DistanceTo(b);
                if (len < 600.0) continue;

                if (roomDoor != null)
                {
                    double d = DistPtToSegMm(refPt, a, b, out _);
                    if (d < bestMetric) { bestMetric = d; bestEdge = i; }
                }
                else
                {
                    if (-len < bestMetric) { bestMetric = -len; bestEdge = i; }
                }
            }

            var ea = pts[bestEdge];
            var eb = pts[(bestEdge + 1) % pts.Count];
            double eLen = Math.Max(1.0, ea.DistanceTo(eb));
            wallAlongUnit = new MepPt2D((eb.X - ea.X) / eLen, (eb.Y - ea.Y) / eLen);
            wallRotRad = Math.Atan2(wallAlongUnit.Y, wallAlongUnit.X);

            if (roomDoor != null)
                DistPtToSegMm(refPt, ea, eb, out doorPtMm);
            else
                doorPtMm = new MepPt2D((ea.X + eb.X) * 0.5, (ea.Y + eb.Y) * 0.5);

            // تحديد الاتجاه العمودي الخارجي الحقيقي (النقطة التي تقع خارج مضلع الغرفة!)
            var n1 = new MepPt2D(-wallAlongUnit.Y, wallAlongUnit.X);
            var n2 = new MepPt2D(wallAlongUnit.Y, -wallAlongUnit.X);
            var test1 = new MepPt2D(doorPtMm.X + n1.X * 450.0, doorPtMm.Y + n1.Y * 450.0);
            var test2 = new MepPt2D(doorPtMm.X + n2.X * 450.0, doorPtMm.Y + n2.Y * 450.0);

            if (!poly.ContainsPoint(test1) && poly.ContainsPoint(test2))
                outwardUnit = n1;
            else if (!poly.ContainsPoint(test2) && poly.ContainsPoint(test1))
                outwardUnit = n2;
            else
            {
                // مقارنة المسافة من مركز الغرفة: الاتجاه الأبعد عن المركز هو الخارجي!
                outwardUnit = test1.DistanceTo(ctr) >= test2.DistanceTo(ctr) ? n1 : n2;
            }
        }

        private static double DistPtToSegMm(MepPt2D p, MepPt2D a, MepPt2D b, out MepPt2D proj)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lsq = dx * dx + dy * dy;
            if (lsq < 1e-6) { proj = a; return p.DistanceTo(a); }
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lsq));
            proj = new MepPt2D(a.X + t * dx, a.Y + t * dy);
            return p.DistanceTo(proj);
        }

        /// <summary>
        /// توزيع كواشف Cross-Zone وفق NFPA 72 (دخان بتباعد 9.0 م + حرارة بتباعد 7.0 م) بشبكتين مستقلتين ومتبادلتين (Staggered)
        /// وبمسافة فصل مضمونة (>= 2.0 م) بحيث لا يلتصق كاشف الدخان بكاشف الحرارة أبداً!
        /// </summary>
        private static void ComputeStaggeredCrossZoneDetectors(
            MepPolygon2D roomPoly,
            double smokeSpacingM,
            double heatSpacingM,
            List<MepPolygon2D> obstacles,
            out List<MepPt2D> sdPts,
            out List<MepPt2D> hdPts)
        {
            sdPts = new List<MepPt2D>();
            hdPts = new List<MepPt2D>();
            if (roomPoly == null || !roomPoly.IsValid) return;

            roomPoly.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
            double wMm = Math.Max(500.0, maxX - minX);
            double hMm = Math.Max(500.0, maxY - minY);

            // 1) شبكة كواشف الدخان (Zone 1 — تباعد قياسي 9.0 م وفق NFPA 72)
            var sdGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(roomPoly, smokeSpacingM, smokeSpacingM, obstacles, 350.0);
            sdPts.AddRange(sdGrid.Points);

            // 2) شبكة كواشف الحرارة (Zone 2 — تباعد قياسي 7.0 م وفق NFPA 72)
            var hdGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(roomPoly, heatSpacingM, heatSpacingM, obstacles, 350.0);

            // إذا كانت الغرفة صغيرة (كاشف دخان واحد وكاشف حرارة واحد في المركز) نفصل بينهما بانتظام على ثلثي المحور الطويل (1/3 و 2/3)
            if (sdPts.Count == 1 && hdGrid.Points.Count == 1)
            {
                bool horiz = wMm >= hMm;
                double midX = (minX + maxX) * 0.5;
                double midY = (minY + maxY) * 0.5;
                MepPt2D pSd = horiz ? new MepPt2D(minX + wMm * 0.30, midY) : new MepPt2D(midX, minY + hMm * 0.30);
                MepPt2D pHd = horiz ? new MepPt2D(minX + wMm * 0.70, midY) : new MepPt2D(midX, minY + hMm * 0.70);

                sdPts[0] = EngineeringCodeCore.FindSafeInteriorPointInPolygon(roomPoly, pSd, 400.0);
                hdPts.Add(EngineeringCodeCore.FindSafeInteriorPointInPolygon(roomPoly, pHd, 400.0));
                return;
            }

            // 3) للغرف المتوسطة والكبيرة: إزاحة أي كاشف حرارة قريب من كاشف دخان (< 2000 مم) بنصف خطوة نظيفة (Staggered) حتى لا يلتصقا أبداً!
            double minSepMm = Math.Min(2200.0, Math.Min(wMm, hMm) * 0.35);
            double shiftStepMm = Math.Max(1600.0, Math.Min(2600.0, heatSpacingM * 300.0));

            foreach (var hp in hdGrid.Points)
            {
                MepPt2D finalHp = hp;
                if (sdPts.Any(s0 => s0.DistanceTo(finalHp) < minSepMm))
                {
                    MepPt2D[] shifts =
                    {
                        new MepPt2D(hp.X + shiftStepMm, hp.Y + shiftStepMm * 0.5),
                        new MepPt2D(hp.X - shiftStepMm, hp.Y - shiftStepMm * 0.5),
                        new MepPt2D(hp.X + shiftStepMm, hp.Y - shiftStepMm * 0.5),
                        new MepPt2D(hp.X - shiftStepMm, hp.Y + shiftStepMm * 0.5),
                        new MepPt2D(hp.X + shiftStepMm, hp.Y),
                        new MepPt2D(hp.X - shiftStepMm, hp.Y),
                        new MepPt2D(hp.X, hp.Y + shiftStepMm),
                        new MepPt2D(hp.X, hp.Y - shiftStepMm)
                    };
                    foreach (var cand in shifts)
                    {
                        if (roomPoly.ContainsPoint(cand) && roomPoly.DistanceToEdgesMm(cand) >= 450.0 &&
                            sdPts.All(s0 => s0.DistanceTo(cand) >= minSepMm))
                        {
                            finalHp = cand;
                            break;
                        }
                    }
                }
                hdPts.Add(finalHp);
            }
        }

        private static Pipe CreateGasPipeSafe(
            Document doc, ElementId sysId, ElementId ptId, ElementId lvlId,
            XYZ p1, XYZ p2, double dnMm, string runTag, string comment)
        {
            if (p1.DistanceTo(p2) < RevitUnitHelper.MmToFeet(30.0)) return null;
            try
            {
                Pipe p = Pipe.Create(doc, sysId, ptId, lvlId, p1, p2);
                Parameter d = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (d != null && !d.IsReadOnly) d.Set(RevitUnitHelper.MmToFeet(dnMm));
                AutoSheetAndViewManager.StampElementRunTag(p, runTag, comment);
                return p;
            }
            catch { return null; }
        }

        /// <summary>
        /// إصدار تقرير هندسي كامل (HTML جاهز للطباعة والحفظ كـ PDF) لجميع غرف الـ CO2 و FM-200 و Novec 1230
        /// </summary>
        public static string ExportCleanAgentHtmlReport(List<CleanAgentDesignResult> calcs, bool openInBrowser = true)
        {
            if (calcs == null || calcs.Count == 0) return "";

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
                desktop = Path.GetTempPath();

            string fileName = $"MEP_AUTO_BIM_GasSuppression_Report_{DateTime.Now:yyyyMMdd_HHmmss}.html";
            string fullPath = Path.Combine(desktop, fileName);

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='en' dir='ltr'><head><meta charset='utf-8'/>");
            sb.AppendLine("<title>MEP AUTO BIM — Gaseous Fire Suppression Engineering Report</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',Tahoma,Arial,sans-serif;background:#f4f6f9;color:#1e293b;margin:0;padding:24px;}");
            sb.AppendLine(".wrap{max-width:1050px;margin:auto;background:#fff;padding:28px 32px;border-radius:10px;box-shadow:0 4px 18px rgba(0,0,0,.08);}");
            sb.AppendLine("h1{color:#0f172a;margin:0 0 6px;font-size:22px;} .sub{color:#475569;font-size:13px;margin-bottom:20px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;margin:14px 0 22px;font-size:13px;}");
            sb.AppendLine("th{background:#1e293b;color:#fff;padding:9px 8px;text-align:center;border:1px solid #334155;}");
            sb.AppendLine("td{padding:8px;border:1px solid #cbd5e1;text-align:center;} tr:nth-child(even){background:#f8fafc;}");
            sb.AppendLine(".card{border:1px solid #cbd5e1;border-left:5px solid #9333ea;border-radius:6px;padding:14px 16px;margin-bottom:14px;background:#faf5ff;}");
            sb.AppendLine(".card h3{margin:0 0 8px;color:#581c87;font-size:15px;} .meta{font-size:12.5px;line-height:1.7;color:#334155;}");
            sb.AppendLine(".foot{margin-top:22px;padding-top:12px;border-top:1px solid #cbd5e1;font-size:12px;color:#64748b;display:flex;justify-content:space-between;}");
            sb.AppendLine("@media print{body{background:#fff;padding:0;}.wrap{box-shadow:none;}}");
            sb.AppendLine("</style></head><body><div class='wrap'>");
            sb.AppendLine("<h1>Gaseous Fire Suppression Engineering Report (CO2 / FM-200 / Novec 1230)</h1>");
            sb.AppendLine($"<div class='sub'>MEP AUTO BIM for Revit v{LicenseConfig.CurrentVersion}  |  {LicenseConfig.PreparedByCredit}  |  Generated: {DateTime.Now:yyyy-MM-dd HH:mm}</div>");

            sb.AppendLine("<table><thead><tr>");
            sb.AppendLine("<th>Level</th><th>Room</th><th>System & Code</th><th>Area (m²)</th><th>Height (m)</th><th>Volume (m³)</th>");
            sb.AppendLine("<th>Conc. %</th><th>Agent Weight (kg)</th><th>Cylinders</th><th>360° Nozzles</th><th>Pipe Sizes</th><th>Cross-Zone Detectors</th>");
            sb.AppendLine("</tr></thead><tbody>");

            foreach (var r in calcs)
            {
                string cylTxt = r.ReserveCylinderCount > 0
                    ? $"{r.MainCylinderCount} Main + {r.ReserveCylinderCount} Res ({r.CylinderCapacityKg:0} kg)"
                    : $"{r.MainCylinderCount} × {r.CylinderCapacityKg:0} kg ({r.CylinderSizeLiters:0}L)";
                sb.AppendLine("<tr>");
                sb.AppendLine($"<td>{Esc(r.LevelName)}</td><td><b>{Esc(r.RoomName)}</b></td><td>{Esc(r.AgentDisplayName)}<br/><small>{Esc(r.CodeStandard)}</small></td>");
                sb.AppendLine($"<td>{r.AreaM2:0.1}</td><td>{r.HeightM:0.2}</td><td><b>{r.VolumeM3:0.1}</b></td>");
                sb.AppendLine($"<td>{r.DesignConcentrationPct:0.0}%</td><td><b>{r.TotalAgentWeightKg:0} kg</b></td>");
                sb.AppendLine($"<td>{cylTxt}</td><td>{r.NozzleCount}<br/><small>(≤{r.NozzleMaxSpacingM:0.1}m)</small></td><td>Header DN{r.HeaderPipeDnMm:0} / Br DN{r.BranchPipeDnMm:0}</td>");
                sb.AppendLine($"<td>{r.SmokeDetectorCount} SD + {r.HeatDetectorCount} HD</td>");
                sb.AppendLine("</tr>");
            }
            sb.AppendLine("</tbody></table>");

            sb.AppendLine("<h2 style='font-size:17px;color:#0f172a;'>Installation & Releasing Panel Specifications per Room</h2>");
            foreach (var r in calcs)
            {
                sb.AppendLine("<div class='card'>");
                sb.AppendLine($"<h3>{Esc(r.LevelName)} — {Esc(r.RoomName)} ({Esc(r.AgentDisplayName)})</h3>");
                sb.AppendLine("<div class='meta'>");
                sb.AppendLine($"<b>• Standard Discharge Time:</b> {r.DischargeTimeSec} sec  |  <b>Releasing Panel:</b> {Esc(r.ReleasingPanelSpec)}<br/>");
                sb.AppendLine($"<b>• Alarm & Control Devices:</b> {r.SmokeDetectorCount} Smoke Detectors (Zone 1 @ 9m) + {r.HeatDetectorCount} Heat Detectors (Zone 2 @ 7m) + 1 Manual Release (@ 1.40m) + 1 Abort Switch (@ 1.40m) + 1 Warning Horn/Strobe (@ 2.20m) + HVAC FSD Interlock.<br/>");
                sb.AppendLine($"<b>• Installation & Commissioning Notes:</b> {Esc(r.InstallationNotesAr)}");
                sb.AppendLine("</div></div>");
            }

            sb.AppendLine($"<div class='foot'><span>{LicenseConfig.PreparedByCredit} — {LicenseConfig.DeveloperTitle}</span><span>Email: {LicenseConfig.OwnerEmail}</span></div>");
            sb.AppendLine("</div></body></html>");

            File.WriteAllText(fullPath, sb.ToString(), new UTF8Encoding(true));
            if (openInBrowser)
            {
                try { Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true }); } catch { }
            }
            return fullPath;
        }

        private static string Esc(string s) =>
            (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
