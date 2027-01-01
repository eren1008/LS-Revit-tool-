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
        public bool PlaceZcvTdvPrvBreeching { get; set; } = true;
        public double NetworkOffsetAboveCeilingMm { get; set; } = 380.0; // منسوب الشبكة فوق السقف (يعطي طول Drop مريح 380 مم للـ Tee والرشاش)
        public double FhcMountingHeightMm { get; set; } = 1350.0;
        public double FhcCoverageSpacingM { get; set; } = 30.0;
    }

    public class FireNetwork3DReport
    {
        public string RunTag { get; set; } = "";
        public int LevelsProcessed { get; set; }
        public int SubMainsCreated { get; set; }
        public int SprinklersPlaced { get; set; }
        public int SprinklersConnected { get; set; }
        public int FhcPlaced { get; set; }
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
                $"رقم التشغيل (Run): {RunTag}  |  الأدوار المنفَّذة: {LevelsProcessed}\n" +
                $"• الخطوط الفرعية (Sub-Mains): {SubMainsCreated}  |  الرشاشات: {SprinklersPlaced} (مربوطة فعلياً بـ TAB: {SprinklersConnected})\n" +
                $"• صناديق الحريق (FHC): {FhcPlaced}  |  المواسير (Pipe.Create): {PipesCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مشتركات Tee={TeesCreated} | تقاطعات Cross={CrossesCreated} | مساليب={TransitionsCreated}\n" +
                $"• الملحقات (ZCV / TDV / PRV / Breeching): {AccessoriesPlaced}";
            if (CreatedSheets.Count > 0)
                msg += "\n• الشيتات المستقلة المنشأة:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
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
                report.Notes.Add("لا توجد أدوار معلّمة في تابة Arch.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            PipeType pipeType = ResolvePipeType(doc, profile.FirePipeTypeName);
            PipingSystemType sysType = ResolveFireSystemType(doc, profile.FirePipingSystemName);

            if (pipeType == null || sysType == null)
            {
                report.Notes.Add("لم يتم العثور على PipeType أو PipingSystemType مناسب في المشروع.");
                return report;
            }

            var rtCheck = RevitFamilyCatalogHelper.CheckPipeRoutingPreferences(doc, pipeType.Name);
            if (!rtCheck.IsComplete)
                report.Notes.Add($"تنبيه Routing Preferences ({pipeType.Name}): {rtCheck.SummaryText}");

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

            // تجهيز مناسيب الشبكة لكل دور لبناء الرايزر متصلاً طابقاً بطابق عبر Tees/Elbows
            var floorNetZFt = new List<double>();
            foreach (var fp in orderedFloors)
            {
                var lRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                double avgCeilH = lRooms.Count > 0 ? lRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                floorNetZFt.Add(RevitUnitHelper.MmToFeet(fp.ElevationM * 1000.0 + avgCeilH + opts.NetworkOffsetAboveCeilingMm));
            }

            // Breeching Inlet في أسفل الرايزر
            Level baseLevel = doc.GetElement(RevitUnitHelper.MakeId(orderedFloors[0].LevelElementId)) as Level;
            if (baseLevel != null && opts.PlaceZcvTdvPrvBreeching)
            {
                ViewPlan baseView = runSession != null ? runSession.GetViewForLevel(orderedFloors[0].LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                XYZ breechPt = new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet((botElevM * 1000.0) + 1200.0));
                if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                    doc, baseView, StandardMepFamilyKind.BreechingInlet, profile.BreechingInletFamily,
                    breechPt, baseLevel, 0.0, "FDC-01", "Breeching Inlet / Siamese", runTag) != null)
                    report.AccessoriesPlaced++;
            }

            double prevRiserTopZFt = RevitUnitHelper.MmToFeet((botElevM * 1000.0) - 200.0);
            Pipe prevRiserSeg = null;
            double riserTrimFt = RevitUnitHelper.MmToFeet(110.0);

            for (int fIdx = 0; fIdx < orderedFloors.Count; fIdx++)
            {
                var fp = orderedFloors[fIdx];
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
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

                // A) ZCV + PRV
                if (opts.PlaceZcvTdvPrvBreeching)
                {
                    XYZ zcvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(450.0), riserYFt, netZFt);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.ZoneControlValve, profile.ZoneControlValveFamily,
                        zcvPt, lvl, 0.0, $"ZCV-{fp.LevelName}", "Zone Control Valve Assembly", runTag) != null)
                        report.AccessoriesPlaced++;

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
                        if (rm.Activity == RoomActivityKind.ElectricalOrMech) continue;
                        var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSxM, maxSyM, levelCols, 300.0);
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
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

                // C) شبكة صناديق الحريق FHC على الجدران المقفولة للطرقات + مواسير DN65 مربوطة بـ Elbow
                if (opts.GenerateFhcNetwork)
                {
                    var corridors = levelRooms.Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby).ToList();
                    var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                    var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();

                    var fhcLocs = ComputeFhcLocationsOnCorridorWalls(corridors, levelWalls, levelDoors, opts.FhcCoverageSpacingM);
                    double fhcZFt = RevitUnitHelper.MmToFeet(floorZMm + opts.FhcMountingHeightMm);
                    double fhcMainZFt = netZFt + RevitUnitHelper.MmToFeet(180.0);

                    foreach (var loc in fhcLocs)
                    {
                        XYZ fhcPt = new XYZ(RevitUnitHelper.MmToFeet(loc.X), RevitUnitHelper.MmToFeet(loc.Y), fhcZFt);
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.FireHoseCabinet, profile.FireHoseCabinetFamily,
                            fhcPt, lvl, 0.0, $"FHC-{fp.LevelName}-{report.FhcPlaced + 1:00}",
                            "Fire Hose Cabinet DN65 (NFPA 14)", runTag) != null)
                            report.FhcPlaced++;

                        XYZ topRiserNode = new XYZ(riserXFt, riserYFt, fhcMainZFt);
                        XYZ topFhcNode = new XYZ(fhcPt.X, fhcPt.Y, fhcMainZFt);

                        // مسار متعامد 90° صارم لخط صندوق الحريق DN65 (يمشي X ثم كوع 90° ثم Y ثم كوع 90° نازل للصندوق — بدون أي ميل!)
                        XYZ fhcCorner = new XYZ(topFhcNode.X, topRiserNode.Y, fhcMainZFt);
                        Pipe pLegX = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topRiserNode, fhcCorner, 65.0, runTag, "FHC Feed X DN65");
                        Pipe pLegY = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, fhcCorner, topFhcNode, 65.0, runTag, "FHC Feed Y DN65");
                        Pipe pDrop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topFhcNode, fhcPt, 65.0, runTag, "FHC Drop DN65");
                        if (pLegX != null) report.PipesCreated++;
                        if (pLegY != null) report.PipesCreated++;
                        if (pDrop != null) report.PipesCreated++;
                        if (pLegX != null && pLegY != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, pLegX, pLegY, fhcCorner))
                            report.ElbowsCreated++;
                        Pipe lastHorz = pLegY ?? pLegX;
                        if (lastHorz != null && pDrop != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, lastHorz, pDrop, topFhcNode))
                            report.ElbowsCreated++;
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
        /// يبني نصف Sub-Main كخط واحد مستمر ثم يقسمه بدقة عند كل صف باستخدام PlumbingUtils.BreakCurve:
        /// • صف بجهة واحدة -> Tee حقيقي (أو Elbow في آخر صف)
        /// • صف بجهتين (4-Way): إذا وُجدت قطعة Cross في الـ PipeType يركّب Cross، وإلا يباعد الفرعين 260 مم ويركّب مشتركين Tee حقيقيين بدون أي فجوات!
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

            PipeType pType = doc.GetElement(pipeTypeId) as PipeType;
            bool hasCrossInTemplate = MepNetworkConnectivityHelper.HasPipeCrossRule(pType);

            double subXFt = startNode.X;
            double netZFt = startNode.Z;
            double staggerFt = RevitUnitHelper.MmToFeet(260.0);
            double startTrimFt = RevitUnitHelper.MmToFeet(95.0);

            // 1) تحديد نهاية الخط المستمر للـ Sub-Main عند أبعد صف (مع إضافة مسافة Stagger إن كان آخر صف بجهتين وبدون Cross)
            var lastRow = dirRows[dirRows.Count - 1];
            double lastRowYFt = RevitUnitHelper.MmToFeet(lastRow.Average(p0 => p0.PtMm.Y));
            bool lastHasBoth =
                lastRow.Any(h0 => h0.PtMm.X >= subMainXMm - 30.0) &&
                lastRow.Any(h0 => h0.PtMm.X < subMainXMm - 30.0);
            double endYFt = lastRowYFt + ((lastHasBoth && !hasCrossInTemplate) ? signY * staggerFt : 0.0);

            double firstYFt = startNode.Y + signY * startTrimFt;
            if (signY * (endYFt - firstYFt) < RevitUnitHelper.MmToFeet(120.0))
                firstYFt = startNode.Y;

            int totalSubHeads = dirRows.Sum(r0 => r0.Count);
            double autoSubDn = EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, totalSubHeads));
            double subDn = opts.SubMainDnMm > 20.0 ? Math.Max(opts.SubMainDnMm, Math.Min(opts.FeedMainDnMm, autoSubDn)) : autoSubDn;

            // إنشاء Sub-Main واحد مستمر بالكامل (بدون أي فجوات مقصوصة مسبقاً!)
            Pipe curSubPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id,
                new XYZ(subXFt, firstYFt, netZFt),
                new XYZ(subXFt, endYFt, netZFt),
                subDn, runTag, $"Sub-Main DN{subDn:0}");
            if (curSubPipe == null) return null;
            report.PipesCreated++;

            Pipe firstSubPipeForParent = curSubPipe;

            // 2) تقسيم الـ Sub-Main بدقة عند كل صف (من الأقرب إلى الأبعد) وتركيب Tees / Crosses / Elbows حقيقية!
            for (int r = 0; r < dirRows.Count; r++)
            {
                var row = dirRows[r];
                bool isLastRow = (r == dirRows.Count - 1);
                double rowYFt = RevitUnitHelper.MmToFeet(row.Average(p0 => p0.PtMm.Y));

                var rightHeads = row.Where(h0 => h0.PtMm.X >= subMainXMm - 30.0).OrderBy(h0 => h0.PtMm.X).ToList();
                var leftHeads = row.Where(h0 => h0.PtMm.X < subMainXMm - 30.0).OrderByDescending(h0 => h0.PtMm.X).ToList();

                bool hasR = rightHeads.Count > 0;
                bool hasL = leftHeads.Count > 0;

                if (hasR && hasL && hasCrossInTemplate && !isLastRow)
                {
                    // الحالة المثالية: يوجد فاميلي Cross في القالب
                    XYZ jNode = new XYZ(subXFt, rowYFt, netZFt);
                    Pipe rightBr = BuildConnectedBranchSide(doc, lvl, sysTypeId, pipeTypeId, jNode, +1.0, rightHeads, maxBranchDn, runTag, report, ref farthestPt);
                    Pipe leftBr = BuildConnectedBranchSide(doc, lvl, sysTypeId, pipeTypeId, jNode, -1.0, leftHeads, maxBranchDn, runTag, report, ref farthestPt);

                    if (TryBreakPipeAndConnectCross(doc, curSubPipe, rightBr, leftBr, jNode, out Pipe nextSub))
                    {
                        report.CrossesCreated++;
                        if (nextSub != null) curSubPipe = nextSub;
                        continue;
                    }
                }

                // الحالة المضمونة 100% في كل قوالب الريفت (حتى بدون Cross): ربط كل جهة بـ Tee مستقل نظيف عبر BreakCurve!
                if (hasR)
                {
                    XYZ rNode = new XYZ(subXFt, rowYFt, netZFt);
                    Pipe rightBr = BuildConnectedBranchSide(doc, lvl, sysTypeId, pipeTypeId, rNode, +1.0, rightHeads, maxBranchDn, runTag, report, ref farthestPt);
                    if (rightBr != null)
                    {
                        bool endsHere = isLastRow && !hasL;
                        if (endsHere)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, curSubPipe, rightBr, rNode))
                                report.ElbowsCreated++;
                        }
                        else if (OrthogonalRouterHelper.BreakPipeAndConnectTee(doc, curSubPipe, rightBr, rNode, out Pipe upperPart))
                        {
                            report.TeesCreated++;
                            if (upperPart != null) curSubPipe = upperPart;
                        }
                        else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, curSubPipe, rightBr, rNode))
                        {
                            report.ElbowsCreated++;
                        }
                    }
                }

                if (hasL)
                {
                    // إذا وُجدت جهة يمين في نفس الصف نُزيح الـ Tee اليسار بمقدار 260 مم على الـ Sub-Main حتى يركب مشترك Tee ثانٍ نظيف 100%
                    double leftYFt = hasR ? (rowYFt + signY * staggerFt) : rowYFt;
                    XYZ lNode = new XYZ(subXFt, leftYFt, netZFt);
                    Pipe leftBr = BuildConnectedBranchSide(doc, lvl, sysTypeId, pipeTypeId, lNode, -1.0, leftHeads, maxBranchDn, runTag, report, ref farthestPt);
                    if (leftBr != null)
                    {
                        if (isLastRow)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, curSubPipe, leftBr, lNode))
                                report.ElbowsCreated++;
                        }
                        else if (OrthogonalRouterHelper.BreakPipeAndConnectTee(doc, curSubPipe, leftBr, lNode, out Pipe upperPart))
                        {
                            report.TeesCreated++;
                            if (upperPart != null) curSubPipe = upperPart;
                        }
                        else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, curSubPipe, leftBr, lNode))
                        {
                            report.ElbowsCreated++;
                        }
                    }
                }
            }

            return firstSubPipeForParent;
        }

        private static bool TryBreakPipeAndConnectCross(
            Document doc, Pipe hostPipe, Pipe brA, Pipe brB, XYZ splitPt, out Pipe upperHalf)
        {
            upperHalf = null;
            if (doc == null || hostPipe == null || brA == null || brB == null) return false;
            try
            {
                LocationCurve lc = hostPipe.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;
                XYZ proj = lc.Curve.Project(splitPt)?.XYZPoint ?? splitPt;
                double minEdge = RevitUnitHelper.MmToFeet(80.0);
                if (proj.DistanceTo(lc.Curve.GetEndPoint(0)) < minEdge || proj.DistanceTo(lc.Curve.GetEndPoint(1)) < minEdge)
                    return false;

                ElementId newId = PlumbingUtils.BreakCurve(doc, hostPipe.Id, proj);
                Pipe second = doc.GetElement(newId) as Pipe;
                if (second == null) return false;
                upperHalf = second;
                return MepNetworkConnectivityHelper.TryConnectCrossAt(doc, hostPipe, second, brA, brB, proj);
            }
            catch { return false; }
        }

        /// <summary>
        /// يبني خط برانش (يمين أو شمال الـ Sub-Main) متدرج الأقطار (50→40→32→25mm) مع Tee حقيقي عند كل رشاش وسطي و Elbow عند آخر رشاش + ربط الـ Drop بكونكتور الرشاش!
        /// </summary>
        private static Pipe BuildConnectedBranchSide(
            Document doc,
            Level lvl,
            ElementId sysTypeId,
            ElementId pipeTypeId,
            XYZ subNode,
            double signX,
            List<PlacedSprinklerNode> sideHeads,
            double maxBranchDn,
            string runTag,
            FireNetwork3DReport report,
            ref XYZ farthestPt)
        {
            if (sideHeads == null || sideHeads.Count == 0) return null;

            double rowYFt = subNode.Y;
            double netZFt = subNode.Z;
            double trimBrFt = RevitUnitHelper.MmToFeet(60.0);
            double dropTopOffFt = RevitUnitHelper.MmToFeet(55.0);
            double armOverTolFt = RevitUnitHelper.MmToFeet(45.0);

            var brSegs = new List<Pipe>();
            var branchNodes = new List<XYZ>();
            int rem = sideHeads.Count;

            // 1) خط برانش مستقيم 100% على محور Y ثابت (rowYFt) يمر عبر الغرف دون أي ميل!
            for (int k = 0; k < sideHeads.Count; k++)
            {
                var spk = sideHeads[k];
                double xPrev = (k == 0) ? subNode.X : sideHeads[k - 1].TopConnectXyz.X;
                double xCur = spk.TopConnectXyz.X;
                bool isLast = (k == sideHeads.Count - 1);

                double span = Math.Abs(xCur - xPrev);
                double sOff = (span > trimBrFt * 2.4) ? trimBrFt : 0.0;
                double eOff = (!isLast && span > trimBrFt * 2.4) ? trimBrFt : 0.0;

                XYZ p1 = new XYZ(xPrev + signX * sOff, rowYFt, netZFt);
                XYZ p2 = new XYZ(xCur - signX * eOff, rowYFt, netZFt);

                double brDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, rem)));
                Pipe bp = null;
                if (p1.DistanceTo(p2) > RevitUnitHelper.MmToFeet(75.0))
                {
                    bp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, p1, p2, brDn, runTag, $"Branch DN{brDn:0}");
                    if (bp != null) report.PipesCreated++;
                }

                brSegs.Add(bp);
                branchNodes.Add(new XYZ(xCur, rowYFt, netZFt));
                rem--;
            }

            // 2) عند كل رشاش:
            //    • إذا كان الرشاش مزاحاً في Y (في غرفة مجاورة): يخرج من خط البرانش بـ Tee أفقي 90° ← وصلة Arm-Over عمودية 90° ← كوع 90° نازل ← Drop DN25 ← كونكتور الرشاش!
            //    • إذا كان الرشاش على نفس المحور Y: يخرج من خط البرانش بـ Tee رأسي (أو كوع لآخر رشاش) ← Drop DN25 ← كونكتور الرشاش!
            for (int k = 0; k < sideHeads.Count; k++)
            {
                var spk = sideHeads[k];
                XYZ bNode = branchNodes[k];
                XYZ spkTop = spk.TopConnectXyz;
                bool isLast = (k == sideHeads.Count - 1);

                Pipe bIn = brSegs[k];
                Pipe bOut = (!isLast && k + 1 < brSegs.Count) ? brSegs[k + 1] : null;

                double dyFt = spkTop.Y - rowYFt;
                bool needsArmOver = Math.Abs(dyFt) > armOverTolFt;

                Pipe drop = null;
                if (needsArmOver)
                {
                    double signArmY = dyFt >= 0.0 ? 1.0 : -1.0;
                    double armStartOff = Math.Abs(dyFt) > trimBrFt * 2.2 ? trimBrFt : 0.0;
                    XYZ armStart = new XYZ(bNode.X, rowYFt + signArmY * armStartOff, netZFt);
                    XYZ armEnd = new XYZ(bNode.X, spkTop.Y, netZFt);

                    Pipe armPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, armStart, armEnd, 25.0, runTag, "Sprinkler Arm-Over 90° DN25");
                    if (armPipe != null)
                    {
                        report.PipesCreated++;

                        // ربط الـ Arm-Over بخط البرانش بـ Tee أفقي حقيقي (أو كوع لآخر رشاش)
                        if (bIn != null && bOut != null)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, bIn, bOut, armPipe, bNode))
                                report.TeesCreated++;
                            else if (OrthogonalRouterHelper.BreakPipeAndConnectTee(doc, bIn, armPipe, bNode, out _))
                                report.TeesCreated++;
                        }
                        else if (bIn != null && isLast)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, bIn, armPipe, bNode))
                                report.ElbowsCreated++;
                        }

                        // Drop رأسي DN25 من نهاية الـ Arm-Over مباشرةً إلى الرشاش + كوع 90°
                        XYZ dropTop = new XYZ(armEnd.X, armEnd.Y, netZFt - dropTopOffFt);
                        XYZ dropBot = new XYZ(armEnd.X, armEnd.Y, spkTop.Z);
                        if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(50.0))
                        {
                            drop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, dropTop, dropBot, 25.0, runTag, "Sprinkler Drop DN25");
                            if (drop != null)
                            {
                                report.PipesCreated++;
                                if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, armPipe, drop, armEnd))
                                    report.ElbowsCreated++;
                            }
                        }
                    }
                }
                else
                {
                    XYZ dropTop = new XYZ(bNode.X, rowYFt, netZFt - dropTopOffFt);
                    XYZ dropBot = new XYZ(bNode.X, rowYFt, spkTop.Z);
                    if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(50.0))
                    {
                        drop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, dropTop, dropBot, 25.0, runTag, "Sprinkler Drop DN25");
                        if (drop != null) report.PipesCreated++;
                    }

                    if (bIn != null && bOut != null && drop != null)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, bIn, bOut, drop, bNode))
                            report.TeesCreated++;
                        else if (OrthogonalRouterHelper.BreakPipeAndConnectTee(doc, bIn, drop, bNode, out _))
                            report.TeesCreated++;
                    }
                    else if (bIn != null && drop != null && isLast)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, bIn, drop, bNode))
                            report.ElbowsCreated++;
                    }
                    else if (bIn != null && bOut != null)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, bIn, bOut, bNode))
                            report.TransitionsCreated++;
                    }
                }

                if (drop != null && spk.PipeConnector != null)
                {
                    if (MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, drop, spk.PipeConnector))
                        report.SprinklersConnected++;
                }

                farthestPt = bNode;
            }

            return brSegs.FirstOrDefault(p0 => p0 != null);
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

        private static List<MepPt2D> ComputeFhcLocationsOnCorridorWalls(
            List<MepRoomModel> corridors, List<MepWallModel> levelWalls, List<MepDoorModel> levelDoors, double maxSpacingM)
        {
            var result = new List<MepPt2D>();
            double maxDistMm = Math.Max(15000.0, maxSpacingM * 1000.0);

            foreach (var cor in corridors)
            {
                var corWalls = levelWalls
                    .Where(w0 => cor.BoundingWallIds.Contains(w0.SourceElementId) || w0.Role == WallRoleKind.CorridorWall)
                    .OrderByDescending(w0 => w0.LengthMm)
                    .ToList();

                if (corWalls.Count == 0)
                {
                    result.Add(cor.OuterBoundary.GetCentroid());
                    continue;
                }

                foreach (var w in corWalls)
                {
                    if (w.LengthMm < 1200.0) continue;
                    int segs = Math.Max(1, (int)Math.Ceiling(w.LengthMm / maxDistMm));
                    for (int s = 0; s < segs; s++)
                    {
                        double t = (s + 0.5) / segs;
                        var cand = new MepPt2D(
                            w.StartMm.X + t * (w.EndMm.X - w.StartMm.X),
                            w.StartMm.Y + t * (w.EndMm.Y - w.StartMm.Y));

                        bool tooCloseToDoor = levelDoors.Any(d0 => d0.LocationMm.To2D().DistanceTo(cand) < 1100.0);
                        bool tooCloseToExisting = result.Any(ex0 => ex0.DistanceTo(cand) < Math.Min(12000.0, maxDistMm * 0.65));
                        if (!tooCloseToDoor && !tooCloseToExisting)
                            result.Add(cand);
                    }
                }
            }
            return result;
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
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.Name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0) ?? all.FirstOrDefault();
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
