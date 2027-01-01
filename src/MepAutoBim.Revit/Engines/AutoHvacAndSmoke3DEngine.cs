using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class Hvac3DOptions
    {
        public bool UseThreeLevelTreeDistribution { get; set; } = true; // Main Trunk -> Sub-Mains every X m -> Left & Right Branches
        public double SubMainSpacingM { get; set; } = 14.0;             // كل 14 متر يأخذ صاج فرعي Sub-Main ويوزّع منه يمين وشمال
        public double MaxMainVelocityMs { get; set; } = 6.5;
        public double MaxSmokeVelocityMs { get; set; } = 10.0;
        public double MaxDuctWidthMm { get; set; } = 1400.0;
        public double MaxDuctHeightMm { get; set; } = 400.0;
        public double MaxAspectRatio { get; set; } = 4.0;
        public double DuctClearanceAboveCeilingMm { get; set; } = 420.0;
        public double TargetCfmPerDiffuser { get; set; } = 450.0;
        public double TargetCfmPerSmokeGrille { get; set; } = 1000.0;
        public bool AutoInsertFsdAtFireWalls { get; set; } = true;
        public bool PlaceTakeOffAndVcd { get; set; } = true;
        public double EspSafetyPercent { get; set; } = 15.0;
    }

    public class Hvac3DReport
    {
        public string ModeLabel { get; set; } = "HVAC 3D";
        public string RunTag { get; set; } = "";
        public int LevelsProcessed { get; set; }
        public int SubMainsCreated { get; set; }
        public int RoomsServed { get; set; }
        public int TerminalsPlaced { get; set; }
        public double TotalCfm { get; set; }
        public int DuctsCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int TakeoffsCreated { get; set; }
        public int VcdPlaced { get; set; }
        public int FsdPlaced { get; set; }
        public int FansPlaced { get; set; }
        public double EstimatedEspPa { get; set; }
        public double EstimatedEspInWg => EstimatedEspPa / 249.0889;
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"النظام: {ModeLabel}  |  التشغيل: {RunTag}\n" +
                $"• الأدوار: {LevelsProcessed}  |  الغرف: {RoomsServed}  |  الخطوط الفرعية (Sub-Mains): {SubMainsCreated}\n" +
                $"• المخارج (Diffusers / Grilles): {TerminalsPlaced}  |  إجمالي التدفق: {TotalCfm:0} CFM\n" +
                $"• مقاطع الصاج (Duct.Create): {DuctsCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مساليب={TransitionsCreated} | 45° Take-Off={TakeoffsCreated}\n" +
                $"• الدامبرات والمعدات: VCD={VcdPlaced} | FSD (جدران الحريق)={FsdPlaced} | مراوح SEF={FansPlaced}\n" +
                $"• الضغط الاستاتيكي المحسوب (ESP): {EstimatedEspPa:0} Pa ({EstimatedEspInWg:0.00} in.wg)";
            if (CreatedSheets.Count > 0)
                msg += "\n• الشيتات المستقلة المنشأة:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    /// <summary>
    /// محرك التكييف والتهوية وسحب الدخان ثلاثي الأبعاد (v1.4.0):
    /// • توزيع هرمي هندسي (رئيسي Main Trunk → فرعي Sub-Main كل X متر → تفريعات يمين وشمال للمخارج)
    /// • استخدام الفاميليز القياسية المدمجة + عزل كل تشغيل في شيت مستقل!
    /// </summary>
    public static class AutoHvacAndSmoke3DEngine
    {
        public static Hvac3DReport BuildHvac3DNetwork(
            Document doc,
            XYZ ahuOrRiserPtFeet,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsWithAch,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new Hvac3DReport
            {
                ModeLabel = "HVAC Supply & Ventilation 3D (Main → Sub-Main → L/R Branches)",
                RunTag = runSession != null ? runSession.RunTag : "HV-DIRECT"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("لا توجد أدوار معلّمة في تابة Arch.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType sysType = ResolveMechSystemType(doc, profile.HvacSupplySystemName, MEPSystemClassification.SupplyAir, "supply", "fresh");

            if (ductType == null || sysType == null)
            {
                report.Notes.Add("لم يتم العثور على Rectangular DuctType أو Supply MechanicalSystemType في المشروع.");
                return report;
            }

            var rtCheck = RevitFamilyCatalogHelper.CheckDuctRoutingPreferences(doc, ductType.Name);
            if (!rtCheck.IsComplete)
                report.Notes.Add($"تنبيه Routing Preferences ({ductType.Name}): {rtCheck.SummaryText}");

            var achOverrides = new Dictionary<long, double>();
            if (editedRoomsWithAch != null)
            {
                foreach (var er in editedRoomsWithAch)
                    achOverrides[er.SourceElementId] = er.SuggestedAch;
            }

            double worstFloorEspPa = 0.0;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId && w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();

                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                double ductZMm = floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm;
                double ductZFt = RevitUnitHelper.MmToFeet(ductZMm);

                var floorTerminals = new List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)>();
                foreach (var rm in levelRooms)
                {
                    if (achOverrides.TryGetValue(rm.SourceElementId, out double customAch))
                        rm.SuggestedAch = customAch;

                    if (rm.SuggestedAch <= 0.1 || rm.Activity == RoomActivityKind.StairEnclosure)
                        continue;

                    double roomCfm = Math.Max(50.0, rm.CalculatedCfm);
                    int targetCount = Math.Max(1, (int)Math.Ceiling(roomCfm / Math.Max(100.0, opts.TargetCfmPerDiffuser)));
                    double maxSpM = Math.Max(2.5, Math.Min(4.8, Math.Sqrt(rm.AreaM2 / targetCount)));

                    var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSpM, maxSpM, levelCols, 300.0);
                    int placedInRoom = Math.Max(1, grid.Points.Count);
                    double cfmEach = roomCfm / placedInRoom;
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                    report.RoomsServed++;
                    report.TotalCfm += roomCfm;

                    foreach (var pt in grid.Points)
                    {
                        floorTerminals.Add((pt, ceilZMm, cfmEach, rm.RoomName));
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SupplyDiffuser, profile.SupplyDiffuserFamily,
                            tPt, lvl, 0.0, $"SCD-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"{rm.RoomName} | ACH={rm.SuggestedAch:0.0} | {cfmEach:0} CFM",
                            report.RunTag, flowCfm: cfmEach) != null)
                            report.TerminalsPlaced++;
                    }
                }

                if (floorTerminals.Count > 0)
                {
                    double floorEsp = BuildThreeLevelDuctTreeForLevel(
                        doc, floorView, lvl, ductType.Id, sysType.Id,
                        ahuOrRiserPtFeet, ductZFt, floorTerminals, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: false, fp.LevelName, report);
                    if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        public static Hvac3DReport BuildSmokeExtract3DNetwork(
            Document doc,
            XYZ fanLocationFeet,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new Hvac3DReport
            {
                ModeLabel = "Smoke Extract 3D (SEF → Sub-Mains → L/R Branches + VCD + FSD)",
                RunTag = runSession != null ? runSession.RunTag : "SM-DIRECT"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("لا توجد أدوار معلّمة في تابة Arch.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType sysType = ResolveMechSystemType(doc, profile.SmokeExtractSystemName, MEPSystemClassification.ExhaustAir, "smoke", "exhaust");

            if (ductType == null || sysType == null)
            {
                report.Notes.Add("لم يتم العثور على DuctType أو Exhaust/Smoke MechanicalSystemType في المشروع.");
                return report;
            }

            double worstFloorEspPa = 0.0;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var smokeZones = levelRooms.Where(r0 =>
                    r0.Activity == RoomActivityKind.Parking ||
                    r0.Activity == RoomActivityKind.Corridor ||
                    r0.Activity == RoomActivityKind.Lobby ||
                    r0.Activity == RoomActivityKind.RetailOrHall ||
                    r0.AreaM2 >= 60.0).ToList();
                if (smokeZones.Count == 0) smokeZones = levelRooms;

                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId && w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();

                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = smokeZones.Count > 0 ? smokeZones.Average(r0 => r0.CeilingHeightMm) : 3200.0;
                double ductZMm = floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm;
                double ductZFt = RevitUnitHelper.MmToFeet(ductZMm);

                var smokeGrilles = new List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)>();
                foreach (var rm in smokeZones)
                {
                    double smokeAch = rm.Activity == RoomActivityKind.Parking ? 10.0 : Math.Max(6.0, rm.SuggestedAch);
                    double zoneCfm = Math.Max(400.0, (rm.AreaM2 * (rm.CeilingHeightMm / 1000.0) * smokeAch / 3600.0) * 2118.88);
                    int gCount = Math.Max(1, (int)Math.Ceiling(zoneCfm / Math.Max(250.0, opts.TargetCfmPerSmokeGrille)));
                    double spM = Math.Max(4.0, Math.Min(9.0, Math.Sqrt(rm.AreaM2 / gCount)));

                    var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, levelCols, 350.0);
                    int actualCnt = Math.Max(1, grid.Points.Count);
                    double cfmEach = zoneCfm / actualCnt;
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                    report.RoomsServed++;
                    report.TotalCfm += zoneCfm;

                    foreach (var pt in grid.Points)
                    {
                        smokeGrilles.Add((pt, ceilZMm, cfmEach, rm.RoomName));
                        XYZ gPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SmokeGrille, profile.SmokeGrilleFamily,
                            gPt, lvl, 0.0, $"SMG-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"Smoke Extract | {rm.RoomName} | {smokeAch:0} ACH | {cfmEach:0} CFM",
                            report.RunTag, flowCfm: cfmEach) != null)
                            report.TerminalsPlaced++;
                    }
                }

                if (smokeGrilles.Count > 0)
                {
                    XYZ fanPt = new XYZ(fanLocationFeet.X, fanLocationFeet.Y, ductZFt);
                    double floorCfm = smokeGrilles.Sum(g0 => g0.Cfm);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.SmokeFanSef, profile.SmokeFanSefFamily,
                        fanPt, lvl, 0.0, $"SEF-{fp.LevelName}-01",
                        $"Smoke Extract Fan | {floorCfm:0} CFM", report.RunTag) != null)
                        report.FansPlaced++;

                    double floorEsp = BuildThreeLevelDuctTreeForLevel(
                        doc, floorView, lvl, ductType.Id, sysType.Id,
                        fanLocationFeet, ductZFt, smokeGrilles, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: true, fp.LevelName, report);
                    if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        /// <summary>
        /// التوزيع الهرمي ثلاثي المستويات للصاج:
        /// Level 1 (Main Trunk) -> Level 2 (Sub-Mains كل SubMainSpacingM) -> Level 3 (Left & Right Terminal Branches + VCD + FSD)
        /// </summary>
        private static double BuildThreeLevelDuctTreeForLevel(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            XYZ anchorPtFt,
            double ductZFt,
            List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)> terminals,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            string levelName,
            Hvac3DReport report)
        {
            double maxVel = isSmoke ? opts.MaxSmokeVelocityMs : opts.MaxMainVelocityMs;
            double maxW = isSmoke ? Math.Max(1600.0, opts.MaxDuctWidthMm) : opts.MaxDuctWidthMm;
            double maxH = opts.MaxDuctHeightMm;
            string runTag = report.RunTag;

            double minXMm = terminals.Min(t0 => t0.PtMm.X);
            double maxXMm = terminals.Max(t0 => t0.PtMm.X);
            double spanXMm = Math.Max(1000.0, maxXMm - minXMm);
            double subSpaceMm = Math.Max(6000.0, opts.SubMainSpacingM * 1000.0);

            int bayCount = opts.UseThreeLevelTreeDistribution
                ? Math.Max(1, (int)Math.Ceiling(spanXMm / subSpaceMm))
                : 1;
            double bayWMm = spanXMm / bayCount;

            double anchorXMm = RevitUnitHelper.FeetToMm(anchorPtFt.X);
            double anchorYMm = RevitUnitHelper.FeetToMm(anchorPtFt.Y);

            var bayGroups = new List<(double SubXMm, List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)> Terms)>();
            for (int b = 0; b < bayCount; b++)
            {
                double bx0 = minXMm + b * bayWMm;
                double bx1 = (b == bayCount - 1) ? (maxXMm + 10.0) : (bx0 + bayWMm);
                var inBay = terminals.Where(t0 => t0.PtMm.X >= bx0 - 1.0 && t0.PtMm.X < bx1).ToList();
                if (inBay.Count == 0) continue;
                double sx = bayCount == 1 ? anchorXMm : (bx0 + bx1) * 0.5;
                bayGroups.Add((sx, inBay));
            }
            bayGroups = bayGroups.OrderBy(g0 => Math.Abs(g0.SubXMm - anchorXMm)).ToList();

            double remTotalCfm = terminals.Sum(t0 => t0.Cfm);
            XYZ trunkCursor = new XYZ(anchorPtFt.X, anchorPtFt.Y, ductZFt);
            Duct prevTrunk = null;
            double prevTrunkW = 0.0, prevTrunkH = 0.0;

            double straightFrictionPa = 0.0;
            double sumVel = 0.0;
            int velSamples = 0;
            int localElbows = 0, localTrans = 0, localTakeoffs = 0;

            foreach (var bay in bayGroups)
            {
                double subXFt = RevitUnitHelper.MmToFeet(bay.SubXMm);
                XYZ trunkNode = new XYZ(subXFt, anchorPtFt.Y, ductZFt);

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remTotalCfm), maxVel, maxW, maxH, opts.MaxAspectRatio,
                    out double tW, out double tH, out double tVel, out double tDp);

                if (trunkCursor.DistanceTo(trunkNode) > RevitUnitHelper.MmToFeet(180.0))
                {
                    Duct td = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, trunkCursor, trunkNode, tW, tH, runTag, $"Main Trunk {tW:0}x{tH:0}");
                    if (td != null)
                    {
                        report.DuctsCreated++;
                        straightFrictionPa += RevitUnitHelper.FeetToMeters(trunkCursor.DistanceTo(trunkNode)) * tDp;
                        sumVel += tVel; velSamples++;

                        if (prevTrunk != null)
                        {
                            if (Math.Abs(tW - prevTrunkW) > 10.0 || Math.Abs(tH - prevTrunkH) > 10.0)
                            {
                                if (TryConnectDuctTransition(doc, prevTrunk, td)) { report.TransitionsCreated++; localTrans++; }
                            }
                            else if (TryConnectDuctElbow(doc, prevTrunk, td))
                            {
                                report.ElbowsCreated++; localElbows++;
                            }
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, trunkCursor, trunkNode, tW, tH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                        prevTrunk = td;
                        prevTrunkW = tW;
                        prevTrunkH = tH;
                        trunkCursor = trunkNode;
                    }
                }

                // Level 2: Sub-Main عمودي (اتجاه Y) يتفرع من الـ Main Trunk ويغذي المخارج يمين وشمال
                report.SubMainsCreated++;
                var sortedY = bay.Terms.OrderBy(t0 => t0.PtMm.Y).ToList();
                var rows = new List<List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)>>();
                foreach (var it in sortedY)
                {
                    if (rows.Count == 0 || Math.Abs(it.PtMm.Y - rows[rows.Count - 1][0].PtMm.Y) > 1400.0)
                        rows.Add(new List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)> { it });
                    else
                        rows[rows.Count - 1].Add(it);
                }

                var rowsUp = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) >= anchorYMm).OrderBy(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();
                var rowsDown = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) < anchorYMm).OrderByDescending(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();

                foreach (var dirRows in new[] { rowsUp, rowsDown })
                {
                    if (dirRows.Count == 0) continue;
                    double remSubCfm = dirRows.Sum(r0 => r0.Sum(x0 => x0.Cfm));
                    XYZ subCursor = trunkNode;
                    Duct prevSubDuct = null;
                    double prevSubW = 0.0, prevSubH = 0.0;

                    foreach (var row in dirRows)
                    {
                        double rowYMm = row.Average(r0 => r0.PtMm.Y);
                        double rowYFt = RevitUnitHelper.MmToFeet(rowYMm);
                        XYZ subNode = new XYZ(subXFt, rowYFt, ductZFt);

                        EngineeringCodeCore.SizeRectangularDuct(
                            Math.Max(100.0, remSubCfm), maxVel * 0.90, maxW, maxH, opts.MaxAspectRatio,
                            out double sW, out double sH, out double sVel, out double sDp);

                        Duct curSubDuct = prevSubDuct;
                        if (subCursor.DistanceTo(subNode) > RevitUnitHelper.MmToFeet(180.0))
                        {
                            Duct sd = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, subCursor, subNode, sW, sH, runTag, $"Sub-Main {sW:0}x{sH:0}");
                            if (sd != null)
                            {
                                report.DuctsCreated++;
                                straightFrictionPa += RevitUnitHelper.FeetToMeters(subCursor.DistanceTo(subNode)) * sDp;
                                sumVel += sVel; velSamples++;

                                if (prevSubDuct != null)
                                {
                                    if (Math.Abs(sW - prevSubW) > 10.0 || Math.Abs(sH - prevSubH) > 10.0)
                                    {
                                        if (TryConnectDuctTransition(doc, prevSubDuct, sd)) { report.TransitionsCreated++; localTrans++; }
                                    }
                                    else if (TryConnectDuctElbow(doc, prevSubDuct, sd))
                                    {
                                        report.ElbowsCreated++; localElbows++;
                                    }
                                }
                                else if (prevTrunk != null && TryConnectDuctTakeoff(doc, prevTrunk, sd))
                                {
                                    report.TakeoffsCreated++; localTakeoffs++;
                                }

                                if (opts.AutoInsertFsdAtFireWalls)
                                    DetectAndInsertFsdOnCrossing(doc, floorView, lvl, subCursor, subNode, sW, sH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                                curSubDuct = sd;
                                prevSubDuct = sd;
                                prevSubW = sW;
                                prevSubH = sH;
                                subCursor = subNode;
                            }
                        }

                        // Level 3: تفريعات يمين وشمال من الـ Sub-Main إلى المخارج + 45° Take-Off + VCD
                        var rightSide = row.Where(x0 => x0.PtMm.X >= bay.SubXMm).OrderBy(x0 => x0.PtMm.X).ToList();
                        var leftSide = row.Where(x0 => x0.PtMm.X < bay.SubXMm).OrderByDescending(x0 => x0.PtMm.X).ToList();

                        foreach (var side in new[] { rightSide, leftSide })
                        {
                            if (side.Count == 0) continue;
                            double remBrCfm = side.Sum(x0 => x0.Cfm);
                            XYZ brCursor = subNode;
                            Duct prevBr = null;
                            double prevBrW = 0.0, prevBrH = 0.0;

                            for (int i = 0; i < side.Count; i++)
                            {
                                var term = side[i];
                                XYZ termAbove = new XYZ(RevitUnitHelper.MmToFeet(term.PtMm.X), rowYFt, ductZFt);

                                EngineeringCodeCore.SizeRectangularDuct(
                                    Math.Max(100.0, remBrCfm), maxVel * 0.78, maxW, maxH, opts.MaxAspectRatio,
                                    out double bW, out double bH, out double bVel, out double bDp);

                                if (brCursor.DistanceTo(termAbove) > RevitUnitHelper.MmToFeet(180.0))
                                {
                                    Duct bd = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, brCursor, termAbove, bW, bH, runTag, $"Branch {bW:0}x{bH:0}");
                                    if (bd != null)
                                    {
                                        report.DuctsCreated++;
                                        straightFrictionPa += RevitUnitHelper.FeetToMeters(brCursor.DistanceTo(termAbove)) * bDp;
                                        sumVel += bVel; velSamples++;

                                        if (i == 0 && curSubDuct != null && opts.PlaceTakeOffAndVcd)
                                        {
                                            if (TryConnectDuctTakeoff(doc, curSubDuct, bd)) { report.TakeoffsCreated++; localTakeoffs++; }
                                            XYZ vcdPt = brCursor + (termAbove - brCursor).Normalize() * RevitUnitHelper.MmToFeet(Math.Min(350.0, RevitUnitHelper.FeetToMm(brCursor.DistanceTo(termAbove)) * 0.4));
                                            double ang = Math.Atan2(termAbove.Y - brCursor.Y, termAbove.X - brCursor.X);
                                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                                doc, floorView, StandardMepFamilyKind.VolumeDamperVcd, profile.VolumeDamperVcdFamily,
                                                vcdPt, lvl, ang, $"VCD-{levelName}-{report.VcdPlaced + 1:00}",
                                                $"Branch Volume Damper | {bW:0}x{bH:0}", runTag,
                                                overrideWidthMm: bW, overrideDepthMm: bH) != null)
                                                report.VcdPlaced++;
                                        }
                                        else if (prevBr != null)
                                        {
                                            if (Math.Abs(bW - prevBrW) > 10.0 || Math.Abs(bH - prevBrH) > 10.0)
                                            {
                                                if (TryConnectDuctTransition(doc, prevBr, bd)) { report.TransitionsCreated++; localTrans++; }
                                            }
                                            else if (TryConnectDuctElbow(doc, prevBr, bd))
                                            {
                                                report.ElbowsCreated++; localElbows++;
                                            }
                                        }

                                        if (opts.AutoInsertFsdAtFireWalls)
                                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, brCursor, termAbove, bW, bH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                                        prevBr = bd;
                                        prevBrW = bW;
                                        prevBrH = bH;
                                        brCursor = termAbove;
                                    }
                                }

                                remBrCfm = Math.Max(50.0, remBrCfm - term.Cfm);
                            }
                        }

                        remSubCfm = Math.Max(50.0, remSubCfm - row.Sum(r0 => r0.Cfm));
                    }
                }

                remTotalCfm = Math.Max(50.0, remTotalCfm - bay.Terms.Sum(t0 => t0.Cfm));
            }

            double avgVel = velSamples > 0 ? (sumVel / velSamples) : maxVel * 0.75;
            double dynP = 0.5 * 1.2 * avgVel * avgVel;
            double fittingsPa = (localElbows * 0.25 + localTrans * 0.15 + localTakeoffs * 0.35) * dynP;
            double accPa = isSmoke ? 130.0 : 115.0;
            return (straightFrictionPa + fittingsPa + accPa) * (1.0 + Math.Max(0.0, opts.EspSafetyPercent) / 100.0);
        }

        private static void DetectAndInsertFsdOnCrossing(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            XYZ startFt,
            XYZ endFt,
            double ductWMm,
            double ductHMm,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            string levelName,
            Hvac3DReport report)
        {
            if (fireWalls == null || fireWalls.Count == 0) return;

            var s2 = RevitUnitHelper.ToPt2DMm(startFt);
            var e2 = RevitUnitHelper.ToPt2DMm(endFt);
            double ductAng = Math.Atan2(endFt.Y - startFt.Y, endFt.X - startFt.X);
            double zFt = (startFt.Z + endFt.Z) * 0.5;

            foreach (var fw in fireWalls)
            {
                if (!EngineeringCodeCore.TryIntersectSegments2D(s2, e2, fw.StartMm, fw.EndMm, out MepPt2D hit))
                    continue;
                if (placedFsdPtsMm.Any(p0 => p0.DistanceTo(hit) < 350.0))
                    continue;

                placedFsdPtsMm.Add(hit);
                XYZ hitXyz = new XYZ(RevitUnitHelper.MmToFeet(hit.X), RevitUnitHelper.MmToFeet(hit.Y), zFt);
                string comment = $"Auto FSD @ Fire Wall ({fw.WallTypeName} | {fw.FireRatingHours:0.#}HR) | {ductWMm:0}x{ductHMm:0}";
                if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                    doc, floorView, StandardMepFamilyKind.FireSmokeDamperFsd, profile.FireSmokeDamperFsdFamily,
                    hitXyz, lvl, ductAng, $"FSD-{levelName}-{report.FsdPlaced + 1:00}", comment,
                    report.RunTag, overrideWidthMm: ductWMm, overrideDepthMm: ductHMm) != null)
                    report.FsdPlaced++;
            }
        }

        private static Duct CreateRectDuctSafe(
            Document doc, ElementId mechSysId, ElementId ductTypeId, ElementId levelId,
            XYZ p1, XYZ p2, double widthMm, double heightMm, string runTag, string comment)
        {
            if (p1.DistanceTo(p2) < RevitUnitHelper.MmToFeet(40.0)) return null;
            try
            {
                Duct d = Duct.Create(doc, mechSysId, ductTypeId, levelId, p1, p2);
                Parameter pw = d.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter ph = d.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(widthMm));
                if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(heightMm));
                AutoSheetAndViewManager.StampElementRunTag(d, runTag, comment);
                return d;
            }
            catch { return null; }
        }

        private static bool TryConnectDuctElbow(Document doc, Duct d1, Duct d2)
        {
            try
            {
                GetClosestConnectors(d1, d2, out Connector c1, out Connector c2);
                if (c1 == null || c2 == null || c1.IsConnected || c2.IsConnected) return false;
                doc.Create.NewElbowFitting(c1, c2);
                return true;
            }
            catch { return false; }
        }

        private static bool TryConnectDuctTransition(Document doc, Duct d1, Duct d2)
        {
            try
            {
                GetClosestConnectors(d1, d2, out Connector c1, out Connector c2);
                if (c1 == null || c2 == null || c1.IsConnected || c2.IsConnected) return false;
                doc.Create.NewTransitionFitting(c1, c2);
                return true;
            }
            catch { return false; }
        }

        private static bool TryConnectDuctTakeoff(Document doc, Duct mainDuct, Duct branchDuct)
        {
            try
            {
                GetClosestConnectors(mainDuct, branchDuct, out _, out Connector brConn);
                if (brConn == null || brConn.IsConnected) return false;
                doc.Create.NewTakeoffFitting(brConn, mainDuct);
                return true;
            }
            catch { return false; }
        }

        private static void GetClosestConnectors(MEPCurve m1, MEPCurve m2, out Connector best1, out Connector best2)
        {
            best1 = null; best2 = null;
            double minD = double.MaxValue;
            foreach (Connector c1 in m1.ConnectorManager.Connectors)
            {
                foreach (Connector c2 in m2.ConnectorManager.Connectors)
                {
                    double d = c1.Origin.DistanceTo(c2.Origin);
                    if (d < minD) { minD = d; best1 = c1; best2 = c2; }
                }
            }
        }

        private static DuctType ResolveDuctType(Document doc, string preferredName)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>().ToList();
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.Shape == ConnectorProfileType.Rectangular) ?? all.FirstOrDefault();
        }

        private static MechanicalSystemType ResolveMechSystemType(
            Document doc, string preferredName, MEPSystemClassification cls, params string[] keywords)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<MechanicalSystemType>().ToList();
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            foreach (string kw in keywords)
            {
                var hit = all.FirstOrDefault(x0 => x0.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                if (hit != null) return hit;
            }
            return all.FirstOrDefault(x0 => x0.SystemClassification == cls) ?? all.FirstOrDefault();
        }
    }
}
