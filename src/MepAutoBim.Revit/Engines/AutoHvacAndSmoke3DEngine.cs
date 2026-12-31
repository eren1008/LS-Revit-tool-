using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class Hvac3DOptions
    {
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
        public int LevelsProcessed { get; set; }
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
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"النظام: {ModeLabel}\n" +
                $"• الأدوار المنفَّذة: {LevelsProcessed}  |  الغرف المخدومة: {RoomsServed}\n" +
                $"• المخارج (Diffusers / Grilles): {TerminalsPlaced}  |  إجمالي التدفق: {TotalCfm:0} CFM\n" +
                $"• مقاطع الصاج (Duct.Create): {DuctsCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مساليب={TransitionsCreated} | 45° Take-Off={TakeoffsCreated}\n" +
                $"• الدامبرات والمعدات: VCD={VcdPlaced} | FSD (جدران الحريق)={FsdPlaced} | مراوح SEF={FansPlaced}\n" +
                $"• الضغط الاستاتيكي المحسوب (ESP): {EstimatedEspPa:0} Pa ({EstimatedEspInWg:0.00} in.wg)";
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    /// <summary>
    /// محرك التكييف والتهوية وسحب الدخان ثلاثي الأبعاد الكامل (Phase 3):
    /// 1) يقرأ جدول ACH / CFM المعدّل مباشرةً من تبويب HVAC لكل دور معلّم
    /// 2) يوزّع الديفيوزرات/الجريلات على منسوب السقف المستعار ويكتب قيمة CFM الحقيقية داخل الـ Connector / Flow Parameter
    /// 3) يرسم الصاج 3D عبر Duct.Create بتحجيم SMACNA مع كيعان ومسالبه و45° Take-Off وVCD
    /// 4) يكتشف تلقائياً اختراق الصاج لأي جدار مقاوم للحريق ويركّب Fire/Smoke Damper (FSD) في نقطة الاختراق!
    /// </summary>
    public static class AutoHvacAndSmoke3DEngine
    {
        public static Hvac3DReport BuildHvac3DNetwork(
            Document doc,
            XYZ ahuOrRiserPtFeet,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsWithAch,
            ArchScanResult scan,
            Hvac3DOptions opts)
        {
            var report = new Hvac3DReport { ModeLabel = "HVAC Supply & Ventilation 3D (ACH)" };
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

            FamilySymbol diffSym = ResolveAndActivateSymbol(doc, profile.SupplyDiffuserFamily, BuiltInCategory.OST_DuctTerminal, "supply", "diffuser", "grille");
            FamilySymbol vcdSym = ResolveAndActivateSymbol(doc, profile.VolumeDamperVcdFamily, BuiltInCategory.OST_DuctAccessory, "vcd", "volume", "balancing", "damper");
            FamilySymbol fsdSym = ResolveAndActivateSymbol(doc, profile.FireSmokeDamperFsdFamily, BuiltInCategory.OST_DuctAccessory, "fsd", "fire", "smoke");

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
                        if (diffSym != null)
                        {
                            XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            FamilyInstance fi = PlaceAirTerminalWithFlow(
                                doc, diffSym, tPt, lvl, cfmEach,
                                $"SCD-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                                $"{rm.RoomName} | ACH={rm.SuggestedAch:0.0} | {cfmEach:0} CFM");
                            if (fi != null) report.TerminalsPlaced++;
                        }
                    }
                }

                if (floorTerminals.Count == 0) continue;

                double floorEsp = BuildDuctTreeForLevel(
                    doc, lvl, ductType.Id, sysType.Id,
                    ahuOrRiserPtFeet, ductZFt, floorTerminals, fireWalls, placedFsdPtsMm,
                    vcdSym, fsdSym, opts, isSmoke: false, fp.LevelName, report);

                if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        public static Hvac3DReport BuildSmokeExtract3DNetwork(
            Document doc,
            XYZ fanLocationFeet,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            Hvac3DOptions opts)
        {
            var report = new Hvac3DReport { ModeLabel = "Smoke Extract 3D (SEF + 45° Take-Off + VCD + FSD)" };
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

            FamilySymbol smgSym = ResolveAndActivateSymbol(doc, profile.SmokeGrilleFamily, BuiltInCategory.OST_DuctTerminal, "smoke", "exhaust", "grille", "side");
            FamilySymbol vcdSym = ResolveAndActivateSymbol(doc, profile.VolumeDamperVcdFamily, BuiltInCategory.OST_DuctAccessory, "vcd", "volume", "balancing", "damper");
            FamilySymbol fsdSym = ResolveAndActivateSymbol(doc, profile.FireSmokeDamperFsdFamily, BuiltInCategory.OST_DuctAccessory, "fsd", "fire", "smoke");
            FamilySymbol sefSym = ResolveAndActivateSymbol(doc, profile.SmokeFanSefFamily, BuiltInCategory.OST_MechanicalEquipment, "sef", "smoke", "fan", "exhaust");

            double worstFloorEspPa = 0.0;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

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
                        if (smgSym != null)
                        {
                            XYZ gPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            FamilyInstance fi = PlaceAirTerminalWithFlow(
                                doc, smgSym, gPt, lvl, cfmEach,
                                $"SMG-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                                $"Smoke Extract | {rm.RoomName} | {smokeAch:0} ACH | {cfmEach:0} CFM");
                            if (fi != null) report.TerminalsPlaced++;
                        }
                    }
                }

                if (smokeGrilles.Count == 0) continue;

                if (sefSym != null)
                {
                    XYZ fanPt = new XYZ(fanLocationFeet.X, fanLocationFeet.Y, ductZFt);
                    double floorCfm = smokeGrilles.Sum(g0 => g0.Cfm);
                    FamilyInstance fanFi = PlaceAccessoryOrEquip(doc, sefSym, fanPt, lvl, 0.0,
                        $"SEF-{fp.LevelName}-01", $"Smoke Extract Fan | {floorCfm:0} CFM");
                    if (fanFi != null) report.FansPlaced++;
                }

                double fanXMm = RevitUnitHelper.FeetToMm(fanLocationFeet.X);
                var rightGroup = smokeGrilles.Where(g0 => g0.PtMm.X >= fanXMm).ToList();
                var leftGroup = smokeGrilles.Where(g0 => g0.PtMm.X < fanXMm).ToList();

                double espR = rightGroup.Count > 0
                    ? BuildDuctTreeForLevel(doc, lvl, ductType.Id, sysType.Id, fanLocationFeet, ductZFt,
                        rightGroup, fireWalls, placedFsdPtsMm, vcdSym, fsdSym, opts, isSmoke: true, fp.LevelName, report)
                    : 0.0;

                double espL = leftGroup.Count > 0
                    ? BuildDuctTreeForLevel(doc, lvl, ductType.Id, sysType.Id, fanLocationFeet, ductZFt,
                        leftGroup, fireWalls, placedFsdPtsMm, vcdSym, fsdSym, opts, isSmoke: true, fp.LevelName, report)
                    : 0.0;

                double floorEsp = Math.Max(espR, espL);
                if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        private static double BuildDuctTreeForLevel(
            Document doc,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            XYZ anchorPtFt,
            double ductZFt,
            List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)> terminals,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilySymbol vcdSym,
            FamilySymbol fsdSym,
            Hvac3DOptions opts,
            bool isSmoke,
            string levelName,
            Hvac3DReport report)
        {
            double maxVel = isSmoke ? opts.MaxSmokeVelocityMs : opts.MaxMainVelocityMs;
            double maxW = isSmoke ? Math.Max(1600.0, opts.MaxDuctWidthMm) : opts.MaxDuctWidthMm;
            double maxH = opts.MaxDuctHeightMm;

            var sortedByY = terminals.OrderBy(t0 => t0.PtMm.Y).ToList();
            var rows = new List<List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)>>();
            foreach (var item in sortedByY)
            {
                if (rows.Count == 0 || Math.Abs(item.PtMm.Y - rows[rows.Count - 1][0].PtMm.Y) > 1200.0)
                    rows.Add(new List<(MepPt2D PtMm, double CeilZMm, double Cfm, string RoomTag)> { item });
                else
                    rows[rows.Count - 1].Add(item);
            }

            double remainingCfm = terminals.Sum(t0 => t0.Cfm);
            XYZ prevMainNode = new XYZ(anchorPtFt.X, anchorPtFt.Y, ductZFt);
            Duct prevMainDuct = null;
            double prevMainW = 0.0, prevMainH = 0.0;

            double straightFrictionPa = 0.0;
            double sumVel = 0.0;
            int velSamples = 0;
            int localElbows = 0, localTrans = 0, localTakeoffs = 0;

            foreach (var row in rows)
            {
                double rowYMm = row.Average(r0 => r0.PtMm.Y);
                double rowYFt = RevitUnitHelper.MmToFeet(rowYMm);
                XYZ mainNode = new XYZ(anchorPtFt.X, rowYFt, ductZFt);

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remainingCfm), maxVel, maxW, maxH, opts.MaxAspectRatio,
                    out double mW, out double mH, out double mVel, out double mDp);

                Duct curMainDuct = prevMainDuct;
                if (prevMainNode.DistanceTo(mainNode) > RevitUnitHelper.MmToFeet(180.0))
                {
                    Duct md = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, prevMainNode, mainNode, mW, mH);
                    if (md != null)
                    {
                        report.DuctsCreated++;
                        double segM = RevitUnitHelper.FeetToMeters(prevMainNode.DistanceTo(mainNode));
                        straightFrictionPa += segM * mDp;
                        sumVel += mVel; velSamples++;

                        if (prevMainDuct != null)
                        {
                            if (Math.Abs(mW - prevMainW) > 10.0 || Math.Abs(mH - prevMainH) > 10.0)
                            {
                                if (TryConnectDuctTransition(doc, prevMainDuct, md)) { report.TransitionsCreated++; localTrans++; }
                            }
                            else
                            {
                                if (TryConnectDuctElbow(doc, prevMainDuct, md)) { report.ElbowsCreated++; localElbows++; }
                            }
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, lvl, prevMainNode, mainNode, mW, mH, fireWalls, placedFsdPtsMm, fsdSym, levelName, report);

                        curMainDuct = md;
                        prevMainDuct = md;
                        prevMainW = mW;
                        prevMainH = mH;
                        prevMainNode = mainNode;
                    }
                }

                var sortedRow = row.OrderBy(r0 => Math.Abs(r0.PtMm.X - RevitUnitHelper.FeetToMm(anchorPtFt.X))).ToList();
                double remBranchCfm = sortedRow.Sum(r0 => r0.Cfm);
                XYZ prevBrPt = mainNode;
                Duct prevBrDuct = null;
                double prevBrW = 0.0, prevBrH = 0.0;

                for (int i = 0; i < sortedRow.Count; i++)
                {
                    var term = sortedRow[i];
                    XYZ termAbove = new XYZ(RevitUnitHelper.MmToFeet(term.PtMm.X), rowYFt, ductZFt);

                    EngineeringCodeCore.SizeRectangularDuct(
                        Math.Max(100.0, remBranchCfm), maxVel * 0.85, maxW, maxH, opts.MaxAspectRatio,
                        out double bW, out double bH, out double bVel, out double bDp);

                    if (prevBrPt.DistanceTo(termAbove) > RevitUnitHelper.MmToFeet(180.0))
                    {
                        Duct bd = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, prevBrPt, termAbove, bW, bH);
                        if (bd != null)
                        {
                            report.DuctsCreated++;
                            double segM = RevitUnitHelper.FeetToMeters(prevBrPt.DistanceTo(termAbove));
                            straightFrictionPa += segM * bDp;
                            sumVel += bVel; velSamples++;

                            if (i == 0 && curMainDuct != null && opts.PlaceTakeOffAndVcd)
                            {
                                if (TryConnectDuctTakeoff(doc, curMainDuct, bd)) { report.TakeoffsCreated++; localTakeoffs++; }
                                if (vcdSym != null)
                                {
                                    XYZ vcdPt = prevBrPt + (termAbove - prevBrPt).Normalize() * RevitUnitHelper.MmToFeet(Math.Min(350.0, RevitUnitHelper.FeetToMm(prevBrPt.DistanceTo(termAbove)) * 0.4));
                                    double ang = Math.Atan2(termAbove.Y - prevBrPt.Y, termAbove.X - prevBrPt.X);
                                    if (PlaceAccessoryOrEquip(doc, vcdSym, vcdPt, lvl, ang, $"VCD-{levelName}-{report.VcdPlaced + 1:00}", "Branch Volume Control Damper") != null)
                                        report.VcdPlaced++;
                                }
                            }
                            else if (prevBrDuct != null)
                            {
                                if (Math.Abs(bW - prevBrW) > 10.0 || Math.Abs(bH - prevBrH) > 10.0)
                                {
                                    if (TryConnectDuctTransition(doc, prevBrDuct, bd)) { report.TransitionsCreated++; localTrans++; }
                                }
                                else
                                {
                                    if (TryConnectDuctElbow(doc, prevBrDuct, bd)) { report.ElbowsCreated++; localElbows++; }
                                }
                            }

                            if (opts.AutoInsertFsdAtFireWalls)
                                DetectAndInsertFsdOnCrossing(doc, lvl, prevBrPt, termAbove, bW, bH, fireWalls, placedFsdPtsMm, fsdSym, levelName, report);

                            prevBrDuct = bd;
                            prevBrW = bW;
                            prevBrH = bH;
                            prevBrPt = termAbove;
                        }
                    }

                    remBranchCfm = Math.Max(50.0, remBranchCfm - term.Cfm);
                }

                remainingCfm = Math.Max(50.0, remainingCfm - row.Sum(r0 => r0.Cfm));
            }

            double avgVel = velSamples > 0 ? (sumVel / velSamples) : maxVel * 0.75;
            double dynP = 0.5 * 1.2 * avgVel * avgVel;
            double fittingsPa = (localElbows * 0.25 + localTrans * 0.15 + localTakeoffs * 0.35) * dynP;
            double accPa = isSmoke ? 130.0 : 115.0;
            return (straightFrictionPa + fittingsPa + accPa) * (1.0 + Math.Max(0.0, opts.EspSafetyPercent) / 100.0);
        }

        private static void DetectAndInsertFsdOnCrossing(
            Document doc,
            Level lvl,
            XYZ startFt,
            XYZ endFt,
            double ductWMm,
            double ductHMm,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilySymbol fsdSym,
            string levelName,
            Hvac3DReport report)
        {
            if (fsdSym == null || fireWalls == null || fireWalls.Count == 0) return;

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
                FamilyInstance fsd = PlaceAccessoryOrEquip(doc, fsdSym, hitXyz, lvl, ductAng, $"FSD-{levelName}-{report.FsdPlaced + 1:00}", comment);
                if (fsd != null)
                {
                    TrySetDuctAccessorySize(fsd, ductWMm, ductHMm);
                    report.FsdPlaced++;
                }
            }
        }

        private static Duct CreateRectDuctSafe(
            Document doc, ElementId mechSysId, ElementId ductTypeId, ElementId levelId,
            XYZ p1, XYZ p2, double widthMm, double heightMm)
        {
            if (p1.DistanceTo(p2) < RevitUnitHelper.MmToFeet(40.0)) return null;
            try
            {
                Duct d = Duct.Create(doc, mechSysId, ductTypeId, levelId, p1, p2);
                Parameter pw = d.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter ph = d.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(widthMm));
                if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(heightMm));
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

        private static FamilyInstance PlaceAirTerminalWithFlow(
            Document doc, FamilySymbol sym, XYZ pt, Level lvl, double cfm, string mark, string comments)
        {
            try
            {
                if (!sym.IsActive) sym.Activate();
                FamilyInstance fi = doc.Create.NewFamilyInstance(pt, sym, lvl, StructuralType.NonStructural);

                double internalFlow = RevitUnitHelper.CfmToInternalFlow(cfm);
                Parameter flowParam = fi.get_Parameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM)
                    ?? fi.LookupParameter("Flow")
                    ?? fi.LookupParameter("Airflow");
                if (flowParam != null && !flowParam.IsReadOnly)
                    flowParam.Set(internalFlow);

                Parameter pMark = fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (pMark != null && !pMark.IsReadOnly) pMark.Set(mark ?? "");
                Parameter pCom = fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (pCom != null && !pCom.IsReadOnly) pCom.Set(comments ?? "");
                return fi;
            }
            catch { return null; }
        }

        private static FamilyInstance PlaceAccessoryOrEquip(
            Document doc, FamilySymbol sym, XYZ pt, Level lvl, double rotRad, string mark, string comments)
        {
            try
            {
                if (!sym.IsActive) sym.Activate();
                FamilyInstance fi = doc.Create.NewFamilyInstance(pt, sym, lvl, StructuralType.NonStructural);
                if (Math.Abs(rotRad) > 1e-4)
                {
                    Line axis = Line.CreateBound(pt, pt + XYZ.BasisZ);
                    ElementTransformUtils.RotateElement(doc, fi.Id, axis, rotRad);
                }
                Parameter pMark = fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (pMark != null && !pMark.IsReadOnly) pMark.Set(mark ?? "");
                Parameter pCom = fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (pCom != null && !pCom.IsReadOnly) pCom.Set(comments ?? "");
                return fi;
            }
            catch { return null; }
        }

        private static void TrySetDuctAccessorySize(FamilyInstance fi, double wMm, double hMm)
        {
            try
            {
                Parameter pw = fi.LookupParameter("Duct Width") ?? fi.LookupParameter("Width");
                Parameter ph = fi.LookupParameter("Duct Height") ?? fi.LookupParameter("Height");
                if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(wMm));
                if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(hMm));
            }
            catch { }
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

        private static FamilySymbol ResolveAndActivateSymbol(Document doc, string mappedName, BuiltInCategory cat, params string[] keywords)
        {
            var syms = new FilteredElementCollector(doc).OfCategory(cat).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            if (syms.Count == 0) return null;

            FamilySymbol chosen = null;
            if (!string.IsNullOrWhiteSpace(mappedName))
                chosen = syms.FirstOrDefault(fs => string.Equals($"{fs.FamilyName} : {fs.Name}", mappedName, StringComparison.OrdinalIgnoreCase));

            if (chosen == null)
            {
                foreach (string kw in keywords)
                {
                    chosen = syms.FirstOrDefault(fs =>
                        fs.FamilyName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        fs.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (chosen != null) break;
                }
            }
            if (chosen == null) chosen = syms[0];
            if (!chosen.IsActive) chosen.Activate();
            return chosen;
        }
    }
}
