using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class FireNetwork3DOptions
    {
        public FireHazardClass HazardClass { get; set; } = FireHazardClass.OrdinaryHazard;
        public bool UseThreeLevelTreeDistribution { get; set; } = true; // Main 6" -> Sub-Mains every 20m -> L/R Branches (2" -> 1.5" -> 1")
        public double FeedMainDnMm { get; set; } = 150.0;               // 6 inch default
        public double SubMainSpacingM { get; set; } = 20.0;             // كل 20 متر خط فرعي Sub-Main
        public double SubMainDnMm { get; set; } = 80.0;                 // 3 inch (0 = Auto NFPA 13)
        public double MaxBranchDnMm { get; set; } = 50.0;               // 2 inch max -> steps down to 40 (1.5") / 32 / 25
        public double OverrideBranchSpacingM { get; set; } = 0.0;       // 0 = Auto from Hazard class

        public bool GenerateSprinklers { get; set; } = true;
        public bool GenerateFhcNetwork { get; set; } = true;
        public bool GenerateFireExtinguishers { get; set; } = true;
        public bool PlaceZcvTdvPrvBreeching { get; set; } = false; // إزالة الزون كنترول/الفانة العشوائية في البداية افتراضياً
        public double NetworkOffsetAboveCeilingMm { get; set; } = 380.0;
        public double OverrideSprinklerCeilingLevelM { get; set; } = 0.0;
        public double OverrideMainPipeLevelM { get; set; } = 0.0;
        public double FhcMountingHeightMm { get; set; } = 1350.0;
        public double FhcCoverageSpacingM { get; set; } = 30.0;   // مسافة تغطية صندوق الحريق لأسوأ نقطة = 30 م (100 GPM)
        public double FhcBranchDnMm { get; set; } = 50.0;         // قطر فرع الصندوق: 50 مم (2") أو 40 مم (1.5")
        public double ExtinguisherMaxTravelM { get; set; } = 22.0; // مسافة تغطية طفاية الحريق = 22 م (وطفاية داخل الغرف > 22 م)
        public HashSet<long> ExcludedCleanAgentRoomIds { get; set; } = new HashSet<long>();
    }

    public class FireNetwork3DReport
    {
        public string RunTag { get; set; } = "";
        public int LevelsProcessed { get; set; }
        public int SubMainsCreated { get; set; }
        public int SprinklersPlaced { get; set; }
        public int SprinklersConnected { get; set; }
        public int FhcPlaced { get; set; }
        public int ExtinguishersPlaced { get; set; }
        public int CleanAgentRoomsSkipped { get; set; }
        public int PipesCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TeesCreated { get; set; }
        public int CrossesCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int AccessoriesPlaced { get; set; }
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"Run: {RunTag}  |  Levels Processed: {LevelsProcessed}\n" +
                $"• Sub-Mains: {SubMainsCreated}  |  Sprinklers: {SprinklersPlaced} (TAB Connected: {SprinklersConnected})\n" +
                $"• Corridor FHC (30m): {FhcPlaced}  |  Fire Extinguishers (22m): {ExtinguishersPlaced}\n" +
                $"• Pipes Created: {PipesCreated}  |  Clean-Agent Rooms Excluded: {CleanAgentRoomsSkipped}\n" +
                $"• Fittings: Elbows={ElbowsCreated} | Tees={TeesCreated} | Crosses={CrossesCreated} | Reducers={TransitionsCreated}\n" +
                $"• Accessories (TDV / PRV): {AccessoriesPlaced}";
            if (CreatedSheets.Count > 0)
                msg += "\n• Dedicated Sheets:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nNotes:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    internal class PlacedSprinklerNode
    {
        public MepPt2D PtMm { get; set; }
        public double CeilZMm { get; set; }
        public Element Element { get; set; }
        public Connector PipeConnector { get; set; }
        public XYZ TopConnectXyz { get; set; }
    }

    /// <summary>
    /// محرك مكافحة الحريق ثلاثي الأبعاد الكامل (v1.5.0 — شبكة مترابطة 100% لعمل TAB):
    /// • كل الرشاشات بفاميليز واقعية ثلاثية الأبعاد مع Pipe Connector حقيقي
    /// • ربط الرايزر → الرئيسي Feed Main → Sub-Mains → البرانشات يمين وشمال → Drops → الرشاشات
    ///   عبر NewTeeFitting / NewCrossFitting / NewElbowFitting / NewTransitionFitting / ConnectTo
    ///   بحيث عند الوقوف على أي ماسورة والضغط على TAB يتحدد كامل النظام مرتبطاً ككتلة واحدة!
    /// </summary>
    public static class AutoFireFighting3DEngine
    {
        public static FireNetwork3DReport BuildCompleteNetworkFromRiser(
            Document doc,
            XYZ riserPointFeet,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            FireNetwork3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new FireNetwork3DReport
            {
                RunTag = runSession != null ? runSession.RunTag : "FF-DIRECT"
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            PipeType basePipeType = ResolvePipeType(doc, profile.FirePipeTypeName);
            PipingSystemType sysType = ResolveFireSystemType(doc, profile.FirePipingSystemName);

            if (basePipeType == null || sysType == null)
            {
                report.Notes.Add("No suitable PipeType or PipingSystemType found in project.");
                return report;
            }

            // تجهيز PipeType مخصص للحريق بتيهات وكيعان ومساليب شاملة لجميع الأقطار (1" حتى 6") حتى لا يفشل أي Tee مقاس 1 بوصة!
            PipeType pipeType = MepNetworkConnectivityHelper.EnsureAllSizeFirePipeType(doc, basePipeType);

            var rtCheck = RevitFamilyCatalogHelper.CheckPipeRoutingPreferences(doc, pipeType.Name);
            if (!rtCheck.IsComplete)
                report.Notes.Add($"Routing Preferences Notice ({pipeType.Name}): {rtCheck.SummaryText}");

            string runTag = report.RunTag;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            double topElevM = orderedFloors.Max(f0 => f0.ElevationM);
            double botElevM = orderedFloors.Min(f0 => f0.ElevationM);
            int totalFloors = orderedFloors.Count;

            ElementId pipeTypeId = pipeType.Id;
            ElementId sysTypeId = sysType.Id;
            double riserXFt = riserPointFeet.X;
            double riserYFt = riserPointFeet.Y;
            double riserDnMm = Math.Max(100.0, opts.FeedMainDnMm);

            EngineeringCodeCore.GetSprinklerMaxSpacing(opts.HazardClass, out double maxSxM, out double maxSyM, out _);
            if (opts.OverrideBranchSpacingM >= 1.8 && opts.OverrideBranchSpacingM <= 5.5)
            {
                maxSxM = opts.OverrideBranchSpacingM;
                maxSyM = opts.OverrideBranchSpacingM;
            }

            double subMainSpacingMm = Math.Max(6000.0, opts.SubMainSpacingM * 1000.0);
            double maxBranchDn = Math.Max(25.0, opts.MaxBranchDnMm);

            // تجهيز مناسيب الشبكة لكل دور مع احترام منسوب السقف/الرشاشات (أوطى ليفل) ومنسوب الماسورة العمومية 6" (أعلى ليفل)!
            var floorNetZFt = new List<double>();
            foreach (var fp in orderedFloors)
            {
                var lRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                double autoCeilH = lRooms.Count > 0 ? lRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                double effCeilH = opts.OverrideSprinklerCeilingLevelM > 1.5
                    ? (opts.OverrideSprinklerCeilingLevelM * 1000.0)
                    : autoCeilH;
                double effMainH = opts.OverrideMainPipeLevelM > 1.8
                    ? Math.Max(effCeilH + 280.0, opts.OverrideMainPipeLevelM * 1000.0)
                    : (effCeilH + opts.NetworkOffsetAboveCeilingMm);

                floorNetZFt.Add(RevitUnitHelper.MmToFeet(fp.ElevationM * 1000.0 + effMainH));
            }

            // تم إزالة الصندوق/الفانة العشوائية أسفل الرايزر — شبكة FHC تتفرع مباشرة قبل الزون كنترول من الرايزر 6"

            double prevRiserTopZFt = RevitUnitHelper.MmToFeet((botElevM * 1000.0) - 200.0);
            Pipe prevRiserSeg = null;
            double riserTrimFt = RevitUnitHelper.MmToFeet(110.0);

            for (int fIdx = 0; fIdx < orderedFloors.Count; fIdx++)
            {
                var fp = orderedFloors[fIdx];
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                MepStatusStrip.ReportRange($"Fire 3D: Floor {fp.LevelName} ({fIdx + 1}/{orderedFloors.Count}) — Sprinklers & Piping...", fIdx, orderedFloors.Count, 15, 86);
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);
                double floorZMm = fp.ElevationM * 1000.0;
                double netZFt = floorNetZFt[fIdx];
                bool hasFloorAbove = fIdx < orderedFloors.Count - 1;

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();

                // 1) بناء مقطع الرايزر الصاعد حتى منسوب هذا الدور
                XYZ rBot = new XYZ(riserXFt, riserYFt, prevRiserTopZFt);
                XYZ rTopBelowNode = new XYZ(riserXFt, riserYFt, netZFt - (hasFloorAbove ? riserTrimFt : 0.0));
                Pipe curRiserIn = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, rBot, rTopBelowNode, riserDnMm, runTag, $"Fire Riser ({fp.LevelName})");
                if (curRiserIn != null)
                {
                    report.PipesCreated++;
                    if (prevRiserSeg != null)
                        MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevRiserSeg, curRiserIn, rBot);
                }

                Pipe nextRiserUp = null;
                if (hasFloorAbove)
                {
                    XYZ rUpStart = new XYZ(riserXFt, riserYFt, netZFt + riserTrimFt);
                    double nextZ = floorNetZFt[fIdx + 1] - riserTrimFt;
                    if (nextZ > rUpStart.Z + RevitUnitHelper.MmToFeet(150.0))
                    {
                        nextRiserUp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, rUpStart, new XYZ(riserXFt, riserYFt, nextZ), riserDnMm, runTag, "Fire Riser Cont.");
                        if (nextRiserUp != null) report.PipesCreated++;
                        prevRiserTopZFt = nextZ;
                        prevRiserSeg = nextRiserUp;
                    }
                }

                // A) PRV فقط للأبراج العالية عند التفعيل (وتم إزالة ZCV العشوائية أمام الرايزر)
                if (opts.PlaceZcvTdvPrvBreeching)
                {
                    double distFromTopM = topElevM - fp.ElevationM;
                    if (EngineeringCodeCore.RequiresFhcPrv(totalFloors, distFromTopM))
                    {
                        XYZ prvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(900.0), riserYFt, netZFt);
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.PressureReducingValve, profile.PressureReducingValveFamily,
                            prvPt, lvl, 0.0, $"PRV-{fp.LevelName}", "Pressure Reducing Valve (NFPA 14)", runTag) != null)
                            report.AccessoriesPlaced++;
                    }
                }

                // B) شبكة الرشاشات 3D المترابطة 100% (Riser -> Feed Main -> Sub-Mains -> L/R Branches -> Tees/Elbows -> Drops -> Sprinklers)
                if (opts.GenerateSprinklers && levelRooms.Count > 0)
                {
                    var placedNodes = new List<PlacedSprinklerNode>();
                    foreach (var rm in levelRooms)
                    {
                        if (rm.IsCleanAgentRoom || (opts.ExcludedCleanAgentRoomIds != null && opts.ExcludedCleanAgentRoomIds.Contains(rm.SourceElementId)))
                        {
                            report.CleanAgentRoomsSkipped++;
                            continue;
                        }
                        if (rm.Activity == RoomActivityKind.ElectricalOrMech) continue;
                        var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSxM, maxSyM, levelCols, 300.0);
                        double ceilZMm = opts.OverrideSprinklerCeilingLevelM > 1.5 ? (floorZMm + opts.OverrideSprinklerCeilingLevelM * 1000.0) : (rm.LevelElevationMm + rm.CeilingHeightMm);
                        foreach (var pt in grid.Points)
                        {
                            XYZ spkPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            Element spkEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.PendentSprinkler, profile.SprinklerPendentFamily,
                                spkPt, lvl, 0.0, $"SPK-{fp.LevelName}-{report.SprinklersPlaced + 1:000}",
                                "NFPA 13 Auto Sprinkler", runTag);
                            if (spkEl != null)
                            {
                                report.SprinklersPlaced++;
                                Connector spkConn = MepNetworkConnectivityHelper.GetPrimaryConnector(spkEl, Domain.DomainPiping);
                                placedNodes.Add(new PlacedSprinklerNode
                                {
                                    PtMm = pt,
                                    CeilZMm = ceilZMm,
                                    Element = spkEl,
                                    PipeConnector = spkConn,
                                    TopConnectXyz = spkConn != null ? spkConn.Origin : (spkPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(52.0)))
                                });
                            }
                        }
                    }

                    if (placedNodes.Count > 0)
                    {
                        XYZ farthestPt = BuildConnectedFireTreeForFloor(
                            doc, lvl, sysTypeId, pipeTypeId,
                            riserXFt, riserYFt, netZFt,
                            curRiserIn, nextRiserUp,
                            placedNodes, opts, maxSyM, subMainSpacingMm, maxBranchDn,
                            runTag, report);

                        if (opts.PlaceZcvTdvPrvBreeching && farthestPt != null)
                        {
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.TestDrainValve, profile.TestDrainValveFamily,
                                farthestPt, lvl, 0.0, $"TDV-{fp.LevelName}", "Test & Drain Valve (NFPA 13)", runTag) != null)
                                report.AccessoriesPlaced++;
                        }
                    }
                }

                // C) شبكة صناديق الحريق FHC الذكية (اكتشاف تلقائي للطرقات الرئيسية + تغطية أسوأ مسار 30م + سحب قبل الزون كنترول من الرايزر 6"!)
                var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var mainCorridors = DiscoverMainCorridors(levelRooms, levelWalls);

                MepStatusStrip.ReportRange($"Fire 3D: Floor {fp.LevelName} — Corridor FHCs & Extinguishers...", fIdx * 2 + 1, orderedFloors.Count * 2, 15, 90);
                if (opts.GenerateFhcNetwork && levelRooms.Count > 0)
                {
                    var fhcLocs = ComputeOptimalCorridorLocationsByWorstCaseReach(
                        mainCorridors, levelRooms, levelWalls, levelDoors, opts.FhcCoverageSpacingM, placeInLargeRoomsIfUnreachable: false);

                    double fhcZFt = RevitUnitHelper.MmToFeet(floorZMm + opts.FhcMountingHeightMm);
                    // خط FHC يأخذ من الرايزر الرئيسي 6" قبل الـ ZCV (أعلى منسوب الشبكة بـ 180 مم لعزل مساره عن الرشاشات تماماً!)
                    double fhcHeaderZFt = netZFt + RevitUnitHelper.MmToFeet(180.0);
                    double fhcBranchDn = (opts.FhcBranchDnMm >= 38.0 && opts.FhcBranchDnMm <= 65.0) ? opts.FhcBranchDnMm : 50.0;

                    var placedFhcTargets = new List<(XYZ ConnectPtFt, Connector PipeConn)>();
                    foreach (var loc in fhcLocs)
                    {
                        // صندوق الحريق 800×260×800 يرتفع قاعه عند 950 مم (منتصفه 1.35م، وأعلاه 1.75م)
                        XYZ fhcBasePt = new XYZ(RevitUnitHelper.MmToFeet(loc.PtMm.X), RevitUnitHelper.MmToFeet(loc.PtMm.Y), RevitUnitHelper.MmToFeet(floorZMm + Math.Max(800.0, opts.FhcMountingHeightMm - 400.0)));
                        Element fhcEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.FireHoseCabinet, profile.FireHoseCabinetFamily,
                            fhcBasePt, lvl, loc.RotRad - Math.PI * 0.5, $"FHC-{fp.LevelName}-{report.FhcPlaced + 1:00}",
                            $"Fire Hose Cabinet 100 GPM (DN{fhcBranchDn:0} | 30m Corridor Coverage | Upstream of ZCV)", runTag);
                        if (fhcEl != null) report.FhcPlaced++;
                        Connector fhcConn = MepNetworkConnectivityHelper.GetPrimaryConnector(fhcEl, Domain.DomainPiping);
                        XYZ dropTargetPt = fhcConn != null ? fhcConn.Origin : (fhcBasePt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(800.0)));
                        placedFhcTargets.Add((dropTargetPt, fhcConn));
                    }

                    if (placedFhcTargets.Count > 0)
                    {
                        BuildDedicatedFhcPipingNetworkUpstreamOfZcv(
                            doc, lvl, sysTypeId, pipeTypeId, curRiserIn,
                            riserXFt, riserYFt, netZFt, fhcHeaderZFt, placedFhcTargets, fhcBranchDn, runTag, report);
                    }
                }

                // D) توزيع طفايات الحريق الذكي (في الطرقات كل 22 م + تلقائياً داخل أي غرفة طولها/أبعد مسارها > 22 م!)
                if (opts.GenerateFireExtinguishers && levelRooms.Count > 0)
                {
                    var extLocs = ComputeOptimalCorridorLocationsByWorstCaseReach(
                        mainCorridors, levelRooms, levelWalls, levelDoors, opts.ExtinguisherMaxTravelM, placeInLargeRoomsIfUnreachable: true);

                    double extZFt = RevitUnitHelper.MmToFeet(floorZMm + 1100.0); // تركيب جداري على ارتفاع 1.10 م
                    foreach (var eloc in extLocs)
                    {
                        XYZ extPt = new XYZ(RevitUnitHelper.MmToFeet(eloc.PtMm.X), RevitUnitHelper.MmToFeet(eloc.PtMm.Y), extZFt);
                        string scopeNote = eloc.IsInsideLargeRoom ? "Inside Large Room (>22m)" : "Corridor Coverage (<=22m)";
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.FireExtinguisher, "",
                            extPt, lvl, eloc.RotRad, $"FE-{fp.LevelName}-{report.ExtinguishersPlaced + 1:00}",
                            $"Fire Extinguisher ABC 6kg (NFPA 10 | {scopeNote})", runTag) != null)
                            report.ExtinguishersPlaced++;
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            return report;
        }

        /// <summary>
        /// يبني الشجرة المترابطة بالكامل على منسوب واحد (netZFt) بـ Tees و Crosses و Elbows و Transitions حقيقية
        /// حتى يحدد زر TAB الشبكة كلها من الرايزر حتى آخر رشاش!
        /// </summary>
        private static XYZ BuildConnectedFireTreeForFloor(
            Document doc,
            Level lvl,
            ElementId sysTypeId,
            ElementId pipeTypeId,
            double riserXFt,
            double riserYFt,
            double netZFt,
            Pipe riserIn,
            Pipe riserUp,
            List<PlacedSprinklerNode> allNodes,
            FireNetwork3DOptions opts,
            double maxSyM,
            double subMainSpacingMm,
            double maxBranchDn,
            string runTag,
            FireNetwork3DReport report)
        {
            double minXMm = allNodes.Min(s0 => s0.PtMm.X);
            double maxXMm = allNodes.Max(s0 => s0.PtMm.X);
            double spanXMm = Math.Max(1000.0, maxXMm - minXMm);
            int bayCount = opts.UseThreeLevelTreeDistribution
                ? Math.Max(1, (int)Math.Ceiling(spanXMm / subMainSpacingMm))
                : 1;
            double actualBayWMm = spanXMm / bayCount;

            double riserXMm = RevitUnitHelper.FeetToMm(riserXFt);
            double riserYMm = RevitUnitHelper.FeetToMm(riserYFt);

            var bayGroups = new List<(double SubMainXMm, List<PlacedSprinklerNode> Heads)>();
            for (int b = 0; b < bayCount; b++)
            {
                double bx0 = minXMm + b * actualBayWMm;
                double bx1 = (b == bayCount - 1) ? (maxXMm + 10.0) : (bx0 + actualBayWMm);
                var inBay = allNodes.Where(s0 => s0.PtMm.X >= bx0 - 1.0 && s0.PtMm.X < bx1).ToList();
                if (inBay.Count == 0) continue;

                double subXMm = bayCount == 1 ? riserXMm : (bx0 + bx1) * 0.5;
                bayGroups.Add((subXMm, inBay));
            }

            // فصل النطاقات إلى يمين الرايزر وشمال الرايزر بحيث يمتد Feed Main بخط مستقيم نظيف بدون ارتداد عكسي
            var rightBays = bayGroups.Where(g0 => g0.SubMainXMm >= riserXMm - 50.0).OrderBy(g0 => g0.SubMainXMm).ToList();
            var leftBays = bayGroups.Where(g0 => g0.SubMainXMm < riserXMm - 50.0).OrderByDescending(g0 => g0.SubMainXMm).ToList();

            XYZ riserNode = new XYZ(riserXFt, riserYFt, netZFt);
            XYZ farthestPt = riserNode;
            double trimFeedFt = RevitUnitHelper.MmToFeet(95.0);

            Pipe firstRightFeed = null;
            Pipe firstLeftFeed = null;

            foreach (var feedDirPair in new[] { (DirSign: 1.0, Bays: rightBays), (DirSign: -1.0, Bays: leftBays) })
            {
                var bays = feedDirPair.Bays;
                if (bays.Count == 0) continue;
                double signX = feedDirPair.DirSign;

                // بناء مقاطع Feed Main بين الرايزر وكل Sub-Main في هذا الاتجاه
                var feedSegs = new List<Pipe>();
                var feedNodes = new List<XYZ>();
                int remHeads = bays.Sum(b0 => b0.Heads.Count);

                for (int i = 0; i < bays.Count; i++)
                {
                    double xPrev = (i == 0) ? riserXFt : RevitUnitHelper.MmToFeet(bays[i - 1].SubMainXMm);
                    double xNext = RevitUnitHelper.MmToFeet(bays[i].SubMainXMm);
                    bool isLastBay = (i == bays.Count - 1);

                    double startOff = (i == 0 && Math.Abs(xNext - xPrev) > trimFeedFt * 2.5) ? trimFeedFt : (i > 0 ? trimFeedFt : 0.0);
                    double endOff = (!isLastBay && Math.Abs(xNext - xPrev) > trimFeedFt * 2.5) ? trimFeedFt : 0.0;

                    XYZ p1 = new XYZ(xPrev + signX * startOff, riserYFt, netZFt);
                    XYZ p2 = new XYZ(xNext - signX * endOff, riserYFt, netZFt);

                    double feedDn = Math.Max(opts.FeedMainDnMm, EngineeringCodeCore.GetFirePipeDnMm(remHeads));
                    Pipe fp = null;
                    if (p1.DistanceTo(p2) > RevitUnitHelper.MmToFeet(120.0))
                    {
                        fp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, p1, p2, feedDn, runTag, $"Feed Main DN{feedDn:0}");
                        if (fp != null) report.PipesCreated++;
                    }
                    feedSegs.Add(fp);
                    feedNodes.Add(new XYZ(xNext, riserYFt, netZFt));
                    remHeads -= bays[i].Heads.Count;
                }

                if (signX > 0) firstRightFeed = feedSegs.FirstOrDefault(p0 => p0 != null);
                else firstLeftFeed = feedSegs.FirstOrDefault(p0 => p0 != null);

                // بناء كل Sub-Main عمودياً من feedNodes[i] وربطه فعلياً بالـ Feed Main بـ Tee / Cross / Elbow
                for (int i = 0; i < bays.Count; i++)
                {
                    var bay = bays[i];
                    XYZ fNode = feedNodes[i];
                    Pipe fIn = feedSegs[i];
                    Pipe fOut = (i + 1 < feedSegs.Count) ? feedSegs[i + 1] : null;

                    report.SubMainsCreated++;
                    var rows = GroupIntoRowsMm(bay.Heads, tolMm: Math.Max(900.0, maxSyM * 320.0));
                    var rowsUp = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) >= riserYMm - 50.0).OrderBy(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();
                    var rowsDown = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) < riserYMm - 50.0).OrderByDescending(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();

                    Pipe firstSubUp = rowsUp.Count > 0
                        ? BuildConnectedSubMainHalf(doc, lvl, sysTypeId, pipeTypeId, fNode, +1.0, bay.SubMainXMm, rowsUp, opts, maxBranchDn, runTag, report, ref farthestPt)
                        : null;
                    Pipe firstSubDown = rowsDown.Count > 0
                        ? BuildConnectedSubMainHalf(doc, lvl, sysTypeId, pipeTypeId, fNode, -1.0, bay.SubMainXMm, rowsDown, opts, maxBranchDn, runTag, report, ref farthestPt)
                        : null;

                    // ربط fIn / fOut / firstSubUp / firstSubDown عند fNode
                    ConnectFourWayPipeJunction(doc, fIn, fOut, firstSubUp, firstSubDown, fNode, report);
                }
            }

            // ربط الرايزر الرئيسي بـ Feed Main عند riserNode (Tee أو Cross أو Elbow)
            ConnectFourWayPipeJunction(doc, riserIn, riserUp, firstRightFeed, firstLeftFeed, riserNode, report);

            return farthestPt;
        }

        /// <summary>
        /// يبني نصف Sub-Main كخط واحد مستمر (List<Pipe>) ثم يقسمه بدقة بـ BreakPipeAndConnectTeeInList + doc.Regenerate():
        /// • يمنع تماماً تكرار خطوط البرانش (لا يوجد أي محاولة Cross فاشلة تترك خطوطاً مزدوجة!)
        /// • عند وجود رشاشات يمين وشمال في نفس الصف: يركّب Tee للجهة اليمين عند rowY و Tee مستقل للجهة الشمال بإزاحة 300 مم على الـ Sub-Main
        ///   (مع وصلة إزاحة نظيفة بجانب الـ Sub-Main ليمشي خط واحد مستقيم فوق كل رشاشات الجهة الشمال!)
        /// </summary>
        private static Pipe BuildConnectedSubMainHalf(
            Document doc,
            Level lvl,
            ElementId sysTypeId,
            ElementId pipeTypeId,
            XYZ startNode,
            double signY,
            double subMainXMm,
            List<List<PlacedSprinklerNode>> dirRows,
            FireNetwork3DOptions opts,
            double maxBranchDn,
            string runTag,
            FireNetwork3DReport report,
            ref XYZ farthestPt)
        {
            if (dirRows == null || dirRows.Count == 0) return null;

            double subXFt = startNode.X;
            double netZFt = startNode.Z;
            int totalSubHeads = dirRows.Sum(r0 => r0.Count);
            double firstAutoDn = EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, totalSubHeads));
            double maxSubDn = opts.SubMainDnMm > 20.0 ? Math.Max(opts.SubMainDnMm, Math.Min(opts.FeedMainDnMm, firstAutoDn)) : firstAutoDn;

            double startTrimFt = RevitUnitHelper.MmToFeet(Math.Max(100.0, maxSubDn * 0.9));

            // 1) توحيد محور Y لكل صف (بدون أي Stagger أو لف ودوران بكوعين!) لتركيب 4-Way Cross (4y) في الوسط و Bullhead Tee في آخر صف!
            var rowYList = new List<(double RowYFt, int HeadCount)>();
            foreach (var row in dirRows)
            {
                double unifiedYFt = row.Average(p0 => p0.TopConnectXyz.Y);
                rowYList.Add((unifiedYFt, row.Count));
            }

            // تجميع الصفوف في نطاقات قطر متدرجة للـ Sub-Main وفق NFPA 13 (4" → 3" → 2.5" → 2")
            var subZones = new List<(double DnMm, int StartRow, int EndRow)>();
            int remHeads = totalSubHeads;
            int zStart = 0;
            double zDn = Math.Min(opts.FeedMainDnMm, Math.Max(50.0, EngineeringCodeCore.GetFirePipeDnMm(remHeads)));
            if (opts.SubMainDnMm > 20.0 && zStart == 0) zDn = Math.Max(zDn, Math.Min(opts.FeedMainDnMm, opts.SubMainDnMm));

            for (int r = 1; r < dirRows.Count; r++)
            {
                remHeads -= dirRows[r - 1].Count;
                double nextDn = Math.Min(zDn, Math.Max(50.0, EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, remHeads))));
                if (Math.Abs(nextDn - zDn) > 1.0)
                {
                    subZones.Add((zDn, zStart, r - 1));
                    zStart = r;
                    zDn = nextDn;
                }
            }
            subZones.Add((zDn, zStart, dirRows.Count - 1));

            // إنشاء مقاطع الـ Sub-Main لكل نطاق قطر وربطها بـ Reducer أصلي بين الصفوف
            var subMainSegments = new List<Pipe>();
            double cursorYFt = startNode.Y + signY * startTrimFt;
            if (signY * (rowYList[rowYList.Count - 1].RowYFt - cursorYFt) < RevitUnitHelper.MmToFeet(140.0))
                cursorYFt = startNode.Y;

            Pipe prevSubZone = null;
            double subTransPadFt = RevitUnitHelper.MmToFeet(260.0);
            double subTransGapFt = RevitUnitHelper.MmToFeet(160.0);

            for (int z = 0; z < subZones.Count; z++)
            {
                var zn = subZones[z];
                bool isLastZ = (z == subZones.Count - 1);
                double zoneFarYFt = rowYList[zn.EndRow].RowYFt;
                double segEndYFt = zoneFarYFt;

                if (!isLastZ)
                {
                    double nextRowYFt = rowYList[zn.EndRow + 1].RowYFt;
                    double gapRows = Math.Abs(nextRowYFt - zoneFarYFt);
                    segEndYFt = gapRows > RevitUnitHelper.MmToFeet(700.0)
                        ? (zoneFarYFt + signY * subTransPadFt)
                        : ((zoneFarYFt + nextRowYFt) * 0.5);
                }

                double segStartYFt = cursorYFt;
                if (z > 0 && Math.Abs(segEndYFt - cursorYFt) > subTransGapFt * 2.2)
                    segStartYFt = cursorYFt + signY * subTransGapFt;

                Pipe sp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                    new XYZ(subXFt, segStartYFt, netZFt),
                    new XYZ(subXFt, segEndYFt, netZFt),
                    zn.DnMm, runTag, $"Sub-Main DN{zn.DnMm:0}");

                if (sp != null)
                {
                    report.PipesCreated++;
                    subMainSegments.Add(sp);
                    if (prevSubZone != null)
                    {
                        doc.Regenerate();
                        XYZ transMid = new XYZ(subXFt, (cursorYFt + segStartYFt) * 0.5, netZFt);
                        if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevSubZone, sp, transMid))
                            report.TransitionsCreated++;
                    }
                    prevSubZone = sp;
                    cursorYFt = segEndYFt;
                }
            }

            if (subMainSegments.Count == 0) return null;
            doc.Regenerate();

            // 2) لكل صف:
            //    • يمين + شمال معاً -> 4-Way Cross (4y) حقيقي في الصفوف الوسطى، أو Bullhead Tee نظيف في آخر صف (بدون أي كيعان أو لف ودوران!)
            //    • جهة واحدة فقط -> Tee نظيف في الصفوف الوسطى، أو Elbow 90° في آخر صف!
            for (int r = 0; r < dirRows.Count; r++)
            {
                var row = dirRows[r];
                var rightHeads = row.Where(h0 => h0.PtMm.X >= subMainXMm - 30.0).OrderBy(h0 => h0.PtMm.X).ToList();
                var leftHeads = row.Where(h0 => h0.PtMm.X < subMainXMm - 30.0).OrderByDescending(h0 => h0.PtMm.X).ToList();

                bool hasR = rightHeads.Count > 0;
                bool hasL = leftHeads.Count > 0;
                double rowYFt = rowYList[r].RowYFt;
                XYZ jNode = new XYZ(subXFt, rowYFt, netZFt);

                if (hasR && hasL)
                {
                    // بناء فرع اليمين (مرة واحدة) وفرع الشمال (مرة واحدة) على نفس الخط المستقيم rowYFt تماماً!
                    Pipe rightBr = BuildConnectedBranchSide(
                        doc, lvl, sysTypeId, pipeTypeId, jNode, rowYFt, +1.0, rightHeads, maxBranchDn, runTag, report, ref farthestPt);
                    Pipe leftBr = BuildConnectedBranchSide(
                        doc, lvl, sysTypeId, pipeTypeId, jNode, rowYFt, -1.0, leftHeads, maxBranchDn, runTag, report, ref farthestPt);

                    if (rightBr != null && leftBr != null)
                    {
                        doc.Regenerate();
                        if (OrthogonalRouterHelper.BreakPipeAndConnectCrossInList(doc, subMainSegments, rightBr, leftBr, jNode, out bool asBullheadTee))
                        {
                            if (asBullheadTee) report.TeesCreated++;
                            else report.CrossesCreated++;
                        }
                        else
                        {
                            // خطة أمان لو رفضت فاميلي المشروع Cross لأقطار غير متساوية: نربط اليمين بـ Tee والشمال بـ Tap نظيف بدون رسم أي مواسير مكررة!
                            if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, subMainSegments, rightBr, jNode, out bool asElbR))
                            {
                                if (asElbR) report.ElbowsCreated++;
                                else report.TeesCreated++;
                            }
                            doc.Regenerate();
                            Pipe nearHost = OrthogonalRouterHelper.FindSegmentContainingPoint(subMainSegments, jNode, out _);
                            if (nearHost != null && MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, nearHost, leftBr, jNode))
                                report.TeesCreated++;
                        }
                    }
                    else if (rightBr != null)
                    {
                        doc.Regenerate();
                        if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, subMainSegments, rightBr, jNode, out bool asElb))
                        {
                            if (asElb) report.ElbowsCreated++;
                            else report.TeesCreated++;
                        }
                    }
                    else if (leftBr != null)
                    {
                        doc.Regenerate();
                        if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, subMainSegments, leftBr, jNode, out bool asElb))
                        {
                            if (asElb) report.ElbowsCreated++;
                            else report.TeesCreated++;
                        }
                    }
                }
                else if (hasR)
                {
                    Pipe rightBr = BuildConnectedBranchSide(
                        doc, lvl, sysTypeId, pipeTypeId, jNode, rowYFt, +1.0, rightHeads, maxBranchDn, runTag, report, ref farthestPt);
                    if (rightBr != null)
                    {
                        doc.Regenerate();
                        if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, subMainSegments, rightBr, jNode, out bool asElb))
                        {
                            if (asElb) report.ElbowsCreated++;
                            else report.TeesCreated++;
                        }
                    }
                }
                else if (hasL)
                {
                    Pipe leftBr = BuildConnectedBranchSide(
                        doc, lvl, sysTypeId, pipeTypeId, jNode, rowYFt, -1.0, leftHeads, maxBranchDn, runTag, report, ref farthestPt);
                    if (leftBr != null)
                    {
                        doc.Regenerate();
                        if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, subMainSegments, leftBr, jNode, out bool asElb))
                        {
                            if (asElb) report.ElbowsCreated++;
                            else report.TeesCreated++;
                        }
                    }
                }
            }

            return OrthogonalRouterHelper.FindSegmentContainingPoint(subMainSegments, new XYZ(subXFt, startNode.Y + signY * startTrimFt, netZFt), out _)
                ?? subMainSegments[0];
        }

        /// <summary>
        /// يبني خط برانش واحد مستقيم وموحد (متدرج الأقطار 2" → 1.5" → 1.25" → 1") بتقسيم فعلي بـ PlumbingUtils.BreakCurve
        /// وتركيب Tee حقيقي (1" حتى 2") عند كل رشاش وسطي و Elbow عند آخر رشاش + ربط الـ Drop بكونكتور الرشاش!
        /// </summary>
        private static Pipe BuildConnectedBranchSide(
            Document doc,
            Level lvl,
            ElementId sysTypeId,
            ElementId pipeTypeId,
            XYZ subTeeNode,
            double targetBranchYFt,
            double signX,
            List<PlacedSprinklerNode> sideHeads,
            double maxBranchDn,
            string runTag,
            FireNetwork3DReport report,
            ref XYZ farthestPt)
        {
            if (sideHeads == null || sideHeads.Count == 0) return null;

            double netZFt = subTeeNode.Z;
            double subClearFt = RevitUnitHelper.MmToFeet(100.0);
            double dropClearFt = RevitUnitHelper.MmToFeet(38.0);
            double armOverTolFt = RevitUnitHelper.MmToFeet(45.0);

            double firstHeadXFt = sideHeads[0].TopConnectXyz.X;
            double distToFirstFt = signX * (firstHeadXFt - subTeeNode.X);

            // 1) معالجة إزاحة Stagger (300mm) بجانب الـ Sub-Main إن وُجدت ليعود الخط مستقيماً تماماً على targetBranchYFt
            double startXFt = subTeeNode.X + signX * subClearFt;
            double branchYFt = subTeeNode.Y;
            Pipe entryPipeForSubMain = null;
            Pipe prevZonePipe = null;
            double firstDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(sideHeads.Count));

            if (Math.Abs(targetBranchYFt - subTeeNode.Y) > RevitUnitHelper.MmToFeet(60.0) &&
                distToFirstFt > RevitUnitHelper.MmToFeet(650.0))
            {
                double jogXFt = subTeeNode.X + signX * RevitUnitHelper.MmToFeet(340.0);
                XYZ j1 = new XYZ(startXFt, subTeeNode.Y, netZFt);
                XYZ j2 = new XYZ(jogXFt, subTeeNode.Y, netZFt);
                XYZ j3 = new XYZ(jogXFt, targetBranchYFt, netZFt);

                Pipe pJogOut = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, j1, j2, firstDn, runTag, $"Branch Entry DN{firstDn:0}");
                Pipe pJogShift = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, j2, j3, firstDn, runTag, $"Branch Offset DN{firstDn:0}");
                if (pJogOut != null) report.PipesCreated++;
                if (pJogShift != null) report.PipesCreated++;
                if (pJogOut != null && pJogShift != null)
                {
                    doc.Regenerate();
                    if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, pJogOut, pJogShift, j2))
                        report.ElbowsCreated++;
                }

                entryPipeForSubMain = pJogOut;
                prevZonePipe = pJogShift;
                startXFt = jogXFt;
                branchYFt = targetBranchYFt;
            }

            // 2) تقسيم الرشاشات إلى نطاقات قطر متجانسة (مثلاً: أول رشاشين DN40 في ماسورة مستمرة واحدة، وآخر رشاشين DN25 في ماسورة مستمرة ثانية)
            //    حتى لا يتصادم الـ Reducer مع أي Tee أبداً!
            var zones = new List<(double DnMm, int StartIdx, int EndIdx)>();
            int curStart = 0;
            double curDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(sideHeads.Count));
            for (int k = 1; k < sideHeads.Count; k++)
            {
                int remHere = sideHeads.Count - k;
                double nextDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(remHere));
                if (Math.Abs(nextDn - curDn) > 1.0)
                {
                    zones.Add((curDn, curStart, k - 1));
                    curStart = k;
                    curDn = nextDn;
                }
            }
            zones.Add((curDn, curStart, sideHeads.Count - 1));

            // 3) إنشاء ماسورة مستمرة واحدة لكل نطاق قطر وربط النطاقات معاً بـ Transition (Reducer) نظيف بين الرشاشات!
            var branchSegments = new List<Pipe>();
            double cursorXFt = startXFt;
            double transPadAfterHeadFt = RevitUnitHelper.MmToFeet(200.0);
            double transGapFt = RevitUnitHelper.MmToFeet(140.0);

            for (int z = 0; z < zones.Count; z++)
            {
                var zn = zones[z];
                bool isLastZone = (z == zones.Count - 1);
                double lastHeadInZoneXFt = sideHeads[zn.EndIdx].TopConnectXyz.X;

                double segEndXFt = lastHeadInZoneXFt;
                if (!isLastZone)
                {
                    double nextHeadXFt = sideHeads[zn.EndIdx + 1].TopConnectXyz.X;
                    double gapBetweenHeads = Math.Abs(nextHeadXFt - lastHeadInZoneXFt);
                    if (gapBetweenHeads > RevitUnitHelper.MmToFeet(550.0))
                        segEndXFt = lastHeadInZoneXFt + signX * transPadAfterHeadFt;
                    else
                        segEndXFt = (lastHeadInZoneXFt + nextHeadXFt) * 0.5;
                }

                double segStartXFt = cursorXFt;
                if (z > 0 && Math.Abs(segEndXFt - cursorXFt) > transGapFt * 2.2)
                    segStartXFt = cursorXFt + signX * transGapFt;

                XYZ p1 = new XYZ(segStartXFt, branchYFt, netZFt);
                XYZ p2 = new XYZ(segEndXFt, branchYFt, netZFt);

                Pipe zonePipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, p1, p2, zn.DnMm, runTag, $"Branch DN{zn.DnMm:0}");
                if (zonePipe != null)
                {
                    report.PipesCreated++;
                    branchSegments.Add(zonePipe);
                    if (entryPipeForSubMain == null) entryPipeForSubMain = zonePipe;

                    if (prevZonePipe != null)
                    {
                        doc.Regenerate();
                        if (z == 0)
                        {
                            // الربط مع وصلة الإزاحة بجانب الـ Sub-Main بكوع 90°
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, prevZonePipe, zonePipe, p1))
                                report.ElbowsCreated++;
                        }
                        else
                        {
                            // الربط بين نطاقي قطر مختلفين بمسلوب Reducer أصلي
                            XYZ transMid = new XYZ((cursorXFt + segStartXFt) * 0.5, branchYFt, netZFt);
                            if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevZonePipe, zonePipe, transMid))
                                report.TransitionsCreated++;
                        }
                    }

                    prevZonePipe = zonePipe;
                    cursorXFt = segEndXFt;
                }
            }

            if (branchSegments.Count == 0) return entryPipeForSubMain;
            doc.Regenerate();

            // 4) عند كل رشاش:
            //    • رشاش وسطي -> تقسيم الماسورة المستمرة بدقة بـ BreakPipeAndConnectTeeInList + doc.Regenerate() + NewTeeFitting (1"–2" Tee حقيقي!)
            //    • آخر رشاش -> ربط مباشر بكوع 90° أصلي (NewElbowFitting)!
            for (int k = 0; k < sideHeads.Count; k++)
            {
                var spk = sideHeads[k];
                XYZ spkTop = spk.TopConnectXyz;
                XYZ bNode = new XYZ(spkTop.X, branchYFt, netZFt);
                bool isLast = (k == sideHeads.Count - 1);

                double dyFt = spkTop.Y - branchYFt;
                bool needsArmOver = Math.Abs(dyFt) > armOverTolFt;

                Pipe drop = null;
                Pipe connectToBranchPipe = null;

                if (needsArmOver)
                {
                    double signArmY = dyFt >= 0.0 ? 1.0 : -1.0;
                    double armClear = Math.Abs(dyFt) > RevitUnitHelper.MmToFeet(110.0) ? RevitUnitHelper.MmToFeet(42.0) : 0.0;
                    XYZ armStart = new XYZ(bNode.X, branchYFt + signArmY * armClear, netZFt);
                    XYZ armEnd = new XYZ(bNode.X, spkTop.Y, netZFt);

                    Pipe armPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, armStart, armEnd, 25.0, runTag, "Sprinkler Arm-Over 90° DN25");
                    if (armPipe != null)
                    {
                        report.PipesCreated++;
                        connectToBranchPipe = armPipe;

                        XYZ dropTop = new XYZ(armEnd.X, armEnd.Y, netZFt - dropClearFt);
                        XYZ dropBot = new XYZ(armEnd.X, armEnd.Y, spkTop.Z);
                        if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(45.0))
                        {
                            drop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, dropTop, dropBot, 25.0, runTag, "Sprinkler Drop DN25");
                            if (drop != null)
                            {
                                report.PipesCreated++;
                                doc.Regenerate();
                                if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, armPipe, drop, armEnd))
                                    report.ElbowsCreated++;
                            }
                        }
                    }
                }
                else
                {
                    XYZ dropTop = new XYZ(bNode.X, branchYFt, netZFt - dropClearFt);
                    XYZ dropBot = new XYZ(bNode.X, branchYFt, spkTop.Z);
                    if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(45.0))
                    {
                        drop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, dropTop, dropBot, 25.0, runTag, "Sprinkler Drop DN25");
                        if (drop != null)
                        {
                            report.PipesCreated++;
                            connectToBranchPipe = drop;
                        }
                    }
                }

                if (connectToBranchPipe != null)
                {
                    doc.Regenerate();
                    if (isLast)
                    {
                        Pipe endSeg = OrthogonalRouterHelper.FindSegmentContainingPoint(branchSegments, bNode, out _) ?? branchSegments[branchSegments.Count - 1];
                        if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, endSeg, connectToBranchPipe, bNode))
                            report.ElbowsCreated++;
                    }
                    else
                    {
                        if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, branchSegments, connectToBranchPipe, bNode, out bool asElbow))
                        {
                            if (asElbow) report.ElbowsCreated++;
                            else report.TeesCreated++;
                        }
                    }
                }

                // ربط أسفل الـ Drop فعلياً بكونكتور الرشاش لعمل TAB على كامل النظام!
                if (drop != null && spk.PipeConnector != null)
                {
                    if (MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, drop, spk.PipeConnector))
                        report.SprinklersConnected++;
                }

                farthestPt = bNode;
            }

            // إصلاح جذري: بعد تقسيم branchSegments بـ BreakCurve قد ينقل Revit الـ ElementId الأصلي للنصف البعيد،
            // لذلك نعيد دائماً المقطع الفعلي الملامس لنقطة الـ Sub-Main حتى يركّب Tee الـ Sub-Main بنسبة 100%!
            if (Math.Abs(targetBranchYFt - subTeeNode.Y) <= RevitUnitHelper.MmToFeet(60.0) || distToFirstFt <= RevitUnitHelper.MmToFeet(650.0))
            {
                Pipe actualNearSeg = OrthogonalRouterHelper.FindSegmentContainingPoint(
                    branchSegments, new XYZ(startXFt, branchYFt, netZFt), out _);
                if (actualNearSeg != null) return actualNearSeg;
            }
            return entryPipeForSubMain;
        }

        private static bool ConnectFourWayPipeJunction(
            Document doc, Pipe mainIn, Pipe mainOut, Pipe brA, Pipe brB, XYZ nodePt, FireNetwork3DReport report)
        {
            var present = new List<Pipe>();
            if (mainIn != null) present.Add(mainIn);
            if (mainOut != null) present.Add(mainOut);
            if (brA != null) present.Add(brA);
            if (brB != null) present.Add(brB);

            if (present.Count < 2) return true;

            if (present.Count == 4)
            {
                if (MepNetworkConnectivityHelper.TryConnectCrossAt(doc, mainIn, mainOut, brA, brB, nodePt))
                {
                    report.CrossesCreated++;
                    return true;
                }
                return false; // سيعالجه المتصل عبر جسر Tee مزدوج
            }

            if (present.Count == 3)
            {
                if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, present[0], present[1], present[2], nodePt))
                {
                    report.TeesCreated++;
                    return true;
                }
                return false;
            }

            // خطان فقط: إما كوع 90° أو مسلوب/وصلة على استقامة واحدة
            if (mainIn != null && mainOut != null)
            {
                if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, mainIn, mainOut, nodePt))
                {
                    report.TransitionsCreated++;
                    return true;
                }
            }
            else if (brA != null && brB != null)
            {
                if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, brA, brB, nodePt))
                {
                    report.TransitionsCreated++;
                    return true;
                }
            }
            else
            {
                if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, present[0], present[1], nodePt))
                {
                    report.ElbowsCreated++;
                    return true;
                }
            }
            return false;
        }

        private struct CorridorDevicePlacement
        {
            public MepPt2D PtMm;
            public double RotRad;
            public bool IsInsideLargeRoom;
        }

        /// <summary>
        /// اكتشاف تلقائي ذكي للطرقات والممرات الرئيسية (حتى لو لم تُسمَّ Corridor في المعماري!):
        /// يعتمد على الاسم (Corridor/Lobby) + نسبة الاستطالة الهندسية + عدد الغرف المجاورة المتصلة بالممر
        /// </summary>
        private static List<MepRoomModel> DiscoverMainCorridors(List<MepRoomModel> levelRooms, List<MepWallModel> levelWalls)
        {
            var corridors = levelRooms
                .Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby)
                .ToList();

            if (corridors.Count > 0) return corridors;

            // خطة ذكية: اكتشاف الممر تلقائياً من شكل الغرفة (مستطيل ممتد بنسبة >= 2.1) أو من مشاركته الجدران مع >= 3 غرف أخرى
            foreach (var rm in levelRooms)
            {
                if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;
                rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                double w = Math.Max(100.0, x2 - x1);
                double h = Math.Max(100.0, y2 - y1);
                double aspect = Math.Max(w, h) / Math.Min(w, h);

                int sharedNeighbors = levelRooms.Count(other =>
                    other != rm &&
                    other.BoundingWallIds.Any(wid => rm.BoundingWallIds.Contains(wid)));

                if (aspect >= 2.1 || sharedNeighbors >= 3)
                    corridors.Add(rm);
            }

            if (corridors.Count == 0 && levelRooms.Count > 0)
            {
                // كآخر بديل: نختار الفراغ الأكثر مركزية وتلامساً مع باقي الغرف
                var central = levelRooms
                    .OrderByDescending(r0 => levelRooms.Count(o => o != r0 && o.OuterBoundary.GetCentroid().DistanceTo(r0.OuterBoundary.GetCentroid()) < 15000.0))
                    .FirstOrDefault();
                if (central != null) corridors.Add(central);
            }

            return corridors;
        }

        /// <summary>
        /// خوارزمية تغطية أسوأ مسار (Worst-Case Reach Optimizer — 30m لـ FHC و 22m للطفايات):
        /// 1) تستخرج أبعد الزوايا (Worst-Case Points) في جميع الغرف
        /// 2) تولّد نقاطاً مرشحة على جدران الطرقات الرئيسية فقط (بعيداً عن الأبواب)
        /// 3) تختار الموقع على جدار الطرقة الذي يغطي أبعد غرفة داخل المسافة المطلوبة (مثلاً 30 م) مع إزاحته لأقصى مسافة تغطي أكبر عدد من الغرف المجاورة
        /// 4) للطفايات فقط: أي غرفة طولها/قطرها > 22 م أو أبعد نقطة فيها > 22 م من الطرقة تأخذ طفاية إضافية داخلها!
        /// </summary>
        private static List<CorridorDevicePlacement> ComputeOptimalCorridorLocationsByWorstCaseReach(
            List<MepRoomModel> corridors,
            List<MepRoomModel> allLevelRooms,
            List<MepWallModel> levelWalls,
            List<MepDoorModel> levelDoors,
            double maxReachM,
            bool placeInLargeRoomsIfUnreachable)
        {
            var chosen = new List<CorridorDevicePlacement>();
            double maxReachMm = Math.Max(10000.0, maxReachM * 1000.0);

            // 1) جمع نقاط أسوأ مسار من جميع الغرف (الزوايا الداخلية + المركز)
            var demandPoints = new List<(MepPt2D PtMm, MepRoomModel Room)>();
            foreach (var rm in allLevelRooms)
            {
                if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;
                var ctr = rm.OuterBoundary.GetCentroid();
                demandPoints.Add((ctr, rm));
                foreach (var v in rm.OuterBoundary.Points)
                    demandPoints.Add((new MepPt2D(v.X + (ctr.X - v.X) * 0.08, v.Y + (ctr.Y - v.Y) * 0.08), rm));
            }
            if (demandPoints.Count == 0) return chosen;

            // 2) توليد نقاط مرشحة صالحة على جدران الطرقات الرئيسية فقط (وليس داخل الغرف!)
            var corridorCandidates = new List<(MepPt2D PtMm, double RotRad)>();
            foreach (var cor in corridors)
            {
                if (cor.OuterBoundary == null || !cor.OuterBoundary.IsValid) continue;
                var pts = cor.OuterBoundary.Points;
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[i];
                    var b = pts[(i + 1) % pts.Count];
                    double segLen = a.DistanceTo(b);
                    if (segLen < 1200.0) continue;

                    double dx = (b.X - a.X) / segLen, dy = (b.Y - a.Y) / segLen;
                    var n1 = new MepPt2D(-dy, dx);
                    var n2 = new MepPt2D(dy, -dx);
                    var mid = new MepPt2D((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                    var inward = cor.OuterBoundary.ContainsPoint(new MepPt2D(mid.X + n1.X * 150.0, mid.Y + n1.Y * 150.0)) ? n1 : n2;
                    double rot = Math.Atan2(inward.Y, inward.X);

                    int steps = Math.Max(1, (int)Math.Floor(segLen / 1600.0));
                    for (int s = 0; s < steps; s++)
                    {
                        double t = (s + 0.5) / steps;
                        var cand = new MepPt2D(a.X + t * (b.X - a.X) + inward.X * 15.0, a.Y + t * (b.Y - a.Y) + inward.Y * 15.0);
                        bool nearDoor = levelDoors != null && levelDoors.Any(d0 => d0.LocationMm.To2D().DistanceTo(cand) < 1100.0);
                        if (!nearDoor)
                            corridorCandidates.Add((cand, rot));
                    }
                }
            }

            if (corridorCandidates.Count == 0)
            {
                foreach (var cor in corridors)
                {
                    if (cor.OuterBoundary != null && cor.OuterBoundary.IsValid)
                        corridorCandidates.Add((cor.OuterBoundary.GetCentroid(), 0.0));
                }
            }
            if (corridorCandidates.Count == 0) return chosen;

            // مسافة المسار الفعلي المتعامد (Manhattan Travel Distance ≈ مسار الخرطوم الحقيقي حول الجدران)
            Func<MepPt2D, MepPt2D, double> travelDistMm = (p1, p2) => Math.Abs(p1.X - p2.X) + Math.Abs(p1.Y - p2.Y);

            var uncovered = new List<(MepPt2D PtMm, MepRoomModel Room)>(demandPoints);
            int guard = 0;

            while (uncovered.Count > 0 && guard < 18)
            {
                guard++;
                // إيجاد النقطة الأكثر تطرفاً (الأبعد عن مركز المبنى / الطرقة) لنضمن تغطيتها أولاً بأفضل نقطة على جدار الطرقة
                var corCenter = corridorCandidates[0].PtMm;
                var farthestUncovered = uncovered.OrderByDescending(u0 => travelDistMm(u0.PtMm, corCenter)).First();

                // كل نقاط الطرقة التي تصل لأبعد نقطة ضمن مسافة maxReachMm (مثلاً <= 30 م)
                // نختار منها النقطة التي تغطي أكبر عدد من النقاط غير المغطاة (وبالتعادل: الأبعد عن الزاوية حتى نستغل كامل الـ 30 م!)
                var feasible = corridorCandidates
                    .Where(c0 => travelDistMm(c0.PtMm, farthestUncovered.PtMm) <= maxReachMm &&
                                 chosen.All(ex0 => ex0.PtMm.DistanceTo(c0.PtMm) > 3500.0))
                    .ToList();

                (MepPt2D PtMm, double RotRad) picked;
                if (feasible.Count > 0)
                {
                    picked = feasible
                        .OrderByDescending(c0 => uncovered.Count(u0 => travelDistMm(c0.PtMm, u0.PtMm) <= maxReachMm))
                        .ThenByDescending(c0 => travelDistMm(c0.PtMm, farthestUncovered.PtMm))
                        .First();
                }
                else
                {
                    // إذا كانت أبعد غرفة تتعدى المسافة من كل نقاط الطرقة نختار أقرب نقطة على جدار الطرقة لها
                    picked = corridorCandidates
                        .OrderBy(c0 => travelDistMm(c0.PtMm, farthestUncovered.PtMm))
                        .First();
                }

                chosen.Add(new CorridorDevicePlacement { PtMm = picked.PtMm, RotRad = picked.RotRad, IsInsideLargeRoom = false });

                int before = uncovered.Count;
                uncovered.RemoveAll(u0 => travelDistMm(picked.PtMm, u0.PtMm) <= maxReachMm);
                if (uncovered.Count == before)
                {
                    // إزالة نقاط الغرفة التي تقع خارج مدى الطرقة حتى لا يدخل في حلقة غير منتهية (وسيعالجها فحص الغرف الكبيرة للطفايات)
                    uncovered.RemoveAll(u0 => u0.Room == farthestUncovered.Room);
                }
            }

            // فحص إضافي للطفايات فقط: أي غرفة طولها/قطرها > 22 م أو أبعد زاوية فيها > 22 م من أقرب طفاية في الطرقة -> نضع طفاية داخلها!
            if (placeInLargeRoomsIfUnreachable)
            {
                var corridorIds = new HashSet<long>(corridors.Select(c0 => c0.SourceElementId));
                foreach (var rm in allLevelRooms)
                {
                    if (corridorIds.Contains(rm.SourceElementId) || rm.Activity == RoomActivityKind.Toilet || rm.Activity == RoomActivityKind.StairEnclosure)
                        continue;
                    if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;

                    rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                    double roomSpanMm = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                    double worstDistFromCorridorExt = chosen.Count > 0
                        ? rm.OuterBoundary.Points.Max(v0 => chosen.Min(c0 => travelDistMm(c0.PtMm, v0)))
                        : double.MaxValue;

                    if (roomSpanMm > maxReachMm || worstDistFromCorridorExt > maxReachMm)
                    {
                        // وضع طفاية على جدار واضح داخل الغرفة
                        var pts = rm.OuterBoundary.Points;
                        var bestA = pts[0]; var bestB = pts[1];
                        double bestLen = 0.0;
                        for (int i = 0; i < pts.Count; i++)
                        {
                            var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                            double ln = a.DistanceTo(b);
                            if (ln > bestLen) { bestLen = ln; bestA = a; bestB = b; }
                        }
                        var ctr = rm.OuterBoundary.GetCentroid();
                        var mid = new MepPt2D((bestA.X + bestB.X) * 0.5, (bestA.Y + bestB.Y) * 0.5);
                        double dx = ctr.X - mid.X, dy = ctr.Y - mid.Y;
                        double dLen = Math.Max(1.0, Math.Sqrt(dx * dx + dy * dy));
                        var inPt = new MepPt2D(mid.X + (dx / dLen) * 140.0, mid.Y + (dy / dLen) * 140.0);
                        chosen.Add(new CorridorDevicePlacement
                        {
                            PtMm = inPt,
                            RotRad = Math.Atan2(dy, dx),
                            IsInsideLargeRoom = true
                        });
                    }
                }
            }

            return chosen;
        }

        /// <summary>
        /// شبكة مواسير صناديق الحريق المستقلة (Upstream of ZCV — سحب مباشر من الرايزر الرئيسي 6"):
        /// • صندوق واحد: خط متعامد 90° مباشر (DN50 / DN40) من الرايزر حتى الصندوق
        /// • صندوقين أو أكثر: خط Sub-Main مخصص لـ FHC (DN100 / DN65) يمتد في الطرقة، ومنه تفريعات 90° (DN50=2" أو DN40=1.5") بـ Tees حقيقية لكل صندوق 100 GPM!
        /// </summary>
        private static void BuildDedicatedFhcPipingNetworkUpstreamOfZcv(
            Document doc,
            Level lvl,
            ElementId sysTypeId,
            ElementId pipeTypeId,
            Pipe riserPipe,
            double riserXFt,
            double riserYFt,
            double mainNetZFt,
            double fhcHeaderZFt,
            List<(XYZ ConnectPtFt, Connector PipeConn)> fhcTargets,
            double branchDnMm,
            string runTag,
            FireNetwork3DReport report)
        {
            if (fhcTargets == null || fhcTargets.Count == 0) return;

            double subMainDnMm = fhcTargets.Count >= 2 ? 100.0 : branchDnMm;
            double corridorSpineYFt = fhcTargets.Average(p0 => p0.ConnectPtFt.Y);
            var orderedFhc = fhcTargets.OrderBy(p0 => Math.Abs(p0.ConnectPtFt.X - riserXFt)).ToList();

            // 1) وصلة رأسية صاعدة من الرايزر الرئيسي 6" (قبل ZCV) حتى منسوب خط الـ FHC (fhcHeaderZFt)
            XYZ riserTapPt = new XYZ(riserXFt, riserYFt, mainNetZFt - RevitUnitHelper.MmToFeet(240.0));
            XYZ riserTopFhcPt = new XYZ(riserXFt, riserYFt, fhcHeaderZFt);
            Pipe fhcRiserTakeoff = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, riserTapPt, riserTopFhcPt, subMainDnMm, runTag, $"FHC Riser Stub DN{subMainDnMm:0} (Upstream of ZCV)");
            if (fhcRiserTakeoff != null) report.PipesCreated++;

            // 2) خط تغذية أفقي متعامد 90° من الرايزر إلى محور الطرقة (corridorSpineYFt)
            XYZ spineEntryPt = new XYZ(riserXFt, corridorSpineYFt, fhcHeaderZFt);
            Pipe riserToSpine = null;
            if (Math.Abs(corridorSpineYFt - riserYFt) > RevitUnitHelper.MmToFeet(180.0))
            {
                riserToSpine = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, riserTopFhcPt, spineEntryPt, subMainDnMm, runTag, $"FHC Main Feed DN{subMainDnMm:0} (Upstream of ZCV)");
                if (riserToSpine != null)
                {
                    report.PipesCreated++;
                    if (fhcRiserTakeoff != null)
                    {
                        doc.Regenerate();
                        if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, fhcRiserTakeoff, riserToSpine, riserTopFhcPt))
                            report.ElbowsCreated++;
                    }
                }
            }

            // 3) خط الـ FHC Sub-Main المستمر داخل الطرقة ليغطي كل الصناديق من أدنى X إلى أقصى X
            double minX = Math.Min(riserXFt, orderedFhc.Min(p0 => p0.ConnectPtFt.X));
            double maxX = Math.Max(riserXFt, orderedFhc.Max(p0 => p0.ConnectPtFt.X));
            var fhcSpineSegments = new List<Pipe>();

            if (maxX - minX > RevitUnitHelper.MmToFeet(180.0))
            {
                Pipe spine = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                    new XYZ(minX, corridorSpineYFt, fhcHeaderZFt),
                    new XYZ(maxX, corridorSpineYFt, fhcHeaderZFt),
                    subMainDnMm, runTag, $"FHC Corridor Sub-Main DN{subMainDnMm:0}");
                if (spine != null)
                {
                    report.PipesCreated++;
                    fhcSpineSegments.Add(spine);
                }
            }

            doc.Regenerate();

            Pipe feedToSpine = riserToSpine ?? fhcRiserTakeoff;
            if (feedToSpine != null && fhcSpineSegments.Count > 0)
            {
                if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, fhcSpineSegments, feedToSpine, spineEntryPt, out bool asElb))
                {
                    if (asElb) report.ElbowsCreated++;
                    else report.TeesCreated++;
                }
            }

            // 4) من خط الـ FHC Sub-Main: فرع مستقل لكل صندوق (2" أو 1.5") بـ Tee حقيقي ← Arm-Over 90° ← كوع نازل ← كونكتور الصندوق!
            foreach (var fhc in orderedFhc)
            {
                XYZ fhcPt = fhc.ConnectPtFt;
                XYZ spineNode = new XYZ(fhcPt.X, corridorSpineYFt, fhcHeaderZFt);
                XYZ topDropNode = new XYZ(fhcPt.X, fhcPt.Y, fhcHeaderZFt);
                double dy = fhcPt.Y - corridorSpineYFt;

                Pipe dropPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                    new XYZ(fhcPt.X, fhcPt.Y, fhcHeaderZFt - RevitUnitHelper.MmToFeet(55.0)),
                    fhcPt, branchDnMm, runTag, $"FHC Drop DN{branchDnMm:0}");
                if (dropPipe != null) report.PipesCreated++;

                Pipe branchToSpine = dropPipe;

                if (Math.Abs(dy) > RevitUnitHelper.MmToFeet(160.0))
                {
                    double signArm = dy >= 0.0 ? 1.0 : -1.0;
                    Pipe armPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                        new XYZ(fhcPt.X, corridorSpineYFt + signArm * RevitUnitHelper.MmToFeet(75.0), fhcHeaderZFt),
                        topDropNode, branchDnMm, runTag, $"FHC Branch DN{branchDnMm:0}");
                    if (armPipe != null)
                    {
                        report.PipesCreated++;
                        branchToSpine = armPipe;
                        if (dropPipe != null)
                        {
                            doc.Regenerate();
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, armPipe, dropPipe, topDropNode))
                                report.ElbowsCreated++;
                        }
                    }
                }

                if (branchToSpine != null && fhcSpineSegments.Count > 0)
                {
                    doc.Regenerate();
                    if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, fhcSpineSegments, branchToSpine, spineNode, out bool asElb))
                    {
                        if (asElb) report.ElbowsCreated++;
                        else report.TeesCreated++;
                    }
                }

                if (dropPipe != null && fhc.PipeConn != null)
                {
                    doc.Regenerate();
                    MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, dropPipe, fhc.PipeConn);
                }
            }
        }

        private static List<List<PlacedSprinklerNode>> GroupIntoRowsMm(List<PlacedSprinklerNode> pts, double tolMm)
        {
            var sorted = pts.OrderBy(p0 => p0.PtMm.Y).ToList();
            var rows = new List<List<PlacedSprinklerNode>>();
            foreach (var item in sorted)
            {
                if (rows.Count == 0 || Math.Abs(item.PtMm.Y - rows[rows.Count - 1][0].PtMm.Y) > tolMm)
                    rows.Add(new List<PlacedSprinklerNode> { item });
                else
                    rows[rows.Count - 1].Add(item);
            }
            return rows;
        }

        private static Pipe CreatePipeSafe(
            Document doc, ElementId sysTypeId, ElementId pipeTypeId, ElementId levelId,
            XYZ startPt, XYZ endPt, double diameterMm, string runTag, string comment)
        {
            if (startPt.DistanceTo(endPt) < RevitUnitHelper.MmToFeet(30.0)) return null;
            try
            {
                Pipe p = Pipe.Create(doc, sysTypeId, pipeTypeId, levelId, startPt, endPt);
                Parameter diaParam = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (diaParam != null && !diaParam.IsReadOnly)
                    diaParam.Set(RevitUnitHelper.MmToFeet(diameterMm));
                AutoSheetAndViewManager.StampElementRunTag(p, runTag, comment);
                return p;
            }
            catch { return null; }
        }

        private static PipeType ResolvePipeType(Document doc, string preferredName)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().ToList();
            var dedicated = all.FirstOrDefault(x0 => string.Equals(x0.Name, "MEP AUTO BIM - Fire Protection", StringComparison.OrdinalIgnoreCase));
            if (dedicated != null) return dedicated;
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.Name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? all.FirstOrDefault(x0 => x0.Name.IndexOf("standard", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? all.FirstOrDefault(x0 => x0.Name.IndexOf("default", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? all.FirstOrDefault();
        }

        private static PipingSystemType ResolveFireSystemType(Document doc, string preferredName)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().ToList();
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.SystemClassification == MEPSystemClassification.FireProtectWet)
                ?? all.FirstOrDefault(x0 => x0.Name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? all.FirstOrDefault();
        }
    }
}
