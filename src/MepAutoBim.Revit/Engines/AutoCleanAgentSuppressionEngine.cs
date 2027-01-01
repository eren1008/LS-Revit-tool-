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
            sb.AppendLine($"أنظمة الإطفاء الغازية (CO2 / FM-200 / Novec 1230)  |  التشغيل: {RunTag}");
            sb.AppendLine($"• الغرف المحمية: {RoomsProtected}  |  إجمالي الأسطوانات: {CylindersPlaced}  |  النوزلات (360°): {NozzlesPlaced}");
            sb.AppendLine($"• المواسير: {PipesCreated} (تيهات/كيعان: {TeesAndElbowsCreated})");
            sb.AppendLine($"• الإنذار المزدوج (Cross-Zone): كواشف دخان SD={SmokeDetectorsPlaced} | كواشف حرارة HD={HeatDetectorsPlaced} | لوحات وإطلاق يدوي={PanelsAndStationsPlaced}");

            foreach (var r in RoomCalculations)
            {
                sb.AppendLine(
                    $"  ▸ [{r.LevelName} - {r.RoomName}] {r.AgentDisplayName} | V={r.VolumeM3:0.1} m³ | " +
                    $"الغاز={r.TotalAgentWeightKg:0} kg | أسطوانات={r.TotalCylinderCount}×{r.CylinderCapacityKg:0}kg | نوزلات={r.NozzleCount} | SD={r.SmokeDetectorCount}+HD={r.HeatDetectorCount}");
            }

            if (!string.IsNullOrEmpty(ExportedReportPath))
                sb.AppendLine($"\n📄 تم إصدار التقرير الهندسي الكامل:\n  {ExportedReportPath}");
            if (CreatedSheets.Count > 0)
                sb.AppendLine("\n• الشيتات المستقلة المنشأة:\n  - " + string.Join("\n  - ", CreatedSheets));
            if (Notes.Count > 0)
                sb.AppendLine("\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(5)));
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
                    rm.AreaM2, rm.CustomRoomHeightM, opts.AmbientTempC, opts.IncludeReserveCylinders));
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
                report.Notes.Add("لا توجد أدوار معلّمة في تابة Arch.");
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

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;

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
                        rm.AreaM2, rm.CustomRoomHeightM, opts.AmbientTempC, opts.IncludeReserveCylinders);
                    report.RoomCalculations.Add(calc);
                    report.RoomsProtected++;

                    string shortAgent = calc.Agent == SuppressionSystemKind.CO2
                        ? "CO2"
                        : (calc.Agent == SuppressionSystemKind.FM200 ? "FM200" : "NOVEC");

                    double roomCeilZMm = floorZMm + (calc.HeightM * 1000.0);
                    double pipeZMm = roomCeilZMm + 280.0;
                    double pipeZFt = RevitUnitHelper.MmToFeet(pipeZMm);

                    rm.OuterBoundary.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
                    var ctr = rm.OuterBoundary.GetCentroid();

                    // 1) وضع بنك الأسطوانات (Cylinder Bank) بمحاذاة جدار واضح داخل الغرفة
                    var cylAnchorMm = new MepPt2D(minX + 380.0, minY + 420.0);
                    if (!rm.OuterBoundary.ContainsPoint(cylAnchorMm))
                        cylAnchorMm = new MepPt2D(ctr.X, ctr.Y);

                    var cylTopPtsFt = new List<XYZ>();
                    for (int c = 0; c < calc.TotalCylinderCount; c++)
                    {
                        double cxMm = cylAnchorMm.X + (c * 340.0);
                        double cyMm = cylAnchorMm.Y;
                        if (cxMm > maxX - 280.0)
                        {
                            cxMm = cylAnchorMm.X + ((c % 3) * 340.0);
                            cyMm = cylAnchorMm.Y + ((c / 3) * 340.0);
                        }

                        XYZ cylPt = new XYZ(RevitUnitHelper.MmToFeet(cxMm), RevitUnitHelper.MmToFeet(cyMm), RevitUnitHelper.MmToFeet(floorZMm));
                        string bankRole = c < calc.MainCylinderCount ? "MAIN" : "RESERVE";
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.GasCylinderBank, "",
                            cylPt, lvl, 0.0, $"{shortAgent}-CYL-{c + 1:00}",
                            $"{calc.AgentDisplayName} | {bankRole} Cylinder {calc.CylinderCapacityKg:0}kg ({calc.CylinderSizeLiters:0}L) | {rm.RoomName}",
                            runTag) != null)
                        {
                            report.CylindersPlaced++;
                            cylTopPtsFt.Add(cylPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(1480.0)));
                        }
                    }

                    // 2) توزيع النوزلات (360° Discharge Nozzles) بانتظام على سقف الغرفة
                    double nzlSpM = Math.Max(2.5, Math.Min(6.5, Math.Sqrt(rm.AreaM2 / Math.Max(1, calc.NozzleCount))));
                    var nzlGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, nzlSpM, nzlSpM, levelCols, 300.0);
                    var placedNozzles = new List<(XYZ TopConnPt, Connector Conn)>();

                    for (int n = 0; n < nzlGrid.Points.Count; n++)
                    {
                        var np = nzlGrid.Points[n];
                        XYZ nPt = new XYZ(RevitUnitHelper.MmToFeet(np.X), RevitUnitHelper.MmToFeet(np.Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        Element nEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.GasDischargeNozzle, "",
                            nPt, lvl, 0.0, $"{shortAgent}-NZL-{n + 1:00}",
                            $"{calc.AgentDisplayName} 360° Discharge Nozzle | {rm.RoomName}", runTag);
                        if (nEl != null)
                        {
                            report.NozzlesPlaced++;
                            Connector nConn = MepNetworkConnectivityHelper.GetPrimaryConnector(nEl, Domain.DomainPiping);
                            placedNozzles.Add((nConn != null ? nConn.Origin : (nPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(60.0))), nConn));
                        }
                    }

                    // 3) شبكة مواسير الغاز المتعامدة 90° (Manifold Riser -> Ceiling Header -> 90° Drops to Nozzles)
                    if (pipeType != null && sysType != null && cylTopPtsFt.Count > 0 && placedNozzles.Count > 0)
                    {
                        BuildCleanAgentDistributionPiping(
                            doc, lvl, sysType.Id, pipeType.Id,
                            cylTopPtsFt[0], pipeZFt, placedNozzles,
                            calc.HeaderPipeDnMm, calc.BranchPipeDnMm, shortAgent, runTag, report);
                    }

                    // 4) كواشف الـ Cross-Zone المزدوجة (Smoke Detectors SD + Heat Detectors HD) داخل الغرفة!
                    var sdGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, 5.5, 5.5, levelCols, 350.0);
                    var sdPts = EnsureMinimumDetectorPoints(sdGrid.Points, rm, calc.SmokeDetectorCount, offsetMm: -450.0);
                    for (int s = 0; s < sdPts.Count; s++)
                    {
                        XYZ spPt = new XYZ(RevitUnitHelper.MmToFeet(sdPts[s].X), RevitUnitHelper.MmToFeet(sdPts[s].Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SmokeDetector, profile.SmokeDetectorFamily,
                            spPt, lvl, 0.0, $"{shortAgent}-SD-Z1-{s + 1:00}",
                            $"Cross-Zone 1 Smoke Detector ({calc.AgentDisplayName}) | {rm.RoomName}", runTag) != null)
                            report.SmokeDetectorsPlaced++;
                    }

                    var hdPts = EnsureMinimumDetectorPoints(sdGrid.Points, rm, calc.HeatDetectorCount, offsetMm: +450.0);
                    for (int h = 0; h < hdPts.Count; h++)
                    {
                        XYZ hpPt = new XYZ(RevitUnitHelper.MmToFeet(hdPts[h].X), RevitUnitHelper.MmToFeet(hdPts[h].Y), RevitUnitHelper.MmToFeet(roomCeilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.HeatDetector, profile.HeatDetectorFamily,
                            hpPt, lvl, 0.0, $"{shortAgent}-HD-Z2-{h + 1:00}",
                            $"Cross-Zone 2 Heat Detector ({calc.AgentDisplayName}) | {rm.RoomName}", runTag) != null)
                            report.HeatDetectorsPlaced++;
                    }

                    // 5) لوحة الإطفاء الغازي (GRCP) + مفتاح الإطلاق اليدوي والإلغاء (Manual Release & Abort @ 1.40m) + سرينة التحذير (@ 2.20m) بجوار باب الغرفة!
                    MepDoorModel roomDoor = levelDoors
                        .Where(d0 => rm.OuterBoundary.DistanceToEdgesMm(d0.LocationMm.To2D()) < 900.0)
                        .OrderBy(d0 => rm.OuterBoundary.DistanceToEdgesMm(d0.LocationMm.To2D()))
                        .FirstOrDefault();

                    MepPt2D doorBaseMm = roomDoor != null
                        ? new MepPt2D(roomDoor.LocationMm.X + 650.0, roomDoor.LocationMm.Y)
                        : new MepPt2D(minX + 600.0, maxY - 120.0);

                    // لوحة الإطفاء الغازي GRCP @ 1.50m
                    XYZ panelPt = new XYZ(RevitUnitHelper.MmToFeet(doorBaseMm.X), RevitUnitHelper.MmToFeet(doorBaseMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 1500.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.GasReleasingPanel, "",
                        panelPt, lvl, 0.0, $"{shortAgent}-GRCP",
                        $"{calc.ReleasingPanelSpec} | {rm.RoomName}", runTag) != null)
                        report.PanelsAndStationsPlaced++;

                    // مفتاح الإطلاق اليدوي + الإلغاء (Manual Release + Abort) @ 1.40m
                    XYZ mrsPt = new XYZ(RevitUnitHelper.MmToFeet(doorBaseMm.X + 520.0), RevitUnitHelper.MmToFeet(doorBaseMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 1400.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.ManualReleaseAbort, "",
                        mrsPt, lvl, 0.0, $"{shortAgent}-MRS/ABT",
                        $"Manual Release & Abort Switch @ 1.40m ({calc.AgentDisplayName}) | {rm.RoomName}", runTag) != null)
                        report.PanelsAndStationsPlaced++;

                    // سرينة ولافتة إخلاء تحذيرية (Evacuate Horn/Strobe) @ 2.20m
                    XYZ hornPt = new XYZ(RevitUnitHelper.MmToFeet(doorBaseMm.X + 260.0), RevitUnitHelper.MmToFeet(doorBaseMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 2200.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.HornStrobeSiren, profile.HornStrobeSirenFamily,
                        hornPt, lvl, 0.0, $"{shortAgent}-EVAC",
                        $"Gas Pre-Discharge Warning Horn/Strobe @ 2.20m ({calc.AgentDisplayName}) | {rm.RoomName}", runTag) != null)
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
                report.Notes.Add("لم يتم اختيار أي غرفة لنظام CO2 أو FM-200 أو Novec 1230 — اختر النظام للغرفة المطلوبة من الجدول أولاً.");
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

        private static List<MepPt2D> EnsureMinimumDetectorPoints(List<MepPt2D> basePts, MepRoomModel rm, int minCount, double offsetMm)
        {
            var res = new List<MepPt2D>();
            var ctr = rm.OuterBoundary.GetCentroid();
            if (basePts != null && basePts.Count >= minCount)
            {
                foreach (var p in basePts)
                {
                    var shifted = new MepPt2D(p.X + offsetMm, p.Y);
                    res.Add(rm.OuterBoundary.ContainsPoint(shifted) ? shifted : p);
                }
                return res;
            }

            rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
            double w = x2 - x1, h = y2 - y1;
            for (int i = 0; i < Math.Max(1, minCount); i++)
            {
                double frac = (i + 0.5) / Math.Max(1, minCount);
                MepPt2D pt = w >= h
                    ? new MepPt2D(x1 + w * frac, ctr.Y + offsetMm * 0.5)
                    : new MepPt2D(ctr.X + offsetMm * 0.5, y1 + h * frac);
                res.Add(rm.OuterBoundary.ContainsPoint(pt) ? pt : ctr);
            }
            return res;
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
            sb.AppendLine("<!DOCTYPE html><html lang='ar' dir='rtl'><head><meta charset='utf-8'/>");
            sb.AppendLine("<title>MEP AUTO BIM — Gaseous Fire Suppression Engineering Report</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',Tahoma,Arial,sans-serif;background:#f4f6f9;color:#1e293b;margin:0;padding:24px;}");
            sb.AppendLine(".wrap{max-width:1050px;margin:auto;background:#fff;padding:28px 32px;border-radius:10px;box-shadow:0 4px 18px rgba(0,0,0,.08);}");
            sb.AppendLine("h1{color:#0f172a;margin:0 0 6px;font-size:22px;} .sub{color:#475569;font-size:13px;margin-bottom:20px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;margin:14px 0 22px;font-size:13px;}");
            sb.AppendLine("th{background:#1e293b;color:#fff;padding:9px 8px;text-align:center;border:1px solid #334155;}");
            sb.AppendLine("td{padding:8px;border:1px solid #cbd5e1;text-align:center;} tr:nth-child(even){background:#f8fafc;}");
            sb.AppendLine(".card{border:1px solid #cbd5e1;border-right:5px solid #9333ea;border-radius:6px;padding:14px 16px;margin-bottom:14px;background:#faf5ff;}");
            sb.AppendLine(".card h3{margin:0 0 8px;color:#581c87;font-size:15px;} .meta{font-size:12.5px;line-height:1.7;color:#334155;}");
            sb.AppendLine(".foot{margin-top:22px;padding-top:12px;border-top:1px solid #cbd5e1;font-size:12px;color:#64748b;display:flex;justify-content:space-between;}");
            sb.AppendLine("@media print{body{background:#fff;padding:0;}.wrap{box-shadow:none;}}");
            sb.AppendLine("</style></head><body><div class='wrap'>");
            sb.AppendLine("<h1>تقرير التصميم الهندسي لأنظمة الإطفاء الغازية (CO2 / FM-200 / Novec 1230)</h1>");
            sb.AppendLine($"<div class='sub'>MEP AUTO BIM for Revit v{LicenseConfig.CurrentVersion}  |  {LicenseConfig.PreparedByCredit}  |  تاريخ الإصدار: {DateTime.Now:yyyy-MM-dd HH:mm}</div>");

            sb.AppendLine("<table><thead><tr>");
            sb.AppendLine("<th>الدور</th><th>الغرفة</th><th>النظام والكود</th><th>المساحة (m²)</th><th>الارتفاع (m)</th><th>الحجم (m³)</th>");
            sb.AppendLine("<th>التركيز %</th><th>كمية الغاز (kg)</th><th>الأسطوانات</th><th>النوزلات (360°)</th><th>أقطار المواسير</th><th>كواشف Cross-Zone</th>");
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
                sb.AppendLine($"<td>{cylTxt}</td><td>{r.NozzleCount}</td><td>Header DN{r.HeaderPipeDnMm:0} / Br DN{r.BranchPipeDnMm:0}</td>");
                sb.AppendLine($"<td>{r.SmokeDetectorCount} SD + {r.HeatDetectorCount} HD</td>");
                sb.AppendLine("</tr>");
            }
            sb.AppendLine("</tbody></table>");

            sb.AppendLine("<h2 style='font-size:17px;color:#0f172a;'>تفاصيل التركيب ولوحات الإنذار لكل غرفة (Installation & Panel Specs)</h2>");
            foreach (var r in calcs)
            {
                sb.AppendLine("<div class='card'>");
                sb.AppendLine($"<h3>{Esc(r.LevelName)} — {Esc(r.RoomName)} ({Esc(r.AgentDisplayName)})</h3>");
                sb.AppendLine("<div class='meta'>");
                sb.AppendLine($"<b>• زمن التفريغ القياسي:</b> {r.DischargeTimeSec} ثانية  |  <b>لوحة الإطفاء:</b> {Esc(r.ReleasingPanelSpec)}<br/>");
                sb.AppendLine($"<b>• ملحقات الإنذار والتحكم:</b> {r.SmokeDetectorCount} كاشف دخان (Zone 1) + {r.HeatDetectorCount} كاشف حرارة (Zone 2) + 1 مفتاح إطلاق يدوي (Manual Release @ 1.40m) + 1 مفتاح إلغاء (Abort @ 1.40m) + 1 سرينة وفلاشر تحذير إخلاء (@ 2.20m) + إغلاق دامبرات التكييف FSD.<br/>");
                sb.AppendLine($"<b>• طريقة التركيب واشتراطات الاستلام:</b> {Esc(r.InstallationNotesAr)}");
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
