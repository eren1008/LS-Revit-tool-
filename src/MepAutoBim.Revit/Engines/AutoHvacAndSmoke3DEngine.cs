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
    public enum TerminalConnectionMode
    {
        FlexDuct = 0,   // فليكسيبل تلقائي يربط الجريلة بالبرانش (الوضع الافتراضي)
        RigidDuct = 1   // صاج صلب مباشر (Rigid Drop + Elbow/Tee)
    }

    public class Hvac3DOptions
    {
        public bool UseThreeLevelTreeDistribution { get; set; } = true;
        public double SubMainSpacingM { get; set; } = 14.0;
        public double MaxMainVelocityMs { get; set; } = 6.5;
        public double MaxSmokeVelocityMs { get; set; } = 10.0;
        public double MaxDuctWidthMm { get; set; } = 1400.0;
        public double MaxDuctHeightMm { get; set; } = 400.0;
        public double MaxAspectRatio { get; set; } = 4.0;
        public double DuctClearanceAboveCeilingMm { get; set; } = 680.0; // مسافة مريحة فوق السقف للفليكسيبل والـ Drops
        public double TargetCfmPerDiffuser { get; set; } = 450.0;
        public double TargetCfmPerSmokeGrille { get; set; } = 1000.0;
        public bool AutoInsertFsdAtFireWalls { get; set; } = true;

        // خيارات المستخدم الصريحة (v1.5.0):
        public TerminalConnectionMode TerminalConnection { get; set; } = TerminalConnectionMode.FlexDuct; // فليكسيبل افتراضياً
        public bool PlaceVolumeControlDamper { get; set; } = true;  // VCD مفعّل افتراضياً ويمكن إزالته بشكل مستقل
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
        public int TerminalsConnected { get; set; }
        public int FlexDuctsCreated { get; set; }
        public double TotalCfm { get; set; }
        public int DuctsCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int TeesOrTakeoffsCreated { get; set; }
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
                $"• المخارج (Diffusers / Grilles): {TerminalsPlaced} (مربوطة فعلياً: {TerminalsConnected} | فليكسيبل: {FlexDuctsCreated})\n" +
                $"• إجمالي التدفق: {TotalCfm:0} CFM  |  مقاطع الصاج (Duct.Create): {DuctsCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مساليب/Reducers={TransitionsCreated} | Tee/Take-Off={TeesOrTakeoffsCreated}\n" +
                $"• الدامبرات والمعدات: VCD={VcdPlaced} | FSD (جدران الحريق)={FsdPlaced} | مراوح SEF={FansPlaced}\n" +
                $"• الضغط الاستاتيكي المحسوب (ESP): {EstimatedEspPa:0} Pa ({EstimatedEspInWg:0.00} in.wg)";
            if (CreatedSheets.Count > 0)
                msg += "\n• الشيتات المستقلة المنشأة:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    internal class PlacedAirTerminalNode
    {
        public MepPt2D PtMm { get; set; }
        public double CeilZMm { get; set; }
        public double Cfm { get; set; }
        public string RoomTag { get; set; }
        public Element Element { get; set; }
        public Connector DuctConnector { get; set; }
        public XYZ TopConnectXyz { get; set; }
    }

    /// <summary>
    /// محرك التكييف والتهوية وسحب الدخان ثلاثي الأبعاد (v1.5.0 — مترابط 100%):
    /// • ربط الجريلات تلقائياً عبر فليكسيبل (FlexDuct.Create — افتراضي) أو صاج صلب (Rigid Drop) حسب اختيار المستخدم
    /// • Tee / Take-Off نظيفة خارج جدار الصاج الرئيسي (بدون تداخل على المحور!)
    /// • Reducers (Transitions) صحيحة بفجوة 180 مم بعد كل تفريعة
    /// • Volume Control Damper (VCD) مدمج داخل مسار الصاج (Inline) بنفس منسوب المحور وبخيار مستقل (مفعّل افتراضياً)!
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
            string connLbl = opts.TerminalConnection == TerminalConnectionMode.FlexDuct ? "Flex Duct" : "Rigid Duct";
            var report = new Hvac3DReport
            {
                ModeLabel = $"HVAC 3D ({connLbl} | VCD={(opts.PlaceVolumeControlDamper ? "ON" : "OFF")})",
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
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

            if (ductType == null || sysType == null)
            {
                report.Notes.Add("لم يتم العثور على Rectangular DuctType أو Supply MechanicalSystemType في المشروع.");
                return report;
            }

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
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId && w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();

                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                double ductZMm = floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm;
                double ductZFt = RevitUnitHelper.MmToFeet(ductZMm);

                var floorTerminals = new List<PlacedAirTerminalNode>();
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
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element termEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SupplyDiffuser, profile.SupplyDiffuserFamily,
                            tPt, lvl, 0.0, $"SCD-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"{rm.RoomName} | ACH={rm.SuggestedAch:0.0} | {cfmEach:0} CFM",
                            report.RunTag, flowCfm: cfmEach);
                        if (termEl != null)
                        {
                            report.TerminalsPlaced++;
                            Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(termEl, Domain.DomainHvac);
                            floorTerminals.Add(new PlacedAirTerminalNode
                            {
                                PtMm = pt,
                                CeilZMm = ceilZMm,
                                Cfm = cfmEach,
                                RoomTag = rm.RoomName,
                                Element = termEl,
                                DuctConnector = dConn,
                                TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                            });
                        }
                    }
                }

                if (floorTerminals.Count > 0)
                {
                    double floorEsp = BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, sysType.Id, flexType,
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
                ModeLabel = $"Smoke Extract 3D (VCD={(opts.PlaceVolumeControlDamper ? "ON" : "OFF")})",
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
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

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
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);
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

                var smokeGrilles = new List<PlacedAirTerminalNode>();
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
                        XYZ gPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element gEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SmokeGrille, profile.SmokeGrilleFamily,
                            gPt, lvl, 0.0, $"SMG-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"Smoke Extract | {rm.RoomName} | {smokeAch:0} ACH | {cfmEach:0} CFM",
                            report.RunTag, flowCfm: cfmEach);
                        if (gEl != null)
                        {
                            report.TerminalsPlaced++;
                            Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(gEl, Domain.DomainHvac);
                            smokeGrilles.Add(new PlacedAirTerminalNode
                            {
                                PtMm = pt,
                                CeilZMm = ceilZMm,
                                Cfm = cfmEach,
                                RoomTag = rm.RoomName,
                                Element = gEl,
                                DuctConnector = dConn,
                                TopConnectXyz = dConn != null ? dConn.Origin : (gPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                            });
                        }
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

                    // سحب الدخان يستخدم صاج صلب افتراضياً (أو حسب خيار المستخدم)
                    double floorEsp = BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, sysType.Id, flexType,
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

        private static double BuildConnectedThreeLevelDuctTree(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            DuctType ductType,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            XYZ anchorPtFt,
            double ductZFt,
            List<PlacedAirTerminalNode> terminals,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            string levelName,
            Hvac3DReport report)
        {
            ElementId ductTypeId = ductType.Id;
            MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, ductType);
            bool preferTap = MepNetworkConnectivityHelper.IsTapPreferred(ductType);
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

            var bayGroups = new List<(double SubXMm, List<PlacedAirTerminalNode> Terms)>();
            for (int b = 0; b < bayCount; b++)
            {
                double bx0 = minXMm + b * bayWMm;
                double bx1 = (b == bayCount - 1) ? (maxXMm + 10.0) : (bx0 + bayWMm);
                var inBay = terminals.Where(t0 => t0.PtMm.X >= bx0 - 1.0 && t0.PtMm.X < bx1).ToList();
                if (inBay.Count == 0) continue;
                double sx = bayCount == 1 ? anchorXMm : (bx0 + bx1) * 0.5;
                bayGroups.Add((sx, inBay));
            }

            var rightBays = bayGroups.Where(g0 => g0.SubXMm >= anchorXMm - 50.0).OrderBy(g0 => g0.SubXMm).ToList();
            var leftBays = bayGroups.Where(g0 => g0.SubXMm < anchorXMm - 50.0).OrderByDescending(g0 => g0.SubXMm).ToList();

            double straightFrictionPa = 0.0;
            double sumVel = 0.0;
            int velSamples = 0;
            double gapTransFt = RevitUnitHelper.MmToFeet(190.0);

            foreach (var dirPair in new[] { (SignX: 1.0, Bays: rightBays), (SignX: -1.0, Bays: leftBays) })
            {
                var bays = dirPair.Bays;
                if (bays.Count == 0) continue;
                double signX = dirPair.SignX;

                double remTotalCfm = bays.Sum(b0 => b0.Terms.Sum(t0 => t0.Cfm));
                Duct prevTrunk = null;
                double prevTrunkW = 0.0, prevTrunkH = 0.0;
                double prevXFt = anchorPtFt.X;

                for (int bIdx = 0; bIdx < bays.Count; bIdx++)
                {
                    var bay = bays[bIdx];
                    double subXFt = RevitUnitHelper.MmToFeet(bay.SubXMm);
                    bool isLastBay = (bIdx == bays.Count - 1);

                    EngineeringCodeCore.SizeRectangularDuct(
                        Math.Max(100.0, remTotalCfm), maxVel, maxW, maxH, opts.MaxAspectRatio,
                        out double tW, out double tH, out double tVel, out double tDp);

                    // مسلوب نظيف (Reducer) بفجوة 190 مم عند تغيّر مقاس الـ Main Trunk
                    double startXFt = prevXFt;
                    bool needsTrans = prevTrunk != null && (Math.Abs(tW - prevTrunkW) > 10.0 || Math.Abs(tH - prevTrunkH) > 10.0);
                    if (needsTrans && Math.Abs(subXFt - prevXFt) > gapTransFt * 2.2)
                        startXFt = prevXFt + signX * gapTransFt;

                    // تجهيز صفوف الـ Sub-Main أولاً لنعرف هل نهاية الـ Main Trunk تحتاج كوع 90° حقيقي أم Take-Off!
                    report.SubMainsCreated++;
                    var sortedY = bay.Terms.OrderBy(t0 => t0.PtMm.Y).ToList();
                    var rows = new List<List<PlacedAirTerminalNode>>();
                    foreach (var it in sortedY)
                    {
                        if (rows.Count == 0 || Math.Abs(it.PtMm.Y - rows[rows.Count - 1][0].PtMm.Y) > 1400.0)
                            rows.Add(new List<PlacedAirTerminalNode> { it });
                        else
                            rows[rows.Count - 1].Add(it);
                    }

                    var rowsUp = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) >= anchorYMm - 50.0).OrderBy(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();
                    var rowsDown = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) < anchorYMm - 50.0).OrderByDescending(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();

                    bool isSingleCornerElbow = isLastBay && ((rowsUp.Count > 0) ^ (rowsDown.Count > 0));
                    double cornerSetbackFt = RevitUnitHelper.MmToFeet(Math.Max(260.0, tW * 0.55));
                    double endXFt = isSingleCornerElbow
                        ? (subXFt - signX * cornerSetbackFt)
                        : (subXFt + signX * RevitUnitHelper.MmToFeet(Math.Max(320.0, tW * 0.6)));
                    if (signX * (endXFt - startXFt) < RevitUnitHelper.MmToFeet(200.0)) endXFt = subXFt;

                    XYZ pTrunk1 = new XYZ(startXFt, anchorPtFt.Y, ductZFt);
                    XYZ pTrunk2 = new XYZ(endXFt, anchorPtFt.Y, ductZFt);

                    Duct curTrunk = prevTrunk;
                    if (pTrunk1.DistanceTo(pTrunk2) > RevitUnitHelper.MmToFeet(180.0))
                    {
                        Duct td = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, pTrunk1, pTrunk2, tW, tH, runTag, $"Main Trunk {tW:0}x{tH:0}");
                        if (td != null)
                        {
                            report.DuctsCreated++;
                            straightFrictionPa += RevitUnitHelper.FeetToMeters(pTrunk1.DistanceTo(pTrunk2)) * tDp;
                            sumVel += tVel; velSamples++;

                            if (prevTrunk != null)
                            {
                                XYZ transMid = new XYZ((prevXFt + startXFt) * 0.5, anchorPtFt.Y, ductZFt);
                                if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevTrunk, td, transMid))
                                    report.TransitionsCreated++;
                            }

                            if (opts.AutoInsertFsdAtFireWalls)
                                DetectAndInsertFsdOnCrossing(doc, floorView, lvl, pTrunk1, pTrunk2, tW, tH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                            curTrunk = td;
                            prevTrunk = td;
                            prevTrunkW = tW;
                            prevTrunkH = tH;
                            prevXFt = endXFt;
                        }
                    }

                    XYZ trunkAnchorNode = new XYZ(subXFt, anchorPtFt.Y, ductZFt);
                    double halfTrunkWFt = RevitUnitHelper.MmToFeet(Math.Max(200.0, tW) * 0.5);

                    foreach (var subDir in new[] { (SignY: 1.0, Rows: rowsUp), (SignY: -1.0, Rows: rowsDown) })
                    {
                        if (subDir.Rows.Count == 0) continue;
                        double signY = subDir.SignY;

                        BuildConnectedSubMainDuctHalf(
                            doc, floorView, lvl, ductTypeId, mechSysTypeId, flexType, preferTap,
                            curTrunk, trunkAnchorNode, halfTrunkWFt, signY, bay.SubXMm, subDir.Rows,
                            isSingleCornerElbow,
                            fireWalls, placedFsdPtsMm, profile, opts, isSmoke, maxVel, maxW, maxH,
                            levelName, runTag, report, ref straightFrictionPa, ref sumVel, ref velSamples);
                    }

                    remTotalCfm = Math.Max(50.0, remTotalCfm - bay.Terms.Sum(t0 => t0.Cfm));
                }
            }

            double avgVel = velSamples > 0 ? (sumVel / velSamples) : maxVel * 0.75;
            double dynP = 0.5 * 1.2 * avgVel * avgVel;
            double fittingsPa = (report.ElbowsCreated * 0.22 + report.TransitionsCreated * 0.14 + report.TeesOrTakeoffsCreated * 0.30) * dynP;
            double accPa = isSmoke ? 130.0 : 115.0;
            return (straightFrictionPa + fittingsPa + accPa) * (1.0 + Math.Max(0.0, opts.EspSafetyPercent) / 100.0);
        }

        private static void BuildConnectedSubMainDuctHalf(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            bool preferTap,
            Duct parentTrunk,
            XYZ trunkNode,
            double halfTrunkWFt,
            double signY,
            double subXMm,
            List<List<PlacedAirTerminalNode>> dirRows,
            bool useCornerElbowAtTrunk,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            double maxVel,
            double maxW,
            double maxH,
            string levelName,
            string runTag,
            Hvac3DReport report,
            ref double straightFrictionPa,
            ref double sumVel,
            ref int velSamples)
        {
            double subXFt = trunkNode.X;
            double ductZFt = trunkNode.Z;
            double remSubCfm = dirRows.Sum(r0 => r0.Sum(x0 => x0.Cfm));

            // نقطة بداية الـ Sub-Main تكون خارج جدار الـ Main Trunk بـ 110 مم لتركيب Take-Off سليم بدون أي تداخل!
            double curYFt = trunkNode.Y + signY * (parentTrunk != null ? (halfTrunkWFt + RevitUnitHelper.MmToFeet(110.0)) : 0.0);
            double gapTransFt = RevitUnitHelper.MmToFeet(190.0);
            double pastBranchPadFt = RevitUnitHelper.MmToFeet(820.0);

            Duct prevSubDuct = null;
            double prevSubW = 0.0, prevSubH = 0.0;

            for (int r = 0; r < dirRows.Count; r++)
            {
                var row = dirRows[r];
                bool isLastRow = (r == dirRows.Count - 1);
                double rowYFt = RevitUnitHelper.MmToFeet(row.Average(p0 => p0.PtMm.Y));

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remSubCfm), maxVel * 0.90, maxW, maxH, opts.MaxAspectRatio,
                    out double sW, out double sH, out double sVel, out double sDp);

                // مسلوب نظيف (Reducer) بفجوة 190 مم بعد الصف السابق عند تغيّر المقاس
                double segStartYFt = curYFt;
                bool needsTrans = prevSubDuct != null && (Math.Abs(sW - prevSubW) > 10.0 || Math.Abs(sH - prevSubH) > 10.0);
                if (needsTrans && Math.Abs(rowYFt - curYFt) > gapTransFt * 2.0)
                    segStartYFt = curYFt + signY * gapTransFt;

                // يمتد المقطع 220 مم بعد محور الصف لكي يجد Take-Off اليمين والشمال جدار صاج نظيفاً ومستقيماً
                double segEndYFt = rowYFt + signY * pastBranchPadFt;
                if (isLastRow && Math.Abs(rowYFt - segStartYFt) > RevitUnitHelper.MmToFeet(250.0))
                    segEndYFt = rowYFt + signY * RevitUnitHelper.MmToFeet(180.0);

                // حماية اتجاه المقطع حتى لا ينعكس لو كان الصف قريباً جداً
                if (signY * (segEndYFt - segStartYFt) < RevitUnitHelper.MmToFeet(220.0))
                    segEndYFt = segStartYFt + signY * RevitUnitHelper.MmToFeet(300.0);

                XYZ pSub1 = new XYZ(subXFt, segStartYFt, ductZFt);
                XYZ pSub2 = new XYZ(subXFt, segEndYFt, ductZFt);

                Duct curSubDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, pSub1, pSub2, sW, sH, runTag, $"Sub-Main {sW:0}x{sH:0}");
                if (curSubDuct != null)
                {
                    report.DuctsCreated++;
                    straightFrictionPa += RevitUnitHelper.FeetToMeters(pSub1.DistanceTo(pSub2)) * sDp;
                    sumVel += sVel; velSamples++;

                    if (prevSubDuct != null)
                    {
                        XYZ midTrans = new XYZ(subXFt, (curYFt + segStartYFt) * 0.5, ductZFt);
                        if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevSubDuct, curSubDuct, midTrans))
                            report.TransitionsCreated++;
                    }
                    else if (parentTrunk != null)
                    {
                        // إذا كان الركن نهائياً لفرع واحد -> كوع 90° أصلي (NewElbowFitting)! وإلا Take-Off مائل حقيقي!
                        if (useCornerElbowAtTrunk)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.ElbowsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.TeesOrTakeoffsCreated++;
                        }
                        else
                        {
                            if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.TeesOrTakeoffsCreated++;
                            else if (OrthogonalRouterHelper.BreakDuctAndConnectTee(doc, parentTrunk, curSubDuct, trunkNode, out _))
                                report.TeesOrTakeoffsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.ElbowsCreated++;
                        }
                    }

                    if (opts.AutoInsertFsdAtFireWalls)
                        DetectAndInsertFsdOnCrossing(doc, floorView, lvl, pSub1, pSub2, sW, sH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                    prevSubDuct = curSubDuct;
                    prevSubW = sW;
                    prevSubH = sH;
                    curYFt = segEndYFt;
                }

                // Level 3: بناء التفريعات يمين وشمال خارج جدار الـ Sub-Main + VCD Inline اختياري + ربط الجريلات (فليكسيبل أو صاج صلب)!
                double halfSubWFt = RevitUnitHelper.MmToFeet(Math.Max(200.0, sW) * 0.5);
                var rightTerms = row.Where(x0 => x0.PtMm.X >= subXMm - 30.0).OrderBy(x0 => x0.PtMm.X).ToList();
                var leftTerms = row.Where(x0 => x0.PtMm.X < subXMm - 30.0).OrderByDescending(x0 => x0.PtMm.X).ToList();

                foreach (var sidePair in new[] { (SignX: 1.0, Terms: rightTerms), (SignX: -1.0, Terms: leftTerms) })
                {
                    if (sidePair.Terms.Count == 0 || curSubDuct == null) continue;

                    BuildConnectedBranchSideDuct(
                        doc, floorView, lvl, ductTypeId, mechSysTypeId, flexType, preferTap,
                        curSubDuct, subXFt, rowYFt, ductZFt, halfSubWFt, sidePair.SignX, sidePair.Terms,
                        fireWalls, placedFsdPtsMm, profile, opts, isSmoke, maxVel, maxW, maxH,
                        levelName, runTag, report, ref straightFrictionPa, ref sumVel, ref velSamples);
                }

                remSubCfm = Math.Max(50.0, remSubCfm - row.Sum(x0 => x0.Cfm));
            }
        }

        private static void BuildConnectedBranchSideDuct(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            bool preferTap,
            Duct parentSubMain,
            double subXFt,
            double rowYFt,
            double ductZFt,
            double halfSubWFt,
            double signX,
            List<PlacedAirTerminalNode> sideTerms,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            double maxVel,
            double maxW,
            double maxH,
            string levelName,
            string runTag,
            Hvac3DReport report,
            ref double straightFrictionPa,
            ref double sumVel,
            ref int velSamples)
        {
            // ارتفاع الصاج الفرعي يجب ألا يتجاوز ارتفاع الصاج الرئيسي (شرط أساسي لنجاح NewTakeoffFitting في Revit!)
            double parentHMm = maxH;
            try
            {
                Parameter ph = parentSubMain?.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                if (ph != null && ph.HasValue) parentHMm = Math.Min(maxH, RevitUnitHelper.FeetToMm(ph.AsDouble()));
            }
            catch { }

            double remBrCfm = sideTerms.Sum(t0 => t0.Cfm);
            double gapTransFt = RevitUnitHelper.MmToFeet(190.0);
            double tapClearFt = halfSubWFt + RevitUnitHelper.MmToFeet(100.0);
            double vcdHalfLenFt = RevitUnitHelper.MmToFeet(60.0);
            double flexOffsetBeforeLastFt = RevitUnitHelper.MmToFeet(720.0);
            bool isFlexMode = (opts.TerminalConnection == TerminalConnectionMode.FlexDuct) && (flexType != null);
            double branchLineYFt = isFlexMode ? (rowYFt + RevitUnitHelper.MmToFeet(520.0)) : rowYFt;

            XYZ junctionOnSub = new XYZ(subXFt, branchLineYFt, ductZFt);
            double curXFt = subXFt + signX * tapClearFt;
            Duct prevBr = null;
            double prevBrW = 0.0, prevBrH = 0.0;

            // حفظ كل مقطع برانش مع الجريلة الخاصة به للربط في المرحلة الثانية (بعد إتمام جميع الـ Reducers!)
            var branchAttachments = new List<(Duct BranchDuct, PlacedAirTerminalNode Term, double BW, double BH, bool IsLast)>();

            // =====================================================================
            // المرحلة 1: بناء مقاطع الصاج + Take-Off + VCD Inline + جميع الـ Reducers أولاً!
            // =====================================================================
            for (int i = 0; i < sideTerms.Count; i++)
            {
                var term = sideTerms[i];
                bool isLast = (i == sideTerms.Count - 1);
                double termXFt = term.TopConnectXyz.X;

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remBrCfm), maxVel * 0.78, maxW, parentHMm, opts.MaxAspectRatio,
                    out double bW, out double bH, out double bVel, out double bDp);
                bH = Math.Min(bH, parentHMm);

                double targetEndXFt = termXFt;
                if (isLast && opts.TerminalConnection == TerminalConnectionMode.FlexDuct && flexType != null)
                {
                    if (signX * (termXFt - curXFt) > flexOffsetBeforeLastFt + RevitUnitHelper.MmToFeet(350.0))
                        targetEndXFt = termXFt - signX * flexOffsetBeforeLastFt;
                }

                // مسلوب نظيف (Reducer / Transition) بفجوة 190 مم عند تغيّر مقاس البرانش
                double segStartXFt = curXFt;
                bool needsTrans = prevBr != null && (Math.Abs(bW - prevBrW) > 10.0 || Math.Abs(bH - prevBrH) > 10.0);
                if (needsTrans && signX * (targetEndXFt - curXFt) > gapTransFt * 2.0)
                    segStartXFt = curXFt + signX * gapTransFt;

                Duct curBr = null;

                if (i == 0 && opts.PlaceVolumeControlDamper && signX * (targetEndXFt - segStartXFt) > RevitUnitHelper.MmToFeet(620.0))
                {
                    double stubLenFt = RevitUnitHelper.MmToFeet(240.0);
                    double vcdCenterXFt = segStartXFt + signX * (stubLenFt + vcdHalfLenFt);

                    XYZ stubP1 = new XYZ(segStartXFt, branchLineYFt, ductZFt);
                    XYZ stubP2 = new XYZ(vcdCenterXFt - signX * vcdHalfLenFt, branchLineYFt, ductZFt);
                    XYZ bodyP1 = new XYZ(vcdCenterXFt + signX * vcdHalfLenFt, branchLineYFt, ductZFt);
                    XYZ bodyP2 = new XYZ(targetEndXFt, branchLineYFt, ductZFt);

                    Duct stubDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, stubP1, stubP2, bW, bH, runTag, $"Takeoff Stub {bW:0}x{bH:0}");
                    Duct bodyDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, bodyP1, bodyP2, bW, bH, runTag, $"Branch {bW:0}x{bH:0}");

                    if (stubDuct != null)
                    {
                        report.DuctsCreated++;
                        if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, parentSubMain, stubDuct, junctionOnSub))
                            report.TeesOrTakeoffsCreated++;
                        else if (OrthogonalRouterHelper.BreakDuctAndConnectTee(doc, parentSubMain, stubDuct, junctionOnSub, out _))
                            report.TeesOrTakeoffsCreated++;
                    }

                    XYZ vcdPt = new XYZ(vcdCenterXFt, branchLineYFt, ductZFt);
                    double vcdRot = signX > 0 ? 0.0 : Math.PI;
                    Element vcdEl = BuiltInStandardFamilyEngine.PlaceExactSizedInlineVcd(
                        doc, profile.VolumeDamperVcdFamily, vcdPt, lvl, vcdRot, bW, bH,
                        $"VCD-{levelName}-{report.VcdPlaced + 1:00}",
                        $"Inline Volume Control Damper | {bW:0}x{bH:0}", runTag);
                    if (vcdEl != null) report.VcdPlaced++;

                    if (bodyDuct != null)
                    {
                        report.DuctsCreated++;
                        straightFrictionPa += RevitUnitHelper.FeetToMeters(stubP1.DistanceTo(bodyP2)) * bDp;
                        sumVel += bVel; velSamples++;

                        if (stubDuct != null)
                        {
                            if (!MepNetworkConnectivityHelper.ConnectInlineAccessoryBetweenDucts(doc, vcdEl, stubDuct, bodyDuct))
                                MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, stubDuct, bodyDuct, vcdPt);
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, bodyP1, bodyP2, bW, bH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                        curBr = bodyDuct;
                    }
                    else
                    {
                        curBr = stubDuct;
                    }
                }
                else
                {
                    if (signX * (targetEndXFt - segStartXFt) < RevitUnitHelper.MmToFeet(180.0))
                        targetEndXFt = segStartXFt + signX * RevitUnitHelper.MmToFeet(240.0);

                    XYZ p1 = new XYZ(segStartXFt, branchLineYFt, ductZFt);
                    XYZ p2 = new XYZ(targetEndXFt, branchLineYFt, ductZFt);
                    curBr = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, p1, p2, bW, bH, runTag, $"Branch {bW:0}x{bH:0}");
                    if (curBr != null)
                    {
                        report.DuctsCreated++;
                        straightFrictionPa += RevitUnitHelper.FeetToMeters(p1.DistanceTo(p2)) * bDp;
                        sumVel += bVel; velSamples++;

                        if (i == 0)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, parentSubMain, curBr, junctionOnSub))
                                report.TeesOrTakeoffsCreated++;
                            else if (OrthogonalRouterHelper.BreakDuctAndConnectTee(doc, parentSubMain, curBr, junctionOnSub, out _))
                                report.TeesOrTakeoffsCreated++;
                        }
                        else if (prevBr != null)
                        {
                            XYZ transMid = new XYZ((curXFt + segStartXFt) * 0.5, branchLineYFt, ductZFt);
                            if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevBr, curBr, transMid))
                                report.TransitionsCreated++;
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, p1, p2, bW, bH, fireWalls, placedFsdPtsMm, profile, levelName, report);
                    }
                }

                if (curBr != null)
                {
                    branchAttachments.Add((curBr, term, bW, bH, isLast));
                    prevBr = curBr;
                    prevBrW = bW;
                    prevBrH = bH;
                    curXFt = targetEndXFt;
                }

                remBrCfm = Math.Max(50.0, remBrCfm - term.Cfm);
            }

            // =====================================================================
            // المرحلة 2: ربط كل جريلة بالصاج (FlexDuct افتراضي أو Rigid Drop) بعد إتمام جميع الـ Reducers!
            // =====================================================================
            foreach (var att in branchAttachments)
            {
                bool useFlex = (opts.TerminalConnection == TerminalConnectionMode.FlexDuct) && (flexType != null);
                if (useFlex)
                {
                    double flexDiaMm = MepNetworkConnectivityHelper.ComputeRecommendedFlexDiameterMm(att.Term.Cfm, Math.Min(att.BW, att.BH));
                    FlexDuct fd = MepNetworkConnectivityHelper.ConnectBranchToTerminalWithFlexDuct(
                        doc, mechSysTypeId, flexType.Id, lvl.Id,
                        att.BranchDuct, att.Term.Element, att.Term.TopConnectXyz, flexDiaMm, runTag,
                        allowEndConnector: att.IsLast);
                    if (fd != null)
                    {
                        report.FlexDuctsCreated++;
                        report.TerminalsConnected++;
                    }
                }
                else
                {
                    XYZ dropTop = new XYZ(att.Term.TopConnectXyz.X, rowYFt, ductZFt - RevitUnitHelper.MmToFeet(att.BH * 0.5 + 40.0));
                    XYZ dropBot = new XYZ(att.Term.TopConnectXyz.X, rowYFt, att.Term.TopConnectXyz.Z);
                    if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(80.0))
                    {
                        double dropW = Math.Min(att.BW, 300.0);
                        double dropH = Math.Min(att.BH, 300.0);
                        Duct dropDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, dropTop, dropBot, dropW, dropH, runTag, $"Rigid Drop {dropW:0}x{dropH:0}");
                        if (dropDuct != null)
                        {
                            report.DuctsCreated++;
                            XYZ topJunc = new XYZ(att.Term.TopConnectXyz.X, rowYFt, ductZFt);
                            if (att.IsLast && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, att.BranchDuct, dropDuct, topJunc))
                                report.ElbowsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, att.BranchDuct, dropDuct, topJunc))
                                report.TeesOrTakeoffsCreated++;

                            if (att.Term.DuctConnector != null && MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, dropDuct, att.Term.DuctConnector))
                                report.TerminalsConnected++;
                        }
                    }
                }
            }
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
                    report.RunTag, overrideWidthMm: ductWMm, overrideDepthMm: ductHMm, draw2DSymbol: false) != null)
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
