using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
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
        public bool GenerateSprinklers { get; set; } = true;
        public bool GenerateFhcNetwork { get; set; } = true;
        public bool PlaceZcvTdvPrvBreeching { get; set; } = true;
        public double BranchOffsetAboveCeilingMm { get; set; } = 320.0;
        public double MainOffsetAboveCeilingMm { get; set; } = 450.0;
        public double FhcMountingHeightMm { get; set; } = 1350.0;
        public double FhcCoverageSpacingM { get; set; } = 30.0;
    }

    public class FireNetwork3DReport
    {
        public int LevelsProcessed { get; set; }
        public int SprinklersPlaced { get; set; }
        public int FhcPlaced { get; set; }
        public int PipesCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TeesCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int AccessoriesPlaced { get; set; }
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string msg =
                $"الأدوار المنفَّذة: {LevelsProcessed}\n" +
                $"• الرشاشات (Sprinklers): {SprinklersPlaced}\n" +
                $"• صناديق الحريق (FHC): {FhcPlaced}\n" +
                $"• المواسير (Pipe.Create): {PipesCreated}\n" +
                $"• القطع الأصلية: كيعان={ElbowsCreated} | مشتركات={TeesCreated} | مساليب={TransitionsCreated}\n" +
                $"• الملحقات (ZCV / TDV / PRV / Breeching): {AccessoriesPlaced}";
            if (Notes.Count > 0)
                msg += "\n\nملاحظات:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    /// <summary>
    /// محرك مكافحة الحريق ثلاثي الأبعاد الكامل (Phase 2):
    /// يأخذ نقطة الرايزر فقط ثم يبني على كل الأدوار المعلّمة:
    /// 1) شبكة الرشاشات 3D (Pipe.Create + كيعان ومشتركات ومساليب الريفت من Routing Preferences + Drops/Arm-Overs)
    /// 2) شبكة صناديق الحريق FHC الكاملة على الجدران المقفولة للطرقات (DN65) + ZCV + TDV + PRV + Breeching Inlet
    /// </summary>
    public static class AutoFireFighting3DEngine
    {
        public static FireNetwork3DReport BuildCompleteNetworkFromRiser(
            Document doc,
            XYZ riserPointFeet,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            FireNetwork3DOptions opts)
        {
            var report = new FireNetwork3DReport();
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

            FamilySymbol spkSym = ResolveAndActivateSymbol(doc, profile.SprinklerPendentFamily, BuiltInCategory.OST_Sprinklers, "pend", "pendant", "sprinkler");
            FamilySymbol fhcSym = ResolveAndActivateSymbol(doc, profile.FireHoseCabinetFamily,
                new[] { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_PlumbingFixtures },
                "fhc", "hose", "cabinet", "fire");
            FamilySymbol zcvSym = ResolveAndActivateSymbol(doc, profile.ZoneControlValveFamily, BuiltInCategory.OST_PipeAccessory, "zcv", "zone", "control", "gate", "valve");
            FamilySymbol tdvSym = ResolveAndActivateSymbol(doc, profile.TestDrainValveFamily, BuiltInCategory.OST_PipeAccessory, "tdv", "test", "drain");
            FamilySymbol prvSym = ResolveAndActivateSymbol(doc, profile.PressureReducingValveFamily, BuiltInCategory.OST_PipeAccessory, "prv", "reducing", "pressure");
            FamilySymbol breechSym = ResolveAndActivateSymbol(doc, profile.BreechingInletFamily,
                new[] { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_SpecialityEquipment },
                "breech", "siamese", "fdc", "inlet");

            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            double topElevM = orderedFloors.Max(f0 => f0.ElevationM);
            double botElevM = orderedFloors.Min(f0 => f0.ElevationM);
            int totalFloors = orderedFloors.Count;

            ElementId pipeTypeId = pipeType.Id;
            ElementId sysTypeId = sysType.Id;
            double riserXFt = riserPointFeet.X;
            double riserYFt = riserPointFeet.Y;

            // 1. بناء الرايزر الرأسي الرئيسي DN150/DN100 يمتد عبر كل الأدوار المعلّمة
            double riserDnMm = totalFloors >= 6 ? 150.0 : 100.0;
            Level baseLevel = doc.GetElement(RevitUnitHelper.MakeId(orderedFloors[0].LevelElementId)) as Level;
            if (baseLevel != null)
            {
                double zStartMm = (botElevM * 1000.0) - 200.0;
                double zEndMm = (topElevM * 1000.0) + 3600.0;
                Pipe riserPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, baseLevel.Id,
                    new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet(zStartMm)),
                    new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet(zEndMm)),
                    riserDnMm);
                if (riserPipe != null) report.PipesCreated++;

                // 2. وضع وصلة الدفاع المدني (Breeching Inlet / Siamese) عند منسوب الدور الأرضي / الأدنى
                if (opts.PlaceZcvTdvPrvBreeching && breechSym != null)
                {
                    XYZ breechPt = new XYZ(riserXFt, riserYFt, RevitUnitHelper.MmToFeet((botElevM * 1000.0) + 1200.0));
                    FamilyInstance fiB = PlaceNonHostedInstance(doc, breechSym, breechPt, baseLevel, "FDC-01", "Breeching Inlet / Siamese Connection");
                    if (fiB != null) report.AccessoriesPlaced++;
                }
            }

            // 3. معالجة كل دور معلّم: رشاشات + مواسير + كيعان ومشتركات ومساليب + FHC + ZCV + TDV + PRV
            EngineeringCodeCore.GetSprinklerMaxSpacing(opts.HazardClass, out double maxSxM, out double maxSyM, out _);

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                double floorZMm = fp.ElevationM * 1000.0;
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;

                double branchZMm = floorZMm + avgCeilH + opts.BranchOffsetAboveCeilingMm;
                double mainZMm = floorZMm + avgCeilH + opts.MainOffsetAboveCeilingMm;
                double branchZFt = RevitUnitHelper.MmToFeet(branchZMm);
                double mainZFt = RevitUnitHelper.MmToFeet(mainZMm);

                // A) ZCV + TDV (+ PRV عند الحاجة حسب ارتفاع المبنى ≥ 10 طوابق أو فرق ضغط ≥ 35م)
                if (opts.PlaceZcvTdvPrvBreeching)
                {
                    XYZ zcvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(450.0), riserYFt, mainZFt);
                    if (zcvSym != null && PlaceNonHostedInstance(doc, zcvSym, zcvPt, lvl, $"ZCV-{fp.LevelName}", "Zone Control Valve Assembly") != null)
                        report.AccessoriesPlaced++;

                    double distFromTopM = topElevM - fp.ElevationM;
                    if (EngineeringCodeCore.RequiresFhcPrv(totalFloors, distFromTopM) && prvSym != null)
                    {
                        XYZ prvPt = new XYZ(riserXFt + RevitUnitHelper.MmToFeet(900.0), riserYFt, mainZFt);
                        if (PlaceNonHostedInstance(doc, prvSym, prvPt, lvl, $"PRV-{fp.LevelName}", "Pressure Reducing Valve (NFPA 14)") != null)
                            report.AccessoriesPlaced++;
                    }
                }

                // B) شبكة الرشاشات 3D + المواسير + Drops / Arm-Overs
                if (opts.GenerateSprinklers && levelRooms.Count > 0)
                {
                    var allLevelSpkPtsMm = new List<(MepPt2D Pt, double CeilZMm)>();
                    foreach (var rm in levelRooms)
                    {
                        if (rm.Activity == RoomActivityKind.ElectricalOrMech) continue;
                        var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSxM, maxSyM, levelCols, 300.0);
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                        foreach (var pt in grid.Points)
                            allLevelSpkPtsMm.Add((pt, ceilZMm));
                    }

                    if (allLevelSpkPtsMm.Count > 0)
                    {
                        // تجميع الرشاشات في صفوف أفقية (Branches) وربطها بخط رئيسي (Main) متصل بالرايزر
                        var groupedRows = GroupIntoRowsMm(allLevelSpkPtsMm, tolMm: 900.0);
                        double mainXMm = RevitUnitHelper.FeetToMm(riserXFt);
                        double mainDnMm = EngineeringCodeCore.GetFirePipeDnMm(allLevelSpkPtsMm.Count);

                        Pipe prevMainPipe = null;
                        double prevMainYFt = RevitUnitHelper.MmToFeet(RevitUnitHelper.FeetToMm(riserYFt));
                        XYZ mainOrigin = new XYZ(riserXFt, riserYFt, mainZFt);

                        int rowIdx = 0;
                        int remainingHeads = allLevelSpkPtsMm.Count;
                        XYZ lastBranchEndPt = mainOrigin;

                        foreach (var row in groupedRows)
                        {
                            rowIdx++;
                            var sortedRow = row.OrderBy(p0 => p0.Pt.X).ToList();
                            double rowYMm = sortedRow.Average(p0 => p0.Pt.Y);
                            double rowYFt = RevitUnitHelper.MmToFeet(rowYMm);

                            XYZ mainNode = new XYZ(riserXFt, rowYFt, mainZFt);
                            double curMainDn = EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, remainingHeads));

                            if (mainOrigin.DistanceTo(mainNode) > RevitUnitHelper.MmToFeet(120.0))
                            {
                                Pipe mp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, mainOrigin, mainNode, curMainDn);
                                if (mp != null)
                                {
                                    report.PipesCreated++;
                                    if (prevMainPipe != null)
                                    {
                                        if (Math.Abs(curMainDn - mainDnMm) > 1.0)
                                        {
                                            if (TryConnectTransition(doc, prevMainPipe, mp)) report.TransitionsCreated++;
                                        }
                                        else
                                        {
                                            if (TryConnectElbow(doc, prevMainPipe, mp)) report.ElbowsCreated++;
                                        }
                                    }
                                    prevMainPipe = mp;
                                    mainDnMm = curMainDn;
                                    mainOrigin = mainNode;
                                }
                            }

                            // بناء خط الفرع (Branch Line) على طول الصف مع Drop رأسي لكل رشاش
                            XYZ branchAnchor = new XYZ(riserXFt, rowYFt, branchZFt);
                            if (mainNode.DistanceTo(branchAnchor) > RevitUnitHelper.MmToFeet(50.0))
                            {
                                Pipe riserStub = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, mainNode, branchAnchor, EngineeringCodeCore.GetFirePipeDnMm(sortedRow.Count));
                                if (riserStub != null) report.PipesCreated++;
                            }

                            Pipe prevBrPipe = null;
                            XYZ prevBrPt = branchAnchor;
                            int remOnRow = sortedRow.Count;

                            foreach (var spk in sortedRow)
                            {
                                double spkXFt = RevitUnitHelper.MmToFeet(spk.Pt.X);
                                double spkYFt = RevitUnitHelper.MmToFeet(spk.Pt.Y);
                                double spkCeilZFt = RevitUnitHelper.MmToFeet(spk.CeilZMm);

                                XYZ armPt = new XYZ(spkXFt, spkYFt, branchZFt);
                                XYZ spkPt = new XYZ(spkXFt, spkYFt, spkCeilZFt);

                                // وضع فاميلي الرشاش على منسوب السقف المستعار
                                if (spkSym != null)
                                {
                                    FamilyInstance spkInst = PlaceNonHostedInstance(doc, spkSym, spkPt, lvl, $"SPK-{fp.LevelName}-{report.SprinklersPlaced + 1:000}", "NFPA 13 Auto Sprinkler");
                                    if (spkInst != null) report.SprinklersPlaced++;
                                }

                                // ماسورة الفرع إلى نقطة الإسقاط فوق الرشاش
                                double brDn = EngineeringCodeCore.GetFirePipeDnMm(Math.Max(1, remOnRow));
                                if (prevBrPt.DistanceTo(armPt) > RevitUnitHelper.MmToFeet(80.0))
                                {
                                    Pipe bp = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, prevBrPt, armPt, brDn);
                                    if (bp != null)
                                    {
                                        report.PipesCreated++;
                                        if (prevBrPipe != null && TryConnectElbow(doc, prevBrPipe, bp))
                                            report.ElbowsCreated++;
                                        prevBrPipe = bp;
                                    }
                                    prevBrPt = armPt;
                                }

                                // Drop / Arm-Over رأسي DN25 من خط الفرع إلى الرشاش
                                if (armPt.DistanceTo(spkPt) > RevitUnitHelper.MmToFeet(80.0))
                                {
                                    Pipe dropPipe = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, armPt, spkPt, 25.0);
                                    if (dropPipe != null)
                                    {
                                        report.PipesCreated++;
                                        if (prevBrPipe != null && TryConnectTeeOrElbow(doc, prevBrPipe, dropPipe))
                                            report.TeesCreated++;
                                    }
                                }

                                remOnRow--;
                                lastBranchEndPt = armPt;
                            }

                            remainingHeads -= sortedRow.Count;
                        }

                        // وضع TDV عند أبعد نقطة في شبكة الرشاشات للدور
                        if (opts.PlaceZcvTdvPrvBreeching && tdvSym != null)
                        {
                            FamilyInstance tdvInst = PlaceNonHostedInstance(doc, tdvSym, lastBranchEndPt, lvl, $"TDV-{fp.LevelName}", "Test & Drain Valve (NFPA 13)");
                            if (tdvInst != null) report.AccessoriesPlaced++;
                        }
                    }
                }

                // C) توزيع صناديق الحريق FHC على الجدران المقفولة للطرقات + مواسير DN65 مربوطة بالرايزر
                if (opts.GenerateFhcNetwork)
                {
                    var corridors = levelRooms.Where(r0 => r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby).ToList();
                    var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                    var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();

                    var fhcLocations = ComputeFhcLocationsOnCorridorWalls(corridors, levelWalls, levelDoors, opts.FhcCoverageSpacingM);
                    double fhcZFt = RevitUnitHelper.MmToFeet(floorZMm + opts.FhcMountingHeightMm);

                    foreach (var loc in fhcLocations)
                    {
                        XYZ fhcPt = new XYZ(RevitUnitHelper.MmToFeet(loc.X), RevitUnitHelper.MmToFeet(loc.Y), fhcZFt);
                        if (fhcSym != null)
                        {
                            FamilyInstance fhcInst = PlaceNonHostedInstance(doc, fhcSym, fhcPt, lvl, $"FHC-{fp.LevelName}-{report.FhcPlaced + 1:00}", "Fire Hose Cabinet DN65 (NFPA 14)");
                            if (fhcInst != null) report.FhcPlaced++;
                        }

                        // مد ماسورة DN65 أفقية على منسوب السقف + نازل رأسي للصندوق
                        XYZ topRiserNode = new XYZ(riserXFt, riserYFt, mainZFt);
                        XYZ topFhcNode = new XYZ(fhcPt.X, fhcPt.Y, mainZFt);

                        Pipe pHorz = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topRiserNode, topFhcNode, 65.0);
                        Pipe pDrop = CreatePipeSafe(doc, sysTypeId, pipeTypeId, lvl.Id, topFhcNode, fhcPt, 65.0);
                        if (pHorz != null) report.PipesCreated++;
                        if (pDrop != null) report.PipesCreated++;
                        if (pHorz != null && pDrop != null && TryConnectElbow(doc, pHorz, pDrop))
                            report.ElbowsCreated++;
                    }
                }
            }

            return report;
        }

        private static List<MepPt2D> ComputeFhcLocationsOnCorridorWalls(
            List<MepRoomModel> corridors,
            List<MepWallModel> levelWalls,
            List<MepDoorModel> levelDoors,
            double maxSpacingM)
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

                // تقسيم كل جدار طرقة طويل بحيث لا تتجاوز المسافة بين أي صندوقين 30 متر، مع استبعاد مواقع الأبواب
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
            XYZ startPt, XYZ endPt, double diameterMm)
        {
            if (startPt.DistanceTo(endPt) < RevitUnitHelper.MmToFeet(30.0)) return null;
            try
            {
                Pipe p = Pipe.Create(doc, sysTypeId, pipeTypeId, levelId, startPt, endPt);
                Parameter diaParam = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (diaParam != null && !diaParam.IsReadOnly)
                    diaParam.Set(RevitUnitHelper.MmToFeet(diameterMm));
                return p;
            }
            catch
            {
                return null;
            }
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

        private static bool TryConnectTeeOrElbow(Document doc, Pipe mainPipe, Pipe dropPipe)
        {
            try
            {
                GetClosestConnectors(mainPipe, dropPipe, out Connector c1, out Connector c2);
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

        private static FamilyInstance PlaceNonHostedInstance(
            Document doc, FamilySymbol sym, XYZ pt, Level lvl, string mark, string comments)
        {
            try
            {
                if (!sym.IsActive) sym.Activate();
                FamilyInstance fi = doc.Create.NewFamilyInstance(pt, sym, lvl, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                Parameter pMark = fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (pMark != null && !pMark.IsReadOnly) pMark.Set(mark ?? "");
                Parameter pCom = fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (pCom != null && !pCom.IsReadOnly) pCom.Set(comments ?? "");
                return fi;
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

        private static FamilySymbol ResolveAndActivateSymbol(Document doc, string mappedName, BuiltInCategory cat, params string[] keywords)
        {
            return ResolveAndActivateSymbol(doc, mappedName, new[] { cat }, keywords);
        }

        private static FamilySymbol ResolveAndActivateSymbol(Document doc, string mappedName, BuiltInCategory[] cats, params string[] keywords)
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
