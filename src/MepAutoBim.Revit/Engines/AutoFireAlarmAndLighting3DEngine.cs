using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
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

        public double SmokeMaxSpacingM { get; set; } = 9.0;
        public double HeatMaxSpacingM { get; set; } = 7.0;
        public double CoMaxSpacingM { get; set; } = 15.0;
        public int MaxDevicesPerLoopWith20PctSpare { get; set; } = 100;
        public double McpHeightMm { get; set; } = 1400.0;
        public double SirenHeightMm { get; set; } = 2200.0;
        public double ExitSignHeightMm { get; set; } = 2350.0;
    }

    public class FireAlarmAndLightingReport
    {
        public string RunTag { get; set; } = "";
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
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"Run: {RunTag}  |  Levels Processed: {LevelsProcessed}\n" +
                $"• Smoke Detectors (SD): {SmokeDetectorsPlaced}  |  Heat/Multi (HD/MD): {HeatOrMultiDetectorsPlaced}  |  CO Sensors: {CoSensorsPlaced}\n" +
                $"• Manual Call Points (MCP @ 1.40m): {McpPlaced}  |  Horn/Strobes (@ 2.20m): {SirensPlaced}\n" +
                $"• Emergency Lighting: {EmergencyLightsPlaced}\n" +
                $"• EXIT Signs: {ExitSignsPlaced}  |  Escape Direction Signs: {EscapeDirectionSignsPlaced}\n" +
                $"• Addressable Loops (20% Spare): {LoopsCreated}  |  Revit Electrical Circuits: {ElectricalCircuitsCreated}";
            if (CreatedSheets.Count > 0)
                msg += "\n• Dedicated Sheets:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nNotes:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    public static class AutoFireAlarmAndLighting3DEngine
    {
        public static FireAlarmAndLightingReport BuildAlarmLightingAndExitSystem(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            FireAlarmAndLightingOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new FireAlarmAndLightingReport
            {
                RunTag = runSession != null ? runSession.RunTag : "FA-DIRECT"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            string runTag = report.RunTag;
            var existingDiffuserPtsMm = CollectExistingAirTerminalsMm(doc);

            int globalLoopNo = 1;
            int addrInCurLoop = 1;
            int maxPerLoop = Math.Max(20, opts.MaxDevicesPerLoopWith20PctSpare);
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int faFlIdx = 0;

            foreach (var fp in orderedFloors)
            {
                faFlIdx++;
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;
                MepStatusStrip.ReportRange($"Fire Alarm & EL: Floor {fp.LevelName} ({faFlIdx}/{orderedFloors.Count})...", faFlIdx - 1, orderedFloors.Count, 18, 90);

                ViewPlan floorView = runSession != null
                    ? runSession.GetViewForLevel(fp.LevelElementId, ResolveFloorPlanView(doc, fp))
                    : ResolveFloorPlanView(doc, fp);

                double floorZMm = fp.ElevationM * 1000.0;
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelStairs = scan.Stairs.Where(s0 => string.Equals(s0.LevelName, fp.LevelName, StringComparison.OrdinalIgnoreCase)).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();

                var exitTargetPtsMm = new List<MepPt2D>();
                var exitDoors = levelDoors.Where(d0 => d0.IsExitOrStairDoor || d0.IsExterior).ToList();
                foreach (var ed in exitDoors) exitTargetPtsMm.Add(ed.LocationMm.To2D());
                foreach (var st in levelStairs) exitTargetPtsMm.Add(st.CenterMm.To2D());

                // 1) الكواشف والـ CO
                var floorDetPlans = new List<(MepPt2D PtMm, double CeilZMm, string CodeType, StandardMepFamilyKind Kind, string MappedName, string RoomName)>();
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
                            StandardMepFamilyKind fk = isHeat ? StandardMepFamilyKind.HeatDetector : StandardMepFamilyKind.SmokeDetector;
                            string map = isHeat ? profile.HeatDetectorFamily : profile.SmokeDetectorFamily;
                            string typeLbl = isHeat ? "HD" : (isMulti ? "MD" : "SD");
                            floorDetPlans.Add((safePt, ceilZMm, typeLbl, fk, map, rm.RoomName));
                        }

                        if (rm.Activity == RoomActivityKind.Parking)
                        {
                            var coGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, opts.CoMaxSpacingM, opts.CoMaxSpacingM, levelCols, 350.0);
                            foreach (var cpt in coGrid.Points)
                                floorCoPlans.Add((cpt, ceilZMm, rm.RoomName));
                        }
                    }

                    if (floorDetPlans.Count > 0)
                    {
                        var startRef = exitTargetPtsMm.Count > 0 ? exitTargetPtsMm[0] : floorDetPlans[0].PtMm;
                        var orderedIdx = EngineeringCodeCore.BuildCleanSerpentineIndices(floorDetPlans.Select(p0 => p0.PtMm).ToList(), startRef, stripTolMm: 1600.0);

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
                            XYZ ptXyz = new XYZ(RevitUnitHelper.MmToFeet(item.PtMm.X), RevitUnitHelper.MmToFeet(item.PtMm.Y), RevitUnitHelper.MmToFeet(item.CeilZMm));
                            Element el = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, item.Kind, item.MappedName, ptXyz, lvl, 0.0, mark,
                                $"Loop {globalLoopNo} | {item.RoomName} | NFPA 72", runTag);
                            if (el != null)
                            {
                                if (el is FamilyInstance) loopInstances.Add(el.Id);
                                if (item.CodeType == "SD") report.SmokeDetectorsPlaced++;
                                else report.HeatOrMultiDetectorsPlaced++;
                            }
                            orderedLoopPtsMm.Add(item.PtMm);
                            addrInCurLoop++;
                        }

                        if (opts.CreateElectricalCircuits && loopInstances.Count > 0)
                            TryCreateFireAlarmCircuit(doc, loopInstances, report);

                        if (opts.DrawCleanLoopLinesOnPlan && floorView != null && orderedLoopPtsMm.Count >= 2)
                            DrawCleanSerpentineLoopOnPlan(doc, floorView, orderedLoopPtsMm, floorZMm, new Color(220, 40, 40));
                    }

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
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.CoSensor, profile.CoSensorFamily, ptXyz, lvl, 0.0,
                                $"CO-{fp.LevelName}-{coAddr:00}", $"CO Sensor | {cp.RoomName}", runTag) != null)
                                report.CoSensorsPlaced++;
                            coPathPts.Add(cp.PtMm);
                            coAddr++;
                        }
                        if (opts.DrawCleanLoopLinesOnPlan && floorView != null && coPathPts.Count >= 2)
                            DrawCleanSerpentineLoopOnPlan(doc, floorView, coPathPts, floorZMm, new Color(0, 185, 200));
                    }
                }

                // 2) MCP (1.40m) و Horn/Strobe (2.20m)
                if (opts.PlaceMcpAndSirens)
                {
                    int mcpIdx = 1, srnIdx = 1;
                    foreach (var ed in exitDoors)
                    {
                        double sideOffMm = (ed.WidthMm * 0.5) + 320.0;
                        XYZ mcpPt = new XYZ(RevitUnitHelper.MmToFeet(ed.LocationMm.X + sideOffMm), RevitUnitHelper.MmToFeet(ed.LocationMm.Y), RevitUnitHelper.MmToFeet(floorZMm + opts.McpHeightMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.ManualCallPoint, profile.ManualCallPointFamily,
                            mcpPt, lvl, 0.0, $"L{globalLoopNo}-MCP-{mcpIdx:00}", "Manual Call Point @ 1.40m", runTag) != null)
                        {
                            report.McpPlaced++; mcpIdx++;
                        }

                        XYZ srnPt = new XYZ(RevitUnitHelper.MmToFeet(ed.LocationMm.X + sideOffMm), RevitUnitHelper.MmToFeet(ed.LocationMm.Y), RevitUnitHelper.MmToFeet(floorZMm + opts.SirenHeightMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.HornStrobeSiren, profile.HornStrobeSirenFamily,
                            srnPt, lvl, 0.0, $"SRN-{fp.LevelName}-{srnIdx:00}", "Horn/Strobe Siren @ 2.20m", runTag) != null)
                        {
                            report.SirensPlaced++; srnIdx++;
                        }
                    }
                }

                // 3) إنارة الطوارئ
                if (opts.GenerateEmergencyLighting)
                {
                    int emIdx = 1;
                    foreach (var rm in levelRooms)
                    {
                        bool needsEm = rm.Activity == RoomActivityKind.Corridor || rm.Activity == RoomActivityKind.Lobby ||
                                       rm.Activity == RoomActivityKind.StairEnclosure || rm.Activity == RoomActivityKind.ElectricalOrMech ||
                                       rm.Activity == RoomActivityKind.Parking || rm.AreaM2 >= 60.0;
                        if (!needsEm) continue;

                        double spM = EngineeringCodeCore.GetEmergencyLightMaxSpacingM(rm.Activity);
                        var emGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, levelCols, 300.0);
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                        foreach (var pt in emGrid.Points)
                        {
                            XYZ emPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.EmergencyLight, profile.EmergencyLightFamily,
                                emPt, lvl, emGrid.DominantAngleRad, $"EM-{fp.LevelName}-{emIdx:00}",
                                $"Emergency Light (BS 5266) | {rm.RoomName}", runTag) != null)
                            {
                                report.EmergencyLightsPlaced++; emIdx++;
                            }
                        }
                    }
                }

                // 4) لافتات EXIT + اتجاهات الهروب
                if (opts.PlaceExitSignsAndDirections)
                {
                    int exIdx = 1;
                    foreach (var ed in exitDoors)
                    {
                        XYZ exPt = new XYZ(RevitUnitHelper.MmToFeet(ed.LocationMm.X), RevitUnitHelper.MmToFeet(ed.LocationMm.Y), RevitUnitHelper.MmToFeet(floorZMm + opts.ExitSignHeightMm));
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.ExitSign, profile.ExitSignFamily,
                            exPt, lvl, 0.0, $"EXIT-{fp.LevelName}-{exIdx:00}", "Illuminated EXIT Sign @ 2.35m", runTag) != null)
                        {
                            report.ExitSignsPlaced++; exIdx++;
                        }
                    }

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

                                XYZ dp = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(signZMm));
                                if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                    doc, floorView, StandardMepFamilyKind.EscapeDirectionSign, profile.EscapeDirectionSignFamily,
                                    dp, lvl, angleToExit, $"ESC-DIR-{fp.LevelName}-{dirIdx:00}", "Escape Direction Sign → Nearest Exit", runTag) != null)
                                {
                                    report.EscapeDirectionSignsPlaced++; dirIdx++;
                                }

                                if (floorView != null)
                                    DrawEscapeArrowOnPlan(doc, floorView, pt, angleToExit, floorZMm, 1100.0);
                            }
                        }
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.LoopsCreated = globalLoopNo;
            return report;
        }

        private static List<MepPt2D> CollectExistingAirTerminalsMm(Document doc)
        {
            var pts = new List<MepPt2D>();
            try
            {
                var terms = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_DuctTerminal).WhereElementIsNotElementType().ToList();
                foreach (var t in terms)
                    if (t.Location is LocationPoint lp) pts.Add(RevitUnitHelper.ToPt2DMm(lp.Point));
            }
            catch { }
            return pts;
        }

        private static MepPt2D NudgeAwayFromDiffusers(MepPt2D pt, MepPolygon2D roomPoly, List<MepPt2D> diffusers, double minClearMm)
        {
            if (diffusers == null || diffusers.Count == 0 || diffusers.All(d0 => d0.DistanceTo(pt) >= minClearMm)) return pt;
            double step = minClearMm + 150.0;
            MepPt2D[] cands = { new MepPt2D(pt.X + step, pt.Y), new MepPt2D(pt.X - step, pt.Y), new MepPt2D(pt.X, pt.Y + step), new MepPt2D(pt.X, pt.Y - step) };
            foreach (var c in cands)
                if (roomPoly.ContainsPoint(c) && diffusers.All(d0 => d0.DistanceTo(c) >= minClearMm)) return c;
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

                // مسار متعامد 90° صارم (Manhattan Orthogonal Routing) — يمنع تماماً أي خط مائل في إنذار الحريق!
                var orthoSegs = OrthogonalRouterHelper.BuildOrthogonalAlarmWireSegments(ptsMm, corridorSpineYMm: null);
                double zFt = RevitUnitHelper.MmToFeet(zMm);
                foreach (var seg in orthoSegs)
                {
                    if (seg.A.DistanceTo(seg.B) < 40.0) continue;
                    DetailCurve dc = doc.Create.NewDetailCurve(view, Line.CreateBound(
                        new XYZ(RevitUnitHelper.MmToFeet(seg.A.X), RevitUnitHelper.MmToFeet(seg.A.Y), zFt),
                        new XYZ(RevitUnitHelper.MmToFeet(seg.B.X), RevitUnitHelper.MmToFeet(seg.B.Y), zFt)));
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
                double half = lenMm * 0.5, head = lenMm * 0.32;

                XYZ pStart = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X - ux * half), RevitUnitHelper.MmToFeet(centerMm.Y - uy * half), zFt);
                XYZ pTip = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * half), RevitUnitHelper.MmToFeet(centerMm.Y + uy * half), zFt);
                XYZ pW1 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) + px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) + py * head * 0.55), zFt);
                XYZ pW2 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) - px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) - py * head * 0.55), zFt);

                foreach (var ln in new[] { Line.CreateBound(pStart, pTip), Line.CreateBound(pTip, pW1), Line.CreateBound(pTip, pW2) })
                {
                    DetailCurve dc = doc.Create.NewDetailCurve(view, ln);
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        private static ViewPlan ResolveFloorPlanView(Document doc, MepFloorPlanItem fp)
        {
            if (fp.FloorPlanViewId > 0 && doc.GetElement(RevitUnitHelper.MakeId(fp.FloorPlanViewId)) is ViewPlan vp && !vp.IsTemplate)
                return vp;
            return doc.ActiveView as ViewPlan;
        }
    }
}
