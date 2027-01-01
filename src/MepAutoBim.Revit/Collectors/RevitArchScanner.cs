using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Helpers;

namespace MepAutoBim.Revit.Collectors
{
    /// <summary>
    /// محرك قراءة المعماري الذكي:
    /// 1) يسحب جميع Floor Plans والأدوار (Levels) تلقائياً من المشروع (سواء دورين أو 10 أدوار أو أكثر)
    /// 2) بمجرد تعليم أي دور/أدوار من المستخدم (بدون أي زر مسح) يفحص المعماري (Host + RevitLinkInstance) تلقائياً
    ///    ويستخرج: الغرف، الطرقات، السلالم، الجدران المقفولة، الأبواب والمخارج، الأعمدة، الأسقف المستعارة، ومناطق الخروج وواجهات الهروب!
    /// </summary>
    public static class RevitArchScanner
    {
        public static ArchScanResult LatestScan { get; private set; }

        /// <summary>
        /// سحب جميع الـ Floor Plans والأدوار تلقائياً من مشروع Revit مرتبة تصاعدياً حسب المنسوب
        /// </summary>
        public static List<MepFloorPlanItem> CollectProjectFloorPlans(Document doc)
        {
            var result = new List<MepFloorPlanItem>();
            if (doc == null) return result;

            Level activeLvl = doc.ActiveView?.GenLevel;
            long activeLvlId = activeLvl != null ? RevitUnitHelper.GetIdValue(activeLvl.Id) : -1L;

            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(lv => lv.Elevation)
                .ToList();

            var floorViews = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(vp => !vp.IsTemplate && vp.ViewType == ViewType.FloorPlan && vp.GenLevel != null)
                .ToList();

            var viewByLevel = new Dictionary<long, ViewPlan>();
            // أولوية قصوى للمساقط المعمارية الأصلية (تجاهل المساقط المنسوخة MEP-FF / MEP-HV / MEP-SM / MEP-FA / MEP-LS)
            foreach (var vp in floorViews.OrderBy(v0 => v0.Name.StartsWith("MEP-", StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(v0 => v0.Name))
            {
                long lid = RevitUnitHelper.GetIdValue(vp.GenLevel.Id);
                if (!viewByLevel.ContainsKey(lid))
                    viewByLevel[lid] = vp;
            }

            foreach (var lv in levels)
            {
                long lid = RevitUnitHelper.GetIdValue(lv.Id);
                viewByLevel.TryGetValue(lid, out ViewPlan fpView);

                bool isAct = lid == activeLvlId || (activeLvlId < 0 && result.Count == 0);
                result.Add(new MepFloorPlanItem
                {
                    LevelElementId = lid,
                    FloorPlanViewId = fpView != null ? RevitUnitHelper.GetIdValue(fpView.Id) : -1L,
                    FloorPlanName = fpView != null ? fpView.Name : lv.Name,
                    LevelName = lv.Name,
                    ElevationM = RevitUnitHelper.FeetToMeters(lv.Elevation),
                    IsActivePlan = isAct,
                    IsSelected = isAct
                });
            }

            return result;
        }

        /// <summary>
        /// مسح تلقائي فوري لمجموعة الأدوار التي علّمها المستخدم (دور واحد أو عدة أدوار من أصل 10+ أدوار)
        /// </summary>
        public static ArchScanResult ScanSelectedLevels(Document hostDoc, IList<MepFloorPlanItem> selectedFloors, double levelTolMm = 650.0)
        {
            var res = new ArchScanResult();
            if (hostDoc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                res.ScannedFloorsSummary = "No floors selected yet.";
                LatestScan = res;
                return res;
            }

            var targetLevels = new List<(long LevelId, string Name, double ElevMm)>();
            foreach (var fp in selectedFloors)
            {
                res.ScannedLevelIds.Add(fp.LevelElementId);
                targetLevels.Add((fp.LevelElementId, fp.LevelName, fp.ElevationM * 1000.0));
            }

            res.ScannedFloorsSummary = selectedFloors.Count == 1
                ? selectedFloors[0].LevelName
                : $"{selectedFloors.Count} floors ({string.Join(", ", selectedFloors.Take(3).Select(f0 => f0.LevelName))}{(selectedFloors.Count > 3 ? "..." : "")})";

            // 1. مسح الموديل الحالي
            ScanSingleDocForLevels(hostDoc, Transform.Identity, isFromLink: false, linkName: "", targetLevels, levelTolMm, res);

            // 2. مسح جميع الموديلات المربوطة (RevitLinkInstance) مع تطبيق GetTotalTransform()
            var links = new FilteredElementCollector(hostDoc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            foreach (var link in links)
            {
                Document linkDoc = null;
                try { linkDoc = link.GetLinkDocument(); } catch { }
                if (linkDoc == null) continue;

                res.LinksScannedCount++;
                Transform xf = link.GetTotalTransform();
                ScanSingleDocForLevels(linkDoc, xf, isFromLink: true, linkName: link.Name, targetLevels, levelTolMm, res);
            }

            // 3. ربط الأسقف، تصنيف جدران الطرقات، اكتشاف أبواب المخارج، وبناء مناطق الخروج وواجهات الهروب
            EnrichRoomCeilingHeights(res);
            EnrichCorridorWallsAndExitDoors(res);
            BuildExitZonesAndEscapeFacades(res);

            // 4. تحديث شارة الإحصاءات المصغّرة على كل دور معلّم في القائمة
            foreach (var fp in selectedFloors)
            {
                fp.RoomsCount = res.Rooms.Count(r0 => r0.LevelElementId == fp.LevelElementId);
                fp.CorridorsCount = res.Rooms.Count(r0 => r0.LevelElementId == fp.LevelElementId &&
                    (r0.Activity == RoomActivityKind.Corridor || r0.Activity == RoomActivityKind.Lobby));
                fp.StairsCount = res.Stairs.Count(s0 => string.Equals(s0.LevelName, fp.LevelName, StringComparison.OrdinalIgnoreCase));
            }

            LatestScan = res;
            return res;
        }

        /// <summary>
        /// توليد MEP Spaces تلقائياً من الجدران المقفولة للأدوار المعلّمة إذا لم يكن المعماري يحتوي على Rooms
        /// </summary>
        public static int AutoCreateSpacesForLevels(Document doc, IList<MepFloorPlanItem> selectedFloors)
        {
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0) return 0;

            int created = 0;
            using (var tx = new Transaction(doc, "MEP AUTO BIM — Auto Create Spaces"))
            {
                tx.Start();

                var linkTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(RevitLinkType))
                    .Cast<RevitLinkType>()
                    .ToList();
                foreach (var lt in linkTypes)
                {
                    Parameter rb = lt.get_Parameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING);
                    if (rb != null && !rb.IsReadOnly && rb.AsInteger() == 0)
                        rb.Set(1);
                }

                Phase activePhase = null;
                if (doc.ActiveView != null)
                {
                    Parameter pParam = doc.ActiveView.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (pParam != null && pParam.HasValue)
                        activePhase = doc.GetElement(pParam.AsElementId()) as Phase;
                }
                if (activePhase == null && doc.Phases.Size > 0)
                    activePhase = doc.Phases.get_Item(doc.Phases.Size - 1);

                if (activePhase != null)
                {
                    foreach (var fp in selectedFloors)
                    {
                        Level lv = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                        if (lv == null) continue;
                        View v = fp.FloorPlanViewId > 0 ? (doc.GetElement(RevitUnitHelper.MakeId(fp.FloorPlanViewId)) as View) : doc.ActiveView;
                        try
                        {
                            ICollection<ElementId> ids = doc.Create.NewSpaces2(lv, activePhase, v ?? doc.ActiveView);
                            if (ids != null) created += ids.Count;
                        }
                        catch { }
                    }
                }

                tx.Commit();
            }
            return created;
        }

        private static bool TryMatchLevel(
            double elevMm, List<(long LevelId, string Name, double ElevMm)> targets, double tolMm,
            out long matchedId, out string matchedName)
        {
            matchedId = -1;
            matchedName = "";
            double bestD = tolMm;
            foreach (var t in targets)
            {
                double d = Math.Abs(elevMm - t.ElevMm);
                if (d <= bestD)
                {
                    bestD = d;
                    matchedId = t.LevelId;
                    matchedName = t.Name;
                }
            }
            return matchedId >= 0;
        }

        private static bool TryMatchVerticalSpan(
            double zMinMm, double zMaxMm, List<(long LevelId, string Name, double ElevMm)> targets, double tolMm,
            out long matchedId, out string matchedName)
        {
            matchedId = -1;
            matchedName = "";
            foreach (var t in targets)
            {
                if (zMaxMm >= t.ElevMm + 250.0 && zMinMm <= t.ElevMm + 3400.0 + tolMm)
                {
                    matchedId = t.LevelId;
                    matchedName = t.Name;
                    return true;
                }
            }
            return false;
        }

        private static void ScanSingleDocForLevels(
            Document doc, Transform xf, bool isFromLink, string linkName,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, ArchScanResult res)
        {
            CollectCeilings(doc, xf, isFromLink, targets, tolMm, res.Ceilings);
            CollectRoomsAndSpaces(doc, xf, isFromLink, linkName, targets, tolMm, res.Rooms);
            CollectWalls(doc, xf, isFromLink, targets, tolMm, res.Walls);
            CollectDoors(doc, xf, isFromLink, targets, tolMm, res.Doors);
            CollectColumns(doc, xf, isFromLink, targets, tolMm, res.Columns);
            CollectStairs(doc, xf, isFromLink, targets, tolMm, res.Stairs);
        }

        private static void CollectRoomsAndSpaces(
            Document doc, Transform xf, bool isFromLink, string linkName,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepRoomModel> outRooms)
        {
            var opts = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
            var spatials = new FilteredElementCollector(doc)
                .OfClass(typeof(SpatialElement))
                .WhereElementIsNotElementType()
                .Cast<SpatialElement>()
                .Where(se => (se is Room || se is Space) && se.Area > 1.0)
                .ToList();

            foreach (var se in spatials)
            {
                Level lvl = se.Level;
                double rawZMm = lvl != null ? RevitUnitHelper.FeetToMm(lvl.Elevation) : 0.0;
                double worldZMm = RevitUnitHelper.FeetToMm(xf.OfPoint(new XYZ(0, 0, RevitUnitHelper.MmToFeet(rawZMm))).Z);

                if (!TryMatchLevel(worldZMm, targets, tolMm, out long matchedLvlId, out string matchedLvlName))
                    continue;

                IList<IList<BoundarySegment>> loops;
                try { loops = se.GetBoundarySegments(opts); }
                catch { continue; }
                if (loops == null || loops.Count == 0) continue;

                var polys = new List<MepPolygon2D>();
                var wallIds = new HashSet<long>();
                foreach (var loop in loops)
                {
                    var poly = new MepPolygon2D();
                    foreach (var seg in loop)
                    {
                        if (seg.ElementId != null && seg.ElementId != ElementId.InvalidElementId)
                            wallIds.Add(RevitUnitHelper.GetIdValue(seg.ElementId));
                        Curve c = seg.GetCurve();
                        if (c == null) continue;
                        IList<XYZ> pts = c.Tessellate();
                        int take = Math.Max(1, pts.Count - 1);
                        for (int i = 0; i < take; i++)
                        {
                            var p2 = RevitUnitHelper.ToPt2DMm(xf.OfPoint(pts[i]));
                            if (poly.Points.Count == 0 || poly.Points[poly.Points.Count - 1].DistanceTo(p2) > 10.0)
                                poly.Points.Add(p2);
                        }
                    }
                    if (poly.Points.Count >= 2 && poly.Points[0].DistanceTo(poly.Points[poly.Points.Count - 1]) <= 15.0)
                        poly.Points.RemoveAt(poly.Points.Count - 1);
                    if (poly.IsValid && poly.ComputeAreaM2() >= 0.5)
                        polys.Add(poly);
                }

                if (polys.Count == 0) continue;
                polys = polys.OrderByDescending(p0 => p0.ComputeAreaM2()).ToList();

                double defaultCeilMm = 3000.0;
                if (se is Room rm && rm.UnboundedHeight > 1.0)
                    defaultCeilMm = Math.Min(6000.0, RevitUnitHelper.FeetToMm(rm.UnboundedHeight));
                else if (se is Space sp && sp.UnboundedHeight > 1.0)
                    defaultCeilMm = Math.Min(6000.0, RevitUnitHelper.FeetToMm(sp.UnboundedHeight));

                double areaM2 = RevitUnitHelper.SqFeetToSqMeters(se.Area);
                string cleanName = string.IsNullOrWhiteSpace(se.Name) ? "Room" : se.Name;
                RoomActivityKind act = EngineeringCodeCore.ClassifyRoomActivity(cleanName);

                var model = new MepRoomModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(se.Id),
                    LevelElementId = matchedLvlId,
                    RoomNumber = se.Number ?? "",
                    RoomName = cleanName,
                    Activity = act,
                    LevelName = matchedLvlName,
                    LevelElevationMm = worldZMm,
                    CeilingHeightMm = defaultCeilMm,
                    IsFromLink = isFromLink,
                    LinkName = linkName ?? "",
                    IsMepSpace = se is Space,
                    OuterBoundary = polys[0],
                    AreaM2 = areaM2 > 0.1 ? areaM2 : polys[0].ComputeAreaM2(),
                    SuggestedAch = EngineeringCodeCore.GetSuggestedAch(act),
                    SuggestedTr = EngineeringCodeCore.ComputeSuggestedCoolingTr(act, areaM2, 25.0),
                    CustomRoomHeightM = Math.Round(defaultCeilMm / 1000.0, 2),
                    SuppressionAgent = act == RoomActivityKind.ElectricalOrMech ? SuppressionSystemKind.CO2 : SuppressionSystemKind.WaterSprinklers,
                    RoomFireProtection = act == RoomActivityKind.ElectricalOrMech
                        ? RoomFireProtectionKind.CO2
                        : (act == RoomActivityKind.StairEnclosure ? RoomFireProtectionKind.None : RoomFireProtectionKind.Sprinklers),
                    AssignedHvacSystem = (act == RoomActivityKind.StairEnclosure || act == RoomActivityKind.Toilet || act == RoomActivityKind.Parking)
                        ? RoomHvacSystemKind.Unconditioned
                        : RoomHvacSystemKind.CentralAHU,
                    UseTrSizing = true,
                    SuggestedDetectorCode = EngineeringCodeCore.GetSuggestedDetectorCode(act),
                    OccupantLoadCount = EngineeringCodeCore.ComputeOccupantLoad(act, areaM2)
                };
                for (int i = 1; i < polys.Count; i++) model.InnerLoops.Add(polys[i]);
                model.BoundingWallIds.AddRange(wallIds);
                outRooms.Add(model);
            }
        }

        private static void CollectWalls(
            Document doc, Transform xf, bool isFromLink,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepWallModel> outWalls)
        {
            var walls = new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType().Cast<Wall>().ToList();
            foreach (var w in walls)
            {
                LocationCurve lc = w.Location as LocationCurve;
                if (lc == null || lc.Curve == null) continue;
                BoundingBoxXYZ bb = w.get_BoundingBox(null);
                if (bb == null) continue;

                double zMinMm = RevitUnitHelper.FeetToMm(Math.Min(xf.OfPoint(bb.Min).Z, xf.OfPoint(bb.Max).Z));
                double zMaxMm = RevitUnitHelper.FeetToMm(Math.Max(xf.OfPoint(bb.Min).Z, xf.OfPoint(bb.Max).Z));
                if (!TryMatchVerticalSpan(zMinMm, zMaxMm, targets, tolMm, out long matchedLvlId, out _))
                    continue;

                var s2 = RevitUnitHelper.ToPt2DMm(xf.OfPoint(lc.Curve.GetEndPoint(0)));
                var e2 = RevitUnitHelper.ToPt2DMm(xf.OfPoint(lc.Curve.GetEndPoint(1)));
                if (s2.DistanceTo(e2) < 100.0) continue;

                string wtName = w.WallType != null ? w.WallType.Name : "Wall";
                string frText = w.WallType?.get_Parameter(BuiltInParameter.FIRE_RATING)?.AsString() ?? "";
                double frHrs = EngineeringCodeCore.ParseFireRatingHours(frText + " " + wtName);
                bool isExt = w.WallType != null && w.WallType.Function == WallFunction.Exterior;

                WallRoleKind role = frHrs >= 0.5
                    ? WallRoleKind.FireRated
                    : (isExt ? WallRoleKind.Exterior : WallRoleKind.InteriorPartition);

                outWalls.Add(new MepWallModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(w.Id),
                    LevelElementId = matchedLvlId,
                    WallTypeName = wtName,
                    Role = role,
                    FireRatingHours = frHrs,
                    ThicknessMm = RevitUnitHelper.FeetToMm(w.Width),
                    StartMm = s2,
                    EndMm = e2,
                    BaseElevationMm = zMinMm,
                    TopElevationMm = zMaxMm,
                    IsFromLink = isFromLink
                });
            }
        }

        private static void CollectDoors(
            Document doc, Transform xf, bool isFromLink,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepDoorModel> outDoors)
        {
            var doors = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Doors)
                .WhereElementIsNotElementType()
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>()
                .ToList();

            foreach (var d in doors)
            {
                LocationPoint lp = d.Location as LocationPoint;
                if (lp == null) continue;
                XYZ wp = xf.OfPoint(lp.Point);
                double zMm = RevitUnitHelper.FeetToMm(wp.Z);
                if (!TryMatchLevel(zMm, targets, tolMm + 400.0, out long matchedLvlId, out string matchedLvlName))
                    continue;

                double widthMm = 1000.0;
                Parameter wpParam = d.Symbol?.get_Parameter(BuiltInParameter.DOOR_WIDTH) ??
                                    d.Symbol?.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM);
                if (wpParam != null && wpParam.HasValue)
                    widthMm = Math.Max(600.0, RevitUnitHelper.FeetToMm(wpParam.AsDouble()));

                Wall hostWall = d.Host as Wall;
                bool isExt = hostWall?.WallType != null && hostWall.WallType.Function == WallFunction.Exterior;
                string mark = d.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
                string typeName = d.Symbol != null ? $"{d.Symbol.FamilyName}: {d.Symbol.Name}" : d.Name;
                string low = (typeName + " " + mark).ToLowerInvariant();
                bool looksExit = isExt || low.Contains("exit") || low.Contains("fire") || low.Contains("stair") || low.Contains("مخرج");

                outDoors.Add(new MepDoorModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(d.Id),
                    HostWallId = hostWall != null ? RevitUnitHelper.GetIdValue(hostWall.Id) : -1L,
                    LevelElementId = matchedLvlId,
                    LevelName = matchedLvlName,
                    Mark = mark,
                    TypeName = typeName,
                    LocationMm = RevitUnitHelper.ToPt3DMm(wp),
                    WidthMm = widthMm,
                    IsExterior = isExt,
                    IsExitOrStairDoor = looksExit,
                    IsFromLink = isFromLink
                });
            }
        }

        private static void CollectColumns(
            Document doc, Transform xf, bool isFromLink,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepColumnModel> outCols)
        {
            var filter = new ElementMulticategoryFilter(new List<BuiltInCategory>
            {
                BuiltInCategory.OST_StructuralColumns,
                BuiltInCategory.OST_Columns
            });

            var cols = new FilteredElementCollector(doc).WherePasses(filter).WhereElementIsNotElementType().ToList();
            foreach (var col in cols)
            {
                BoundingBoxXYZ bb = col.get_BoundingBox(null);
                if (bb == null) continue;
                XYZ[] c =
                {
                    xf.OfPoint(new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z)),
                    xf.OfPoint(new XYZ(bb.Max.X, bb.Min.Y, bb.Min.Z)),
                    xf.OfPoint(new XYZ(bb.Max.X, bb.Max.Y, bb.Min.Z)),
                    xf.OfPoint(new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z)),
                    xf.OfPoint(new XYZ(bb.Min.X, bb.Min.Y, bb.Max.Z)),
                    xf.OfPoint(new XYZ(bb.Max.X, bb.Max.Y, bb.Max.Z))
                };
                double zMinMm = RevitUnitHelper.FeetToMm(c.Min(p0 => p0.Z));
                double zMaxMm = RevitUnitHelper.FeetToMm(c.Max(p0 => p0.Z));
                if (!TryMatchVerticalSpan(zMinMm, zMaxMm, targets, tolMm, out _, out _))
                    continue;

                double x1 = RevitUnitHelper.FeetToMm(c.Min(p0 => p0.X)), x2 = RevitUnitHelper.FeetToMm(c.Max(p0 => p0.X));
                double y1 = RevitUnitHelper.FeetToMm(c.Min(p0 => p0.Y)), y2 = RevitUnitHelper.FeetToMm(c.Max(p0 => p0.Y));
                if ((x2 - x1) < 80.0 || (y2 - y1) < 80.0 || (x2 - x1) > 4000.0 || (y2 - y1) > 4000.0) continue;

                var fp = new MepPolygon2D();
                fp.Points.Add(new MepPt2D(x1, y1)); fp.Points.Add(new MepPt2D(x2, y1));
                fp.Points.Add(new MepPt2D(x2, y2)); fp.Points.Add(new MepPt2D(x1, y2));

                outCols.Add(new MepColumnModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(col.Id),
                    TypeName = col.Name ?? "Column",
                    Footprint = fp,
                    BaseElevationMm = zMinMm,
                    TopElevationMm = zMaxMm,
                    IsFromLink = isFromLink
                });
            }
        }

        private static void CollectStairs(
            Document doc, Transform xf, bool isFromLink,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepStairModel> outStairs)
        {
            var stairs = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Stairs).WhereElementIsNotElementType().ToList();
            foreach (var st in stairs)
            {
                BoundingBoxXYZ bb = st.get_BoundingBox(null);
                if (bb == null) continue;
                XYZ pMin = xf.OfPoint(bb.Min), pMax = xf.OfPoint(bb.Max);
                double zMinMm = RevitUnitHelper.FeetToMm(Math.Min(pMin.Z, pMax.Z));
                double zMaxMm = RevitUnitHelper.FeetToMm(Math.Max(pMin.Z, pMax.Z));
                if (!TryMatchVerticalSpan(zMinMm, zMaxMm, targets, tolMm + 800.0, out _, out string matchedLvlName))
                    continue;

                double x1 = RevitUnitHelper.FeetToMm(Math.Min(pMin.X, pMax.X)), x2 = RevitUnitHelper.FeetToMm(Math.Max(pMin.X, pMax.X));
                double y1 = RevitUnitHelper.FeetToMm(Math.Min(pMin.Y, pMax.Y)), y2 = RevitUnitHelper.FeetToMm(Math.Max(pMin.Y, pMax.Y));

                var fp = new MepPolygon2D();
                fp.Points.Add(new MepPt2D(x1, y1)); fp.Points.Add(new MepPt2D(x2, y1));
                fp.Points.Add(new MepPt2D(x2, y2)); fp.Points.Add(new MepPt2D(x1, y2));

                outStairs.Add(new MepStairModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(st.Id),
                    LevelName = matchedLvlName,
                    Name = st.Name ?? "Stair",
                    CenterMm = new MepPt3D((x1 + x2) * 0.5, (y1 + y2) * 0.5, zMinMm),
                    Footprint = fp,
                    IsFromLink = isFromLink
                });
            }
        }

        private static void CollectCeilings(
            Document doc, Transform xf, bool isFromLink,
            List<(long LevelId, string Name, double ElevMm)> targets, double tolMm, List<MepCeilingModel> outCeilings)
        {
            var ceilings = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Ceilings).WhereElementIsNotElementType().ToList();
            foreach (var c in ceilings)
            {
                BoundingBoxXYZ bb = c.get_BoundingBox(null);
                if (bb == null) continue;
                XYZ pMin = xf.OfPoint(bb.Min), pMax = xf.OfPoint(bb.Max);
                double zBotMm = RevitUnitHelper.FeetToMm(Math.Min(pMin.Z, pMax.Z));

                bool fitsAny = targets.Any(t0 => zBotMm >= t0.ElevMm + 1800.0 && zBotMm <= t0.ElevMm + 8500.0 + tolMm);
                if (!fitsAny) continue;

                double x1 = RevitUnitHelper.FeetToMm(Math.Min(pMin.X, pMax.X)), x2 = RevitUnitHelper.FeetToMm(Math.Max(pMin.X, pMax.X));
                double y1 = RevitUnitHelper.FeetToMm(Math.Min(pMin.Y, pMax.Y)), y2 = RevitUnitHelper.FeetToMm(Math.Max(pMin.Y, pMax.Y));

                var fp = new MepPolygon2D();
                fp.Points.Add(new MepPt2D(x1, y1)); fp.Points.Add(new MepPt2D(x2, y1));
                fp.Points.Add(new MepPt2D(x2, y2)); fp.Points.Add(new MepPt2D(x1, y2));

                outCeilings.Add(new MepCeilingModel
                {
                    SourceElementId = RevitUnitHelper.GetIdValue(c.Id),
                    Footprint = fp,
                    BottomElevationMm = zBotMm,
                    IsFromLink = isFromLink
                });
            }
        }

        private static void EnrichRoomCeilingHeights(ArchScanResult res)
        {
            if (res.Ceilings.Count == 0) return;
            foreach (var rm in res.Rooms)
            {
                var ctr = rm.OuterBoundary.GetCentroid();
                double bestClear = -1.0;
                foreach (var ceil in res.Ceilings)
                {
                    if (!ceil.Footprint.ContainsPoint(ctr)) continue;
                    double clear = ceil.BottomElevationMm - rm.LevelElevationMm;
                    if (clear >= 2100.0 && clear <= 8000.0)
                    {
                        if (bestClear < 0.0 || clear < bestClear)
                            bestClear = clear;
                    }
                }
                if (bestClear > 0.0)
                {
                    rm.CeilingHeightMm = bestClear;
                    rm.CustomRoomHeightM = Math.Round(bestClear / 1000.0, 2);
                    rm.HasDetectedCeiling = true;
                }
            }
        }

        private static void EnrichCorridorWallsAndExitDoors(ArchScanResult res)
        {
            var corridorWallIds = new HashSet<long>();
            foreach (var rm in res.Rooms)
            {
                if (rm.Activity == RoomActivityKind.Corridor || rm.Activity == RoomActivityKind.Lobby)
                {
                    foreach (long wid in rm.BoundingWallIds) corridorWallIds.Add(wid);
                }
            }

            foreach (var w in res.Walls)
            {
                if (w.Role == WallRoleKind.InteriorPartition && corridorWallIds.Contains(w.SourceElementId))
                    w.Role = WallRoleKind.CorridorWall;
            }

            foreach (var d in res.Doors)
            {
                if (d.IsExitOrStairDoor) continue;
                var d2 = d.LocationMm.To2D();
                foreach (var st in res.Stairs)
                {
                    if (st.Footprint.ContainsPoint(d2) || st.Footprint.DistanceToEdgesMm(d2) <= 2200.0)
                    {
                        d.IsExitOrStairDoor = true;
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// استخراج مناطق الخروج (Protected Stairs / Exit Discharge) وواجهات الهروب الخارجية تلقائياً لمخطط السلامة المعمارية
        /// </summary>
        private static void BuildExitZonesAndEscapeFacades(ArchScanResult res)
        {
            // 1. مناطق السلالم المحمية (Protected Exit Enclosures)
            foreach (var st in res.Stairs)
            {
                res.ExitZones.Add(new MepExitZoneModel
                {
                    ZoneName = $"Exit Stair Zone — {st.Name}",
                    LevelName = st.LevelName,
                    Kind = ExitZoneKind.ProtectedStairEnclosure,
                    ZoneBoundary = st.Footprint
                });
            }

            // 2. مناطق الخروج وواجهات الهروب عند كل باب خارجي (Exterior Exit / Escape Facade)
            var buildingCtr = res.Rooms.Count > 0
                ? new MepPt2D(res.Rooms.Average(r0 => r0.OuterBoundary.GetCentroid().X), res.Rooms.Average(r0 => r0.OuterBoundary.GetCentroid().Y))
                : new MepPt2D(0, 0);

            foreach (var d in res.Doors.Where(d0 => d0.IsExterior || d0.IsExitOrStairDoor))
            {
                if (!d.IsExterior) continue;

                double dx = d.LocationMm.X - buildingCtr.X;
                double dy = d.LocationMm.Y - buildingCtr.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                var outDir = len > 1e-3 ? new MepPt2D(dx / len, dy / len) : new MepPt2D(1, 0);
                var perp = new MepPt2D(-outDir.Y, outDir.X);

                double halfW = Math.Max(1200.0, d.WidthMm * 1.1);
                double depth = 2400.0;
                var p0 = d.LocationMm.To2D();

                var zonePoly = new MepPolygon2D();
                zonePoly.Points.Add(new MepPt2D(p0.X - perp.X * halfW, p0.Y - perp.Y * halfW));
                zonePoly.Points.Add(new MepPt2D(p0.X + perp.X * halfW, p0.Y + perp.Y * halfW));
                zonePoly.Points.Add(new MepPt2D(p0.X + perp.X * halfW + outDir.X * depth, p0.Y + perp.Y * halfW + outDir.Y * depth));
                zonePoly.Points.Add(new MepPt2D(p0.X - perp.X * halfW + outDir.X * depth, p0.Y - perp.Y * halfW + outDir.Y * depth));

                res.ExitZones.Add(new MepExitZoneModel
                {
                    ZoneName = $"Exit Discharge / Escape Facade ({(string.IsNullOrEmpty(d.Mark) ? "Exit" : d.Mark)})",
                    LevelName = d.LevelName,
                    Kind = ExitZoneKind.ExteriorEscapeFacade,
                    ZoneBoundary = zonePoly,
                    EscapeDirectionUnit = outDir,
                    ClearExitWidthMm = d.WidthMm
                });
            }
        }
    }
}
