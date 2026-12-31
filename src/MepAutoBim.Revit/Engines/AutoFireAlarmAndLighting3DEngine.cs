using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Structure;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class FireAlarmAndLightingOptions
    {
        public bool GenerateDetectorsAndCo { get; set; } = true;
        public bool PlaceMcpAndSirens { get; set; } = true;
        public bool GenerateEmergencyLighting { get; set; } = true;
        public bool PlaceExitSignsAndDirections { get; set; } = true;
        public bool CreateElectricalCircuits { get; set; } = true;
        public bool DrawCleanLoopLinesOnPlan { get; set; } = true;

        public double SmokeMaxSpacingM { get; set; } = 7.5;
        public double HeatMaxSpacingM { get; set; } = 6.0;
        public double CoMaxSpacingM { get; set; } = 15.0;
        public int MaxDevicesPerLoopWith20PctSpare { get; set; } = 100; // 125 × 80% = 100 devices/loop
        public double McpHeightMm { get; set; } = 1400.0;
        public double SirenHeightMm { get; set; } = 2200.0;
        public double ExitSignHeightMm { get; set; } = 2350.0;
    }

    public class FireAlarmAndLightingReport
    {
        public int LevelsProcessed { get; set; }
        public int SmokeDetectorsPlaced { get; set; }
        public int HeatOrMultiDetectorsPlaced { get; set; }
        public int CoSensorsPlaced { get; set; }
        public int McpPlaced { get; set; }
        public int SirensPlaced { get; set; }
        public int EmergencyLightsPlaced { get; set; }
        public int ExitSignsPlaced { get; set; }
        public int EscapeDirectionSignsPlaced { get; set; }
        public int LoopsCreated { get; set; }
        public int ElectricalCircuitsCreated { get; set; }
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"الأدوار المنفَّذة: {LevelsProcessed}\n" +
                $"• كواشف الدخان (SD): {SmokeDetectorsPlaced}  |  حرارة/مزدوج (HD/MD): {HeatOrMultiDetectorsPlaced}  |  حساسات CO: {CoSensorsPlaced}\n" +
                $"• كواسر زجاج (MCP @ 1.40m): {McpPlaced}  |  سرينات (Horn/Strobe @ 2.20m): {SirensPlaced}\n" +
                $"• إنارة الطوارئ (Emergency Lighting): {EmergencyLightsPlaced}\n" +
                $"• لافتات المخرج (EXIT Signs): {ExitSignsPlaced}  |  اتجاهات الهروب (Escape Directions): {EscapeDirectionSignsPlaced}\n" +
                $"• عدد اللوبات (احتياطي 20%): {LoopsCreated}  |  دوائر ElectricalSystem: {ElectricalCircuitsCreated}";
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    /// <summary>
    /// محرك إنذار الحريق والـ CO وإنارة الطوارئ ولافتات EXIT واتجاهات الهروب 3D (Phase 4):
    /// • توزيع منتظم S/2 مع تفادي الأعمدة ومخارج الهواء الموجودة في المشروع (NFPA 72)
    /// • ترتيب مسار اللوب بـ Serpentine S-Pattern بدون أي التفاف + تكويد Mark تسلسلي + ربط ElectricalSystem
    /// • توزيع تلقائي لإنارة الطوارئ ولافتات EXIT فوق المخارج وأسهم اتجاهات الهروب نحو أقرب مخرج
    /// </summary>
    public static class AutoFireAlarmAndLighting3DEngine
    {
        public static FireAlarmAndLightingReport BuildAlarmLightingAndExitSystem(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            FireAlarmAndLightingOptions opts)
        {
            var report = new FireAlarmAndLightingReport();
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("لا توجد أدوار معلّمة في تابة Arch.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();

            var faCats = new[] { BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_SecurityDevices, BuiltInCategory.OST_ElectricalFixtures };
            var ltCats = new[] { BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_GenericModel };

            FamilySymbol sdSym = ResolveSymbol(doc, profile.SmokeDetectorFamily, faCats, "smoke", "sd", "detector");
            FamilySymbol hdSym = ResolveSymbol(doc, profile.HeatDetectorFamily, faCats, "heat", "hd", "detector");
            FamilySymbol coSym = ResolveSymbol(doc, profile.CoSensorFamily, faCats, "co", "gas", "carbon");
            FamilySymbol mcpSym = ResolveSymbol(doc, profile.ManualCallPointFamily, faCats, "mcp", "pull", "manual", "break");
            FamilySymbol srnSym = ResolveSymbol(doc, profile.HornStrobeSirenFamily, faCats, "horn", "strobe", "siren", "bell");
            FamilySymbol emSym = ResolveSymbol(doc, profile.EmergencyLightFamily, ltCats, "emerg", "em", "bulkhead", "downlight", "light");
            FamilySymbol exitSym = ResolveSymbol(doc, profile.ExitSignFamily, ltCats, "exit", "sign", "egress");
            FamilySymbol dirSym = ResolveSymbol(doc, profile.EscapeDirectionSignFamily, ltCats, "arrow", "direction", "escape", "exit");

            if (sdSym == null) report.Notes.Add("لم يتم العثور على Family لكاشف الدخان — اربطها من Family & Types Setup.");
            if (emSym == null) report.Notes.Add("لم يتم العثور على Family لإنارة الطوارئ — اربطها من Family & Types Setup.");
            if (exitSym == null) report.Notes.Add("لم يتم العثور على Family للافتة EXIT — اربطها من Family & Types Setup.");

            // جمع مواقع الديفيوزرات الموجودة مسبقاً في المشروع لتفاديها بمسافة >= 900mm وفق NFPA 72
            var existingDiffuserPtsMm = CollectExistingAirTerminalsMm(doc);

            int globalLoopNo = 1;
            int addrInCurLoop = 1;
            int maxPerLoop = Math.Max(20, opts.MaxDevicesPerLoopWith20PctSpare);
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = ResolveFloorPlanView(doc, fp);
                double floorZMm = fp.ElevationM * 1000.0;
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelStairs = scan.Stairs.Where(s0 => string.Equals(s0.LevelName, fp.LevelName, StringComparison.OrdinalIgnoreCase)).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();

                // جمع نقاط المخارج الفعلية (أبواب المخارج + السلالم) لتوجيه لافتات واتجاهات الهروب نحوها
                var exitTargetPtsMm = new List<MepPt2D>();
                var exitDoors = levelDoors.Where(d0 => d0.IsExitOrStairDoor || d0.IsExterior).ToList();
                foreach (var ed in exitDoors) exitTargetPtsMm.Add(ed.LocationMm.To2D());
                foreach (var st in levelStairs) exitTargetPtsMm.Add(st.CenterMm.To2D());

                // 1) كواشف الحريق والـ CO بتوزيع منتظم S/2 ومسار S-Pattern نظيف
                var floorDetPlans = new List<(MepPt2D PtMm, double CeilZMm, string CodeType, FamilySymbol Sym, string RoomName)>();
                var floorCoPlans = new List<(MepPt2D PtMm, double CeilZMm, string RoomName)>();

                if (opts.GenerateDetectorsAndCo)
                {
                    foreach (var rm in levelRooms)
                    {
                        string detCode = rm.SuggestedDetectorCode;
                        if (string.Equals(detCode, "NONE", StringComparison.OrdinalIgnoreCase)) continue;

                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                        bool isHeat = detCode == "HD" || detCode == "CO+HD";
                        bool isMulti = detCode == "MD";
                        double spM = isHeat ? opts.HeatMaxSpacingM : opts.SmokeMaxSpacingM;

                        var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, levelCols, 300.0);
                        foreach (var rawPt in grid.Points)
                        {
                            var safePt = NudgeAwayFromDiffusers(rawPt, rm.OuterBoundary, existingDiffuserPtsMm, 900.0);
                            FamilySymbol chosenSym = isHeat ? (hdSym ?? sdSym) : sdSym;
                            string typeLbl = isHeat ? "HD" : (isMulti ? "MD" : "SD");
                            floorDetPlans.Add((safePt, ceilZMm, typeLbl, chosenSym, rm.RoomName));
                        }

                        // حساسات CO في مواقف السيارات (Parking) بشبكة منتظمة 15m × 15m
                        if (rm.Activity == RoomActivityKind.Parking && coSym != null)
                        {
                            var coGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, opts.CoMaxSpacingM, opts.CoMaxSpacingM, levelCols, 350.0);
                            foreach (var cpt in coGrid.Points)
                                floorCoPlans.Add((cpt, ceilZMm, rm.RoomName));
                        }
                    }

                    // ترتيب الكواشف بمسار Serpentine S-Pattern نظيف وتكويدها وربطها في ElectricalSystem
                    if (floorDetPlans.Count > 0)
                    {
                        var startRef = exitTargetPtsMm.Count > 0 ? exitTargetPtsMm[0] : floorDetPlans[0].PtMm;
                        var ptsOnly = floorDetPlans.Select(p0 => p0.PtMm).ToList();
                        var orderedIdx = EngineeringCodeCore.BuildCleanSerpentineIndices(ptsOnly, startRef, stripTolMm: 1600.0);

                        var orderedLoopPtsMm = new List<MepPt2D>();
                        var loopInstances = new List<ElementId>();

                        foreach (int idx in orderedIdx)
                        {
                            if (addrInCurLoop > maxPerLoop)
                            {
                                TryCreateFireAlarmCircuit(doc, loopInstances, report);
                                loopInstances.Clear();
                                globalLoopNo++;
                                addrInCurLoop = 1;
                            }

                            var item = floorDetPlans[idx];
                            string mark = $"L{globalLoopNo}-{item.CodeType}-{addrInCurLoop:00}";
                            if (item.Sym != null)
                            {
                                XYZ ptXyz = new XYZ(RevitUnitHelper.MmToFeet(item.PtMm.X), RevitUnitHelper.MmToFeet(item.PtMm.Y), RevitUnitHelper.MmToFeet(item.CeilZMm));
                                FamilyInstance fi = PlaceDevice(doc, item.Sym, ptXyz, lvl, 0.0, mark, $"Loop {globalLoopNo} | {item.RoomName} | NFPA 72");
                                if (fi != null)
                                {
                                    loopInstances.Add(fi.Id);
                                    if (item.CodeType == "SD") report.SmokeDetectorsPlaced++;
                                    else report.HeatOrMultiDetectorsPlaced++;
                                }
                            }
                            orderedLoopPtsMm.Add(item.PtMm);
                            addrInCurLoop++;
                        }

                        if (opts.CreateElectricalCircuits && loopInstances.Count > 0)
                            TryCreateFireAlarmCircuit(doc, loopInstances, report);

                        if (opts.DrawCleanLoopLinesOnPlan && floorView != null && orderedLoopPtsMm.Count >= 2)
                            DrawCleanSerpentineLoopOnPlan(doc, floorView, orderedLoopPtsMm, floorZMm, new Color(220, 40, 40));
                    }

                    // وضع حساسات CO بترتيب S-Pattern
                    if (floorCoPlans.Count > 0)
                    {
                        var startCo = exitTargetPtsMm.Count > 0 ? exitTargetPtsMm[0] : floorCoPlans[0].PtMm;
                        var coIdx = EngineeringCodeCore.BuildCleanSerpentineIndices(floorCoPlans.Select(p0 => p0.PtMm).ToList(), startCo, stripTolMm: 2500.0);
                        int coAddr = 1;
                        var coPathPts = new List<MepPt2D>();
                        foreach (int idx in coIdx)
                        {
                            var cp = floorCoPlans[idx];
                            XYZ ptXyz = new XYZ(RevitUnitHelper.MmToFeet(cp.PtMm.X), RevitUnitHelper.MmToFeet(cp.PtMm.Y), RevitUnitHelper.MmToFeet(cp.CeilZMm - 900.0));
                            if (PlaceDevice(doc, coSym, ptXyz, lvl, 0.0, $"CO-{fp.LevelName}-{coAddr:00}", $"CO Sensor @ 1.5m-2.1m | {cp.RoomName}") != null)
                                report.CoSensorsPlaced++;
                            coPathPts.Add(cp.PtMm);
                            coAddr++;
                        }
                        if (opts.DrawCleanLoopLinesOnPlan && floorView != null && coPathPts.Count >= 2)
                            DrawCleanSerpentineLoopOnPlan(doc, floorView, coPathPts, floorZMm, new Color(0, 185, 200));
                    }
                }

                // 2) وضع كواسر الزجاج (MCP @ 1.40m) والسرينات (Horn/Strobe @ 2.20m) بجوار كل باب مخرج/سلم
                if (opts.PlaceMcpAndSirens)
                {
                    int mcpIdx = 1, srnIdx = 1;
                    foreach (var ed in exitDoors)
                    {
                        double sideOffMm = (ed.WidthMm * 0.5) + 320.0;
                        XYZ mcpPt = new XYZ(
                            RevitUnitHelper.MmToFeet(ed.LocationMm.X + sideOffMm),
                            RevitUnitHelper.MmToFeet(ed.LocationMm.Y),
                            RevitUnitHelper.MmToFeet(floorZMm + opts.McpHeightMm));

                        if (mcpSym != null && PlaceDevice(doc, mcpSym, mcpPt, lvl, 0.0, $"L{globalLoopNo}-MCP-{mcpIdx:00}", "Manual Call Point @ 1.40m (SBC 801)") != null)
                        {
                            report.McpPlaced++;
                            mcpIdx++;
                        }

                        XYZ srnPt = new XYZ(
                            RevitUnitHelper.MmToFeet(ed.LocationMm.X + sideOffMm),
                            RevitUnitHelper.MmToFeet(ed.LocationMm.Y),
                            RevitUnitHelper.MmToFeet(floorZMm + opts.SirenHeightMm));

                        if (srnSym != null && PlaceDevice(doc, srnSym, srnPt, lvl, 0.0, $"SRN-{fp.LevelName}-{srnIdx:00}", "Horn/Strobe Siren @ 2.20m") != null)
                        {
                            report.SirensPlaced++;
                            srnIdx++;
                        }
                    }
                }

                // 3) توزيع إنارة الطوارئ (Emergency Lighting) في الطرقات والسلالم وغرف الميكانيكا والمواقف
                if (opts.GenerateEmergencyLighting && emSym != null)
                {
                    int emIdx = 1;
                    foreach (var rm in levelRooms)
                    {
                        bool needsEm = rm.Activity == RoomActivityKind.Corridor ||
                                       rm.Activity == RoomActivityKind.Lobby ||
                                       rm.Activity == RoomActivityKind.StairEnclosure ||
                                       rm.Activity == RoomActivityKind.ElectricalOrMech ||
                                       rm.Activity == RoomActivityKind.Parking ||
                                       rm.AreaM2 >= 60.0;
                        if (!needsEm) continue;

                        double spM = EngineeringCodeCore.GetEmergencyLightMaxSpacingM(rm.Activity);
                        var emGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, levelCols, 300.0);
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                        foreach (var pt in emGrid.Points)
                        {
                            XYZ emPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            if (PlaceDevice(doc, emSym, emPt, lvl, emGrid.DominantAngleRad, $"EM-{fp.LevelName}-{emIdx:00}", $"Emergency Light (BS 5266 / SBC 201) | {rm.RoomName}") != null)
                            {
                                report.EmergencyLightsPlaced++;
                                emIdx++;
                            }
                        }
                    }
                }

                // 4) توزيع لافتات EXIT Sign فوق المخارج + أسهم واتجاهات الهروب على طول الطرقات نحو أقرب مخرج
                if (opts.PlaceExitSignsAndDirections)
                {
                    int exIdx = 1;
                    foreach (var ed in exitDoors)
                    {
                        XYZ exPt = new XYZ(
                            RevitUnitHelper.MmToFeet(ed.LocationMm.X),
                            RevitUnitHelper.MmToFeet(ed.LocationMm.Y),
                            RevitUnitHelper.MmToFeet(floorZMm + opts.ExitSignHeightMm));
                        if (exitSym != null && PlaceDevice(doc, exitSym, exPt, lvl, 0.0, $"EXIT-{fp.LevelName}-{exIdx:00}", "Illuminated EXIT Sign @ 2.35m (SBC 201 Sec. 1013)") != null)
                        {
                            report.ExitSignsPlaced++;
                            exIdx++;
                        }
                    }

                    // وضع لافتات وأسهم اتجاهات الهروب في الطرقات موجهة تلقائياً نحو أقرب مخرج
                    if (exitTargetPtsMm.Count > 0)
                    {
                        int dirIdx = 1;
                        var corridors = levelRooms.Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby).ToList();
                        foreach (var cor in corridors)
                        {
                            var dirGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(cor.OuterBoundary, 12.0, 12.0, levelCols, 300.0);
                            double signZMm = floorZMm + Math.Min(opts.ExitSignHeightMm, cor.CeilingHeightMm - 150.0);

                            foreach (var pt in dirGrid.Points)
                            {
                                MepPt2D nearestExit = exitTargetPtsMm.OrderBy(e0 => e0.DistanceTo(pt)).First();
                                double angleToExit = Math.Atan2(nearestExit.Y - pt.Y, nearestExit.X - pt.X);

                                if (dirSym != null)
                                {
                                    XYZ dp = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(signZMm));
                                    if (PlaceDevice(doc, dirSym, dp, lvl, angleToExit, $"ESC-DIR-{fp.LevelName}-{dirIdx:00}", "Escape Direction Sign → Nearest Exit") != null)
                                    {
                                        report.EscapeDirectionSignsPlaced++;
                                        dirIdx++;
                                    }
                                }

                                // رسم سهم اتجاه هروب واضح باللون الأخضر على مسقط الدور
                                if (floorView != null)
                                    DrawEscapeArrowOnPlan(doc, floorView, pt, angleToExit, floorZMm, 1100.0);
                            }
                        }
                    }
                }
            }

            report.LoopsCreated = globalLoopNo;
            return report;
        }

        private static List<MepPt2D> CollectExistingAirTerminalsMm(Document doc)
        {
            var pts = new List<MepPt2D>();
            try
            {
                var terms = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_DuctTerminal)
                    .WhereElementIsNotElementType()
                    .ToList();
                foreach (var t in terms)
                {
                    if (t.Location is LocationPoint lp)
                        pts.Add(RevitUnitHelper.ToPt2DMm(lp.Point));
                }
            }
            catch { }
            return pts;
        }

        private static MepPt2D NudgeAwayFromDiffusers(MepPt2D pt, MepPolygon2D roomPoly, List<MepPt2D> diffusers, double minClearMm)
        {
            if (diffusers == null || diffusers.Count == 0) return pt;
            var hit = diffusers.FirstOrDefault(d0 => d0.DistanceTo(pt) < minClearMm);
            if (hit.X == 0.0 && hit.Y == 0.0 && diffusers.All(d0 => d0.DistanceTo(pt) >= minClearMm))
                return pt;

            double step = minClearMm + 150.0;
            MepPt2D[] cands =
            {
                new MepPt2D(pt.X + step, pt.Y), new MepPt2D(pt.X - step, pt.Y),
                new MepPt2D(pt.X, pt.Y + step), new MepPt2D(pt.X, pt.Y - step)
            };
            foreach (var c in cands)
            {
                if (roomPoly.ContainsPoint(c) && diffusers.All(d0 => d0.DistanceTo(c) >= minClearMm))
                    return c;
            }
            return pt;
        }

        private static void TryCreateFireAlarmCircuit(Document doc, List<ElementId> devIds, FireAlarmAndLightingReport report)
        {
            if (devIds == null || devIds.Count < 2) return;
            try
            {
                ElectricalSystem sys = ElectricalSystem.Create(doc, devIds, ElectricalSystemType.FireAlarm);
                if (sys != null) report.ElectricalCircuitsCreated++;
            }
            catch { }
        }

        private static void DrawCleanSerpentineLoopOnPlan(Document doc, ViewPlan view, List<MepPt2D> ptsMm, double zMm, Color rgb)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(rgb);
                ogs.SetProjectionLineWeight(3);

                double zFt = RevitUnitHelper.MmToFeet(zMm);
                for (int i = 0; i < ptsMm.Count - 1; i++)
                {
                    var a = ptsMm[i];
                    var b = ptsMm[i + 1];
                    if (a.DistanceTo(b) < 80.0) continue;

                    XYZ pa = new XYZ(RevitUnitHelper.MmToFeet(a.X), RevitUnitHelper.MmToFeet(a.Y), zFt);
                    XYZ pb = new XYZ(RevitUnitHelper.MmToFeet(b.X), RevitUnitHelper.MmToFeet(b.Y), zFt);
                    DetailCurve dc = doc.Create.NewDetailCurve(view, Line.CreateBound(pa, pb));
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        private static void DrawEscapeArrowOnPlan(Document doc, ViewPlan view, MepPt2D centerMm, double angleRad, double zMm, double lenMm)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(0, 195, 95));
                ogs.SetProjectionLineWeight(5);

                double zFt = RevitUnitHelper.MmToFeet(zMm);
                double ux = Math.Cos(angleRad), uy = Math.Sin(angleRad);
                double px = -uy, py = ux;
                double half = lenMm * 0.5;
                double head = lenMm * 0.32;

                XYZ pStart = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X - ux * half), RevitUnitHelper.MmToFeet(centerMm.Y - uy * half), zFt);
                XYZ pTip = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * half), RevitUnitHelper.MmToFeet(centerMm.Y + uy * half), zFt);
                XYZ pWing1 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) + px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) + py * head * 0.55), zFt);
                XYZ pWing2 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) - px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) - py * head * 0.55), zFt);

                DetailCurve s1 = doc.Create.NewDetailCurve(view, Line.CreateBound(pStart, pTip));
                DetailCurve w1 = doc.Create.NewDetailCurve(view, Line.CreateBound(pTip, pWing1));
                DetailCurve w2 = doc.Create.NewDetailCurve(view, Line.CreateBound(pTip, pWing2));
                if (s1 != null) view.SetElementOverrides(s1.Id, ogs);
                if (w1 != null) view.SetElementOverrides(w1.Id, ogs);
                if (w2 != null) view.SetElementOverrides(w2.Id, ogs);
            }
            catch { }
        }

        private static ViewPlan ResolveFloorPlanView(Document doc, MepFloorPlanItem fp)
        {
            if (fp.FloorPlanViewId > 0)
            {
                if (doc.GetElement(RevitUnitHelper.MakeId(fp.FloorPlanViewId)) is ViewPlan vp && !vp.IsTemplate)
                    return vp;
            }
            return doc.ActiveView as ViewPlan;
        }

        private static FamilyInstance PlaceDevice(Document doc, FamilySymbol sym, XYZ pt, Level lvl, double rotRad, string mark, string comments)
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

        private static FamilySymbol ResolveSymbol(Document doc, string mappedName, BuiltInCategory[] cats, params string[] keywords)
        {
            var filter = new ElementMulticategoryFilter(new List<BuiltInCategory>(cats));
            var syms = new FilteredElementCollector(doc).WherePasses(filter).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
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
