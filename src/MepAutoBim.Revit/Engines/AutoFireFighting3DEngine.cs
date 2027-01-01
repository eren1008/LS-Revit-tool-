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
        public bool UseThreeLevelTreeDistribution { get; set; } = true; // Main 6" -> Sub-Mains every 20m -> Left & Right Branches (2" -> 1.5" -> 1")
        public double FeedMainDnMm { get; set; } = 150.0;               // 6 inch default
        public double SubMainSpacingM { get; set; } = 20.0;             // كل 20 متر يأخذ خط فرعي Sub-Main
        public double SubMainDnMm { get; set; } = 80.0;                 // 3 inch (0 = Auto NFPA 13)
        public double MaxBranchDnMm { get; set; } = 50.0;               // 2 inch max -> steps down to 40 (1.5") / 32 / 25
        public double OverrideBranchSpacingM { get; set; } = 0.0;       // 0 = Auto from Hazard class

        public bool GenerateSprinklers { get; set; } = true;
        public bool GenerateFhcNetwork { get; set; } = true;
        public bool PlaceZcvTdvPrvBreeching { get; set; } = true;
        public double BranchOffsetAboveCeilingMm { get; set; } = 320.0;
        public double MainOffsetAboveCeilingMm { get; set; } = 460.0;
        public double FhcMountingHeightMm { get; set; } = 1350.0;
        public double FhcCoverageSpacingM { get; set; } = 30.0;
    }

    public class FireNetwork3DReport
    {
        public string RunTag { get; set; } = "";
        public int LevelsProcessed { get; set; }
        public int SubMainsCreated { get; set; }
        public int SprinklersPlaced { get; set; }
        public int FhcPlaced { get; set; }
        public int PipesCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TeesCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int AccessoriesPlaced { get; set; }
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"رقم التشغيل (Run): {RunTag}  |  الأدوار المنفَّذة: {LevelsProcessed}\n" +
                $"• الخطوط الفرعية (Sub-Mains): {SubMainsCreated}  |  الرشاشات (Sprinklers): {SprinklersPlaced}\n" +
                $"• صناديق الحريق (FHC): {FhcPlaced}  |  المواسير (Pipe.Create): {PipesCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مشتركات={TeesCreated} | مساليب={TransitionsCreated}\n" +
                $"• الملحقات (ZCV / TDV / PRV / Breeching): {AccessoriesPlaced}";
            if (CreatedSheets.Count > 0)
                msg += "\n• الشيتات المستقلة المنشأة:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    /// <summary>
    /// محرك مكافحة الحريق ثلاثي الأبعاد الكامل (v1.4.0):
    /// • توزيع هرمي هندسي حقيقي: خط رئيسي Feed Main (مثلاً 6") → خطوط فرعية Sub-Mains كل 20 متر (مثلاً 3" أو أوتوماتيك)
    ///   → برانشات يمين وشمال تتدرج أقطارها تلقائياً (2" → 1.5" → 1.25" → 1") وفق NFPA 13 + Drops رأسي لكل رشاش
    /// • استخدام الفاميليز القياسية المدمجة في البرنامج تلقائياً + عزل كل تشغيل في شيت ومسقط مستقل!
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

            // 1. الرايزر الرأسي الرئيسي + وصلة الدفاع المدني (Breeching Inlet)
            double riserDnMm = Math.Max(100.0, opts.FeedMainDnMm);
            Level baseLevel = doc.GetElement(RevitUnitHelper.MakeId(orderedFloors[0].LevelElementId)) as Level;
            if (baseLevel != null)
            {
                ViewPlan baseView = runSession != null ? runSession.GetViewForLevel(orderedFloors[0].LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                double zStartMm = (botElevM * 1000.0) - 200.0;
                double zEndMm = (topElevM * 1000.0) + 3600.0;
                Pipe riserPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, baseLevel.Id,
                    new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet(zStartMm)),
                    new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet(zEndMm)),
                    riserDnMm, runTag, "Main Fire Riser");
                if (riserPipe != null) report.PipesCreated++;

                if (opts.PlaceZcvTdvPrvBreeching)
                {
                    XYZ breechPt = new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet((botElevM * 1000.0) + 1200.0));
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, baseView, StandardMepFamilyKind.BreechingInlet, profile.BreechingInletFamily,
                        breechPt, baseLevel, 0.0, "FDC-01", "Breeching Inlet / Siamese", runTag) != null)
                        report.AccessoriesPlaced++;
                }
            }

            EngineeringCodeCore.GetSprinklerMaxSpacing(opts.HazardClass, out double maxSxM, out double maxSyM, out _);
            if (opts.OverrideBranchSpacingM >= 1.8 && opts.OverrideBranchSpacingM <= 5.5)
            {
                maxSxM = opts.OverrideBranchSpacingM;
                maxSyM = opts.OverrideBranchSpacingM;
            }

            double subMainSpacingMm = Math.Max(6000.0, opts.SubMainSpacingM * 1000.0);
            double maxBranchDn = Math.Max(25.0, opts.MaxBranchDnMm);

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                double floorZMm = fp.ElevationM * 1000.0;
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;

                double branchZMm = floorZMm + avgCeilH + opts.BranchOffsetAboveCeilingMm;
                double mainZMm = floorZMm + avgCeilH + opts.MainOffsetAboveCeilingMm;
                double branchZFt = RevitUnitHelper.MmToFeet(branchZMm);
                double mainZFt = RevitUnitHelper.MmToFeet(mainZMm);

                // A) ZCV + PRV عند مدخل الدور
                if (opts.PlaceZcvTdvPrvBreeching)
                {
                    XYZ zcvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(450.0), riserYFt, mainZFt);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.ZoneControlValve, profile.ZoneControlValveFamily,
                        zcvPt, lvl, 0.0, $"ZCV-{fp.LevelName}", "Zone Control Valve Assembly", runTag) != null)
                        report.AccessoriesPlaced++;

                    double distFromTopM = topElevM - fp.ElevationM;
                    if (EngineeringCodeCore.RequiresFhcPrv(totalFloors, distFromTopM))
                    {
                        XYZ prvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(900.0), riserYFt, mainZFt);
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.PressureReducingValve, profile.PressureReducingValveFamily,
                            prvPt, lvl, 0.0, $"PRV-{fp.LevelName}", "Pressure Reducing Valve (NFPA 14)", runTag) != null)
                            report.AccessoriesPlaced++;
                    }
                }

                // B) شبكة الرشاشات 3D بالهرمية الهندسية الحقيقية: Feed Main (6") -> Sub-Mains (كل 20م) -> Left & Right Branches (2" -> 1.5" -> 1")
                if (opts.GenerateSprinklers && levelRooms.Count > 0)
                {
                    var allSpk = new List<(MepPt2D Pt, double CeilZMm)>();
                    foreach (var rm in levelRooms)
                    {
                        if (rm.Activity == RoomActivityKind.ElectricalOrMech) continue;
                        var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSxM, maxSyM, levelCols, 300.0);
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                        foreach (var pt in grid.Points)
                            allSpk.Add((pt, ceilZMm));
                    }

                    if (allSpk.Count > 0)
                    {
                        // 1) وضع جميع الرشاشات أولاً على منسوب السقف المستعار باستخدام الفاميلي القياسية المدمجة
                        foreach (var spk in allSpk)
                        {
                            XYZ spkPt = new XYZ(RevitUnitHelper.MmToFeet(spk.Pt.X), RevitUnitHelper.MmToFeet(spk.Pt.Y), RevitUnitHelper.MmToFeet(spk.CeilZMm));
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.PendentSprinkler, profile.SprinklerPendentFamily,
                                spkPt, lvl, 0.0, $"SPK-{fp.LevelName}-{report.SprinklersPlaced + 1:000}",
                                "NFPA 13 Auto Sprinkler", runTag) != null)
                                report.SprinklersPlaced++;
                        }

                        // 2) تقسيم الرشاشات إلى نطاقات Sub-Main (كل SubMainSpacingM مثلاً 20 متر على طول المحور الرئيسي X)
                        double minXMm = allSpk.Min(s0 => s0.Pt.X);
                        double maxXMm = allSpk.Max(s0 => s0.Pt.X);
                        double spanXMm = Math.Max(1000.0, maxXMm - minXMm);
                        int bayCount = opts.UseThreeLevelTreeDistribution
                            ? Math.Max(1, (int)Math.Ceiling(spanXMm / subMainSpacingMm))
                            : 1;
                        double actualBayWMm = spanXMm / bayCount;

                        var bayGroups = new List<(double SubMainXMm, List<(MepPt2D Pt, double CeilZMm)> Heads)>();
                        for (int b = 0; b < bayCount; b++)
                        {
                            double bx0 = minXMm + b * actualBayWMm;
                            double bx1 = (b == bayCount - 1) ? (maxXMm + 10.0) : (bx0 + actualBayWMm);
                            var headsInBay = allSpk.Where(s0 => s0.Pt.X >= bx0 - 1.0 && s0.Pt.X < bx1).ToList();
                            if (headsInBay.Count == 0) continue;

                            double subXMm = bayCount == 1
                                ? RevitUnitHelper.FeetToMm(riserXFt)
                                : (bx0 + bx1) * 0.5;
                            bayGroups.Add((subXMm, headsInBay));
                        }

                        // ترتيب الـ Sub-Mains من الأقرب للرايزر إلى الأبعد على خط الـ Feed Main (6 بوصة)
                        double riserXMm = RevitUnitHelper.FeetToMm(riserXFt);
                        double riserYMm = RevitUnitHelper.FeetToMm(riserYFt);
                        bayGroups = bayGroups.OrderBy(g0 => Math.Abs(g0.SubMainXMm - riserXMm)).ToList();

                        // Level 1: Feed Main (مثلاً 150mm / 6") من الرايزر أفقياً لربط جميع نقاط الـ Sub-Mains
                        XYZ feedCursor = new XYZ(riserXFt, riserYFt, mainZFt);
                        Pipe prevFeedPipe = null;
                        double prevFeedDn = opts.FeedMainDnMm;
                        int remTotalHeads = allSpk.Count;
                        XYZ farthestPt = feedCursor;

                        foreach (var bay in bayGroups)
                        {
                            double subXFt = RevitUnitHelper.MmToFeet(bay.SubMainXMm);
                            XYZ feedNode = new XYZ(subXFt, riserYFt, mainZFt);
                            double feedDn = Math.Max(opts.FeedMainDnMm, EngineeringCodeCore.GetFirePipeDnMm(remTotalHeads));

                            if (feedCursor.DistanceTo(feedNode) > RevitUnitHelper.MmToFeet(120.0))
                            {
                                Pipe fpPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, feedCursor, feedNode, feedDn, runTag, $"Feed Main DN{feedDn:0}");
                                if (fpPipe != null)
                                {
                                    report.PipesCreated++;
                                    if (prevFeedPipe != null)
                                    {
                                        if (Math.Abs(feedDn - prevFeedDn) > 1.0 && TryConnectTransition(doc, prevFeedPipe, fpPipe)) report.TransitionsCreated++;
                                        else if (TryConnectElbow(doc, prevFeedPipe, fpPipe)) report.ElbowsCreated++;
                                    }
                                    prevFeedPipe = fpPipe;
                                    prevFeedDn = feedDn;
                                    feedCursor = feedNode;
                                }
                            }

                            // Level 2: Sub-Main (Cross-Main) يتفرع من الـ Feed Main عمودياً (محور Y) ويغذي البرانشات يمين وشمال
                            report.SubMainsCreated++;
                            var rows = GroupIntoRowsMm(bay.Heads, tolMm: Math.Max(900.0, maxSyM * 320.0));
                            // ترتيب الصفوف من الأقرب لخط الـ Feed Main إلى الأبعد (اتجاهين: فوق وتحت الـ Feed Main)
                            var rowsUp = rows.Where(r0 => r0.Average(p0 => p0.Pt.Y) >= riserYMm).OrderBy(r0 => r0.Average(p0 => p0.Pt.Y)).ToList();
                            var rowsDown = rows.Where(r0 => r0.Average(p0 => p0.Pt.Y) < riserYMm).OrderByDescending(r0 => r0.Average(p0 => p0.Pt.Y)).ToList();

                            foreach (var dirRows in new[] { rowsUp, rowsDown })
                            {
                                if (dirRows.Count == 0) continue;
                                XYZ subCursor = feedNode;
                                Pipe prevSubPipe = null;
                                double prevSubDn = 0.0;
                                int remSubHeads = dirRows.Sum(r0 => r0.Count);

                                foreach (var row in dirRows)
                                {
                                    double rowYMm = row.Average(p0 => p0.Pt.Y);
                                    double rowYFt = RevitUnitHelper.MmToFeet(rowYMm);
                                    XYZ subNode = new XYZ(subXFt, rowYFt, mainZFt);

                                    double autoSubDn = EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, remSubHeads));
                                    double subDn = opts.SubMainDnMm > 20.0 ? Math.Max(opts.SubMainDnMm, Math.Min(opts.FeedMainDnMm, autoSubDn)) : autoSubDn;

                                    if (subCursor.DistanceTo(subNode) > RevitUnitHelper.MmToFeet(100.0))
                                    {
                                        Pipe spPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, subCursor, subNode, subDn, runTag, $"Sub-Main DN{subDn:0}");
                                        if (spPipe != null)
                                        {
                                            report.PipesCreated++;
                                            if (prevSubPipe != null)
                                            {
                                                if (Math.Abs(subDn - prevSubDn) > 1.0 && TryConnectTransition(doc, prevSubPipe, spPipe)) report.TransitionsCreated++;
                                                else if (TryConnectElbow(doc, prevSubPipe, spPipe)) report.ElbowsCreated++;
                                            }
                                            else if (prevFeedPipe != null && TryConnectTeeOrElbow(doc, prevFeedPipe, spPipe))
                                            {
                                                report.TeesCreated++;
                                            }
                                            prevSubPipe = spPipe;
                                            prevSubDn = subDn;
                                            subCursor = subNode;
                                        }
                                    }

                                    // Level 3: تقسيم صف الرشاشات إلى برانش يمين وبرانش شمال من الـ Sub-Main (قطر 2" → 1.5" → 1.25" → 1")
                                    XYZ branchAnchor = new XYZ(subXFt, rowYFt, branchZFt);
                                    if (subNode.DistanceTo(branchAnchor) > RevitUnitHelper.MmToFeet(40.0))
                                    {
                                        double stubDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(row.Count));
                                        Pipe stub = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, subNode, branchAnchor, stubDn, runTag, "Branch Riser Stub");
                                        if (stub != null) report.PipesCreated++;
                                    }

                                    var rightHeads = row.Where(h0 => h0.Pt.X >= bay.SubMainXMm).OrderBy(h0 => h0.Pt.X).ToList();
                                    var leftHeads = row.Where(h0 => h0.Pt.X < bay.SubMainXMm).OrderByDescending(h0 => h0.Pt.X).ToList();

                                    foreach (var sideList in new[] { rightHeads, leftHeads })
                                    {
                                        if (sideList.Count == 0) continue;
                                        XYZ brCursor = branchAnchor;
                                        Pipe prevBrPipe = null;
                                        double prevBrDn = 0.0;
                                        int remSide = sideList.Count;

                                        foreach (var spk in sideList)
                                        {
                                            double spkXFt = RevitUnitHelper.MmToFeet(spk.Pt.X);
                                            double spkYFt = RevitUnitHelper.MmToFeet(spk.Pt.Y);
                                            double spkZFt = RevitUnitHelper.MmToFeet(spk.CeilZMm);
                                            XYZ armPt = new XYZ(spkXFt, spkYFt, branchZFt);
                                            XYZ headPt = new XYZ(spkXFt, spkYFt, spkZFt);

                                            // التدرج التلقائي للأقطار يمين وشمال وفق NFPA 13: 50(2") -> 40(1.5") -> 32(1.25") -> 25(1")
                                            double brDn = Math.Min(maxBranchDn, EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, remSide)));
                                            if (brCursor.DistanceTo(armPt) > RevitUnitHelper.MmToFeet(70.0))
                                            {
                                                Pipe bp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, brCursor, armPt, brDn, runTag, $"Branch DN{brDn:0}");
                                                if (bp != null)
                                                {
                                                    report.PipesCreated++;
                                                    if (prevBrPipe != null)
                                                    {
                                                        if (Math.Abs(brDn - prevBrDn) > 1.0 && TryConnectTransition(doc, prevBrPipe, bp)) report.TransitionsCreated++;
                                                        else if (TryConnectElbow(doc, prevBrPipe, bp)) report.ElbowsCreated++;
                                                    }
                                                    prevBrPipe = bp;
                                                    prevBrDn = brDn;
                                                }
                                                brCursor = armPt;
                                            }

                                            // Drop رأسي DN25 من البرانش إلى الرشاش
                                            if (armPt.DistanceTo(headPt) > RevitUnitHelper.MmToFeet(60.0))
                                            {
                                                Pipe drop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, armPt, headPt, 25.0, runTag, "Sprinkler Drop DN25");
                                                if (drop != null)
                                                {
                                                    report.PipesCreated++;
                                                    if (prevBrPipe != null && TryConnectTeeOrElbow(doc, prevBrPipe, drop))
                                                        report.TeesCreated++;
                                                }
                                            }

                                            farthestPt = armPt;
                                            remSide--;
                                        }
                                    }

                                    remSubHeads -= row.Count;
                                }
                            }

                            remTotalHeads -= bay.Heads.Count;
                        }

                        // وضع TDV عند أبعد نقطة في الشبكة
                        if (opts.PlaceZcvTdvPrvBreeching)
                        {
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.TestDrainValve, profile.TestDrainValveFamily,
                                farthestPt, lvl, 0.0, $"TDV-{fp.LevelName}", "Test & Drain Valve (NFPA 13)", runTag) != null)
                                report.AccessoriesPlaced++;
                        }
                    }
                }

                // C) شبكة صناديق الحريق FHC على الجدران المقفولة للطرقات + مواسير DN65
                if (opts.GenerateFhcNetwork)
                {
                    var corridors = levelRooms.Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby).ToList();
                    var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                    var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();

                    var fhcLocs = ComputeFhcLocationsOnCorridorWalls(corridors, levelWalls, levelDoors, opts.FhcCoverageSpacingM);
                    double fhcZFt = RevitUnitHelper.MmToFeet(floorZMm + opts.FhcMountingHeightMm);

                    foreach (var loc in fhcLocs)
                    {
                        XYZ fhcPt = new XYZ(RevitUnitHelper.MmToFeet(loc.X), RevitUnitHelper.MmToFeet(loc.Y), fhcZFt);
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.FireHoseCabinet, profile.FireHoseCabinetFamily,
                            fhcPt, lvl, 0.0, $"FHC-{fp.LevelName}-{report.FhcPlaced + 1:00}",
                            "Fire Hose Cabinet DN65 (NFPA 14)", runTag) != null)
                            report.FhcPlaced++;

                        XYZ topRiserNode = new XYZ(riserXFt, riserYFt, mainZFt);
                        XYZ topFhcNode = new XYZ(fhcPt.X, fhcPt.Y, mainZFt);

                        Pipe pHorz = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topRiserNode, topFhcNode, 65.0, runTag, "FHC Feed DN65");
                        Pipe pDrop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topFhcNode, fhcPt, 65.0, runTag, "FHC Drop DN65");
                        if (pHorz != null) report.PipesCreated++;
                        if (pDrop != null) report.PipesCreated++;
                        if (pHorz != null && pDrop != null && TryConnectElbow(doc, pHorz, pDrop))
                            report.ElbowsCreated++;
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            return report;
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

        private static List<List<(MepPt2D Pt, double CeilZMm)>> GroupIntoRowsMm(
            List<(MepPt2D Pt, double CeilZMm)> pts, double tolMm)
        {
            var sorted = pts.OrderBy(p0 => p0.Pt.Y).ToList();
            var rows = new List<List<(MepPt2D Pt, double CeilZMm)>>();
            foreach (var item in sorted)
            {
                if (rows.Count == 0 || Math.Abs(item.Pt.Y - rows[rows.Count - 1][0].Pt.Y) > tolMm)
                    rows.Add(new List<(MepPt2D Pt, double CeilZMm)> { item });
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

        private static bool TryConnectElbow(Document doc, Pipe p1, Pipe p2)
        {
            try
            {
                GetClosestConnectors(p1, p2, out Connector c1, out Connector c2);
                if (c1 == null || c2 == null || c1.IsConnected || c2.IsConnected) return false;
                doc.Create.NewElbowFitting(c1, c2);
                return true;
            }
            catch { return false; }
        }

        private static bool TryConnectTransition(Document doc, Pipe p1, Pipe p2)
        {
            try
            {
                GetClosestConnectors(p1, p2, out Connector c1, out Connector c2);
                if (c1 == null || c2 == null || c1.IsConnected || c2.IsConnected) return false;
                doc.Create.NewTransitionFitting(c1, c2);
                return true;
            }
            catch { return false; }
        }

        private static bool TryConnectTeeOrElbow(Document doc, Pipe mainPipe, Pipe branchPipe)
        {
            try
            {
                GetClosestConnectors(mainPipe, branchPipe, out Connector c1, out Connector c2);
                if (c1 == null || c2 == null) return false;
                doc.Create.NewElbowFitting(c1, c2);
                return true;
            }
            catch { return false; }
        }

        private static void GetClosestConnectors(Pipe p1, Pipe p2, out Connector best1, out Connector best2)
        {
            best1 = null; best2 = null;
            double minD = double.MaxValue;
            foreach (Connector c1 in p1.ConnectorManager.Connectors)
            {
                foreach (Connector c2 in p2.ConnectorManager.Connectors)
                {
                    double d = c1.Origin.DistanceTo(c2.Origin);
                    if (d < minD) { minD = d; best1 = c1; best2 = c2; }
                }
            }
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
