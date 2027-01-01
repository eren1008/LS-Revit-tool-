using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;
using Autodesk.Revit.DB.Structure;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class LifeSafetyOptions
    {
        public bool IsSprinklered { get; set; } = true;
        public bool PlaceStandingPerson { get; set; } = true;
        public bool GenerateExitZonesAndFacades { get; set; } = true;
        public bool ApplyFireWallColors { get; set; } = true;
        public double RemotePointWallOffsetMm { get; set; } = 300.0;
    }

    public class FloorLifeSafetySummary
    {
        public string LevelName { get; set; } = "";
        public string MostRemoteRoomName { get; set; } = "";
        public int TotalOccupants { get; set; }
        public double RequiredExitWidthMm { get; set; }
        public double ProvidedExitWidthMm { get; set; }
        public double TravelDistanceM { get; set; }
        public double MaxAllowedTravelM { get; set; }
        public double CommonPathM { get; set; }
        public double MaxAllowedCommonPathM { get; set; }
        public bool ExitSeparationPass { get; set; }
        public double ExitSeparationActualM { get; set; }
        public double ExitSeparationReqM { get; set; }
        public bool UsedNativePathOfTravel { get; set; }

        public bool TravelPass => TravelDistanceM <= MaxAllowedTravelM;
        public bool CommonPathPass => CommonPathM <= MaxAllowedCommonPathM;
    }

    public class LifeSafetyReport
    {
        public int LevelsProcessed { get; set; }
        public int StandingPersonsPlaced { get; set; }
        public int PathsOfTravelCreated { get; set; }
        public int ExitZonesHatched { get; set; }
        public int EscapeFacadesDrawn { get; set; }
        public string RunTag { get; set; } = "";
        public int FireWallsColored { get; set; }
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<FloorLifeSafetySummary> FloorSummaries { get; } = new List<FloorLifeSafetySummary>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            var lines = new List<string>
            {
                $"Levels Processed: {LevelsProcessed}",
                $"• Standing Person (Most Remote Point): {StandingPersonsPlaced}",
                $"• PathOfTravel Routes: {PathsOfTravelCreated}",
                $"• Exit Zones Hatched: {ExitZonesHatched}  |  Escape Facades: {EscapeFacadesDrawn}",
                $"• Fire-Rated Walls Highlighted: {FireWallsColored}",
                ""
            };
            foreach (var fs in FloorSummaries)
            {
                lines.Add(
                    $"[{fs.LevelName}] Occupants={fs.TotalOccupants} | Remote Room: {fs.MostRemoteRoomName}\n" +
                    $"   TD = {fs.TravelDistanceM:0.1} m / {fs.MaxAllowedTravelM:0} m ({(fs.TravelPass ? "PASS ✅" : "FAIL ❌")})  |  " +
                    $"CP = {fs.CommonPathM:0.1} m / {fs.MaxAllowedCommonPathM:0} m ({(fs.CommonPathPass ? "PASS ✅" : "FAIL ❌")})");
            }
            if (CreatedSheets.Count > 0)
                lines.Add("\nDedicated Sheets:\n  - " + string.Join("\n  - ", CreatedSheets));
            if (Notes.Count > 0)
                lines.Add("\nNotes:\n- " + string.Join("\n- ", Notes.Take(5)));
            return string.Join("\n", lines);
        }
    }

    /// <summary>
    /// محرك السلامة المعمارية الشامل (Phase 4 — SBC 201 / NFPA 101):
    /// 1) يحدد أبعد نقطة في أبعد غرفة (300mm من الجدران) ويضع فيها فاميلي الشخص الواقف (Standing Person)
    /// 2) يستخدم PathOfTravel.Create الأصلي في Revit لحساب ورسم Travel Distance و Common Path تلقائياً حول الجدران والأعمدة
    /// 3) يولّد مناطق الخروج (Protected Stairs & Exit Discharge Zones) وواجهات الهروب (Escape Facades) بـ FilledRegion وأسهم خروج
    /// 4) يلوّن جدران الحريق (2-HR أحمر / 1-HR برتقالي) ويكتب جدول الامتثال الكامل (Occupant Load + عرض المخارج + تباعد المخارج)
    /// </summary>
    public static class AutoLifeSafetyEngine
    {
        public static LifeSafetyReport GenerateFullLifeSafetyPlan(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            LifeSafetyOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new LifeSafetyReport { RunTag = runSession != null ? runSession.RunTag : "LS-DIRECT" };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            EngineeringCodeCore.GetLifeSafetyLimitsM(opts.IsSprinklered, out double maxTdM, out double maxCpM, out double maxDeM);

            FamilySymbol personSym = ResolvePersonSymbol(doc, profile.StandingPersonFamily);
            FilledRegionType regionType = ResolveFilledRegionType(doc, profile.ExitZoneFilledRegionType);
            TextNoteType textType = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().FirstOrDefault();

            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int lsFlIdx = 0;

            foreach (var fp in orderedFloors)
            {
                lsFlIdx++;
                MepStatusStrip.ReportRange($"Life Safety: Floor {fp.LevelName} ({lsFlIdx}/{orderedFloors.Count})...", lsFlIdx - 1, orderedFloors.Count, 18, 90);
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, ResolveFloorPlanView(doc, fp)) : ResolveFloorPlanView(doc, fp);
                if (lvl == null || floorView == null)
                {
                    report.Notes.Add($"No Floor Plan View found for level {fp.LevelName}.");
                    continue;
                }
                report.LevelsProcessed++;

                double floorZMm = fp.ElevationM * 1000.0;
                double floorZFt = RevitUnitHelper.MmToFeet(floorZMm);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                var levelStairs = scan.Stairs.Where(s0 => string.Equals(s0.LevelName, fp.LevelName, StringComparison.OrdinalIgnoreCase)).ToList();
                var levelExitZones = scan.ExitZones.Where(z0 => string.Equals(z0.LevelName, fp.LevelName, StringComparison.OrdinalIgnoreCase)).ToList();

                // جمع نقاط المخارج المتاحة (أبواب المخارج الخارجية + أبواب السلالم + مراكز السلالم)
                var exitDoors = levelDoors.Where(d0 => d0.IsExitOrStairDoor || d0.IsExterior).ToList();
                var exitPtsMm = new List<MepPt2D>();
                foreach (var ed in exitDoors) exitPtsMm.Add(ed.LocationMm.To2D());
                foreach (var st in levelStairs)
                {
                    if (!exitPtsMm.Any(p0 => p0.DistanceTo(st.CenterMm.To2D()) < 2000.0))
                        exitPtsMm.Add(st.CenterMm.To2D());
                }

                // 1) إيجاد أبعد غرفة وأبعد نقطة فيها (300mm من الجدران)
                var occupiedRooms = levelRooms.Where(r0 =>
                    r0.Activity != RoomActivityKind.StairEnclosure &&
                    r0.Activity != RoomActivityKind.Toilet).ToList();
                if (occupiedRooms.Count == 0) occupiedRooms = levelRooms;

                MepRoomModel remoteRoom = null;
                MepPt2D remotePtMm = new MepPt2D(0, 0);
                double maxRawDistMm = -1.0;

                if (occupiedRooms.Count > 0 && exitPtsMm.Count > 0)
                {
                    foreach (var rm in occupiedRooms)
                    {
                        MepPt2D cand = EngineeringCodeCore.FindMostRemotePointInRoom(rm, exitPtsMm, opts.RemotePointWallOffsetMm);
                        double dToNearestExit = exitPtsMm.Min(e0 => e0.DistanceTo(cand));
                        if (dToNearestExit > maxRawDistMm)
                        {
                            maxRawDistMm = dToNearestExit;
                            remoteRoom = rm;
                            remotePtMm = cand;
                        }
                    }
                }

                // وضع فاميلي الشخص الواقف (Standing Person) القياسية المدمجة في أبعد نقطة (300mm من الجدران)
                if (opts.PlaceStandingPerson && remoteRoom != null)
                {
                    XYZ personPt = new XYZ(RevitUnitHelper.MmToFeet(remotePtMm.X), RevitUnitHelper.MmToFeet(remotePtMm.Y), floorZFt);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.StandingPerson, profile.StandingPersonFamily,
                        personPt, lvl, 0.0, $"LS-PERSON-{fp.LevelName}",
                        $"Most Remote Point (300mm offset) — {remoteRoom.RoomName}", report.RunTag) != null)
                    {
                        report.StandingPersonsPlaced++;
                    }
                    else
                    {
                        DrawPersonMarkerOnPlan(doc, floorView, personPt);
                        report.StandingPersonsPlaced++;
                    }
                }

                // 2) حساب ورسم Travel Distance و Common Path باستخدام PathOfTravel.Create الأصلي في Revit
                double tdM = 0.0, cpM = 0.0;
                bool usedNativePot = false;

                if (remoteRoom != null && exitPtsMm.Count > 0)
                {
                    var sortedExits = exitPtsMm.OrderBy(e0 => e0.DistanceTo(remotePtMm)).ToList();
                    XYZ startXyz = new XYZ(RevitUnitHelper.MmToFeet(remotePtMm.X), RevitUnitHelper.MmToFeet(remotePtMm.Y), floorZFt);
                    XYZ exit1Xyz = new XYZ(RevitUnitHelper.MmToFeet(sortedExits[0].X), RevitUnitHelper.MmToFeet(sortedExits[0].Y), floorZFt);

                    PathOfTravel pot1 = TryCreatePathOfTravel(floorView, startXyz, exit1Xyz);
                    if (pot1 != null)
                    {
                        usedNativePot = true;
                        report.PathsOfTravelCreated++;
                        var curves1 = pot1.GetCurves();
                        tdM = ComputeCurvesLengthM(curves1);

                        // تلوين مسار Travel Distance بالأحمر الواضح
                        var tdOgs = new OverrideGraphicSettings();
                        tdOgs.SetProjectionLineColor(new Color(220, 35, 35));
                        tdOgs.SetProjectionLineWeight(6);
                        floorView.SetElementOverrides(pot1.Id, tdOgs);

                        // حساب Common Path عبر مقارنة المسار للمخرج الأول مع المسار لثاني أقرب مخرج
                        if (sortedExits.Count >= 2)
                        {
                            XYZ exit2Xyz = new XYZ(RevitUnitHelper.MmToFeet(sortedExits[1].X), RevitUnitHelper.MmToFeet(sortedExits[1].Y), floorZFt);
                            PathOfTravel pot2 = TryCreatePathOfTravel(floorView, startXyz, exit2Xyz);
                            if (pot2 != null)
                            {
                                var curves2 = pot2.GetCurves();
                                cpM = ComputeAndHighlightCommonPathM(doc, floorView, curves1, curves2, floorZFt);
                                // نحتفظ فقط بالمسار الرئيسي ونحذف المسار الثاني المؤقت بعد استخراج Common Path منه
                                doc.Delete(pot2.Id);
                            }
                            else
                            {
                                cpM = Math.Min(tdM, EstimateRoomInternalCommonPathM(remoteRoom, remotePtMm));
                            }
                        }
                        else
                        {
                            cpM = tdM; // مخرج واحد فقط = كامل المسار مسار مشترك
                        }

                        // كتابة TD و CP مباشرةً على بارامتر Comments للـ PathOfTravel وعلى المخطط
                        Parameter pc = pot1.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                        if (pc != null && !pc.IsReadOnly)
                            pc.Set($"TD={tdM:0.1}m ({(tdM <= maxTdM ? "PASS" : "FAIL")}) | CP={cpM:0.1}m ({(cpM <= maxCpM ? "PASS" : "FAIL")})");

                        if (textType != null)
                        {
                            XYZ midLabelPt = GetMidPointOfCurves(curves1, startXyz);
                            PlaceLabelNote(doc, floorView, midLabelPt, textType,
                                $"TRAVEL DISTANCE = {tdM:0.1} m (Max {maxTdM:0}m — {(tdM <= maxTdM ? "PASS" : "FAIL")})\n" +
                                $"COMMON PATH = {cpM:0.1} m (Max {maxCpM:0}m — {(cpM <= maxCpM ? "PASS" : "FAIL")})");
                        }
                    }
                    else
                    {
                        // بديل هندسي متعامد لو كانت إعدادات Route Analysis مغلقة أو الباب في Link غير مفتوح
                        tdM = (Math.Abs(sortedExits[0].X - remotePtMm.X) + Math.Abs(sortedExits[0].Y - remotePtMm.Y)) / 1000.0;
                        cpM = sortedExits.Count >= 2 ? Math.Min(tdM, EstimateRoomInternalCommonPathM(remoteRoom, remotePtMm)) : tdM;
                        DrawFallbackOrthogonalPath(doc, floorView, startXyz, exit1Xyz, floorZFt);
                        report.Notes.Add($"Level {fp.LevelName}: Used orthogonal fallback path because PathOfTravel could not find a clear door opening in the linked model.");
                    }
                }

                // 3) رسم مناطق الخروج (Exit Zones) وواجهات الهروب (Escape Facades) بـ FilledRegion + أسهم خروج
                if (opts.GenerateExitZonesAndFacades)
                {
                    foreach (var ez in levelExitZones)
                    {
                        if (ez.ZoneBoundary == null || !ez.ZoneBoundary.IsValid) continue;
                        if (regionType != null && TryCreateExitZoneFilledRegion(doc, floorView, regionType, ez, floorZFt))
                        {
                            if (ez.Kind == ExitZoneKind.ExteriorEscapeFacade || ez.Kind == ExitZoneKind.ExitDischargeZone)
                                report.EscapeFacadesDrawn++;
                            else
                                report.ExitZonesHatched++;
                        }

                        // رسم أسهم واجهة الهروب وكتابة التسمية
                        var ctr = ez.ZoneBoundary.GetCentroid();
                        if (ez.Kind == ExitZoneKind.ExteriorEscapeFacade)
                        {
                            double ang = Math.Atan2(ez.EscapeDirectionUnit.Y, ez.EscapeDirectionUnit.X);
                            DrawThickFacadeArrow(doc, floorView, ctr, ang, floorZMm, 1800.0);
                        }
                        if (textType != null)
                        {
                            PlaceLabelNote(doc, floorView, new XYZ(RevitUnitHelper.MmToFeet(ctr.X), RevitUnitHelper.MmToFeet(ctr.Y), floorZFt),
                                textType, ez.ZoneName);
                        }
                    }
                }

                // 4) تلوين الجدران المقاومة للحريق (2-HR أحمر / 1-HR برتقالي) على المسقط
                if (opts.ApplyFireWallColors)
                {
                    var ogs2Hr = new OverrideGraphicSettings();
                    ogs2Hr.SetProjectionLineColor(new Color(220, 20, 20));
                    ogs2Hr.SetCutLineColor(new Color(220, 20, 20));
                    ogs2Hr.SetCutLineWeight(7);

                    var ogs1Hr = new OverrideGraphicSettings();
                    ogs1Hr.SetProjectionLineColor(new Color(245, 130, 20));
                    ogs1Hr.SetCutLineColor(new Color(245, 130, 20));
                    ogs1Hr.SetCutLineWeight(5);

                    foreach (var fw in levelWalls.Where(w0 => w0.IsFireRated))
                    {
                        if (!fw.IsFromLink)
                        {
                            try
                            {
                                floorView.SetElementOverrides(RevitUnitHelper.MakeId(fw.SourceElementId), fw.FireRatingHours >= 2.0 ? ogs2Hr : ogs1Hr);
                                report.FireWallsColored++;
                            }
                            catch { }
                        }
                        else
                        {
                            // للجدران داخل RevitLink نرسم خط تمييز ملوّن فوق محور الجدار على المسقط
                            try
                            {
                                XYZ w1 = new XYZ(RevitUnitHelper.MmToFeet(fw.StartMm.X), RevitUnitHelper.MmToFeet(fw.StartMm.Y), floorZFt);
                                XYZ w2 = new XYZ(RevitUnitHelper.MmToFeet(fw.EndMm.X), RevitUnitHelper.MmToFeet(fw.EndMm.Y), floorZFt);
                                if (w1.DistanceTo(w2) > 0.2)
                                {
                                    DetailCurve dc = doc.Create.NewDetailCurve(floorView, Line.CreateBound(w1, w2));
                                    if (dc != null)
                                    {
                                        floorView.SetElementOverrides(dc.Id, fw.FireRatingHours >= 2.0 ? ogs2Hr : ogs1Hr);
                                        report.FireWallsColored++;
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }

                // 5) حساب حمل الإشغال + عرض المخارج + تباعد المخارج (1/3 أو 1/2 القطر) ووضع جدول الامتثال على المسقط
                int totalOcc = levelRooms.Sum(r0 => r0.OccupantLoadCount);
                double reqExitWMm = EngineeringCodeCore.ComputeRequiredExitWidthMm(totalOcc, opts.IsSprinklered);
                double provExitWMm = exitDoors.Sum(d0 => d0.WidthMm);
                bool sepPass = EngineeringCodeCore.CheckExitSeparationRule(levelRooms, exitPtsMm, opts.IsSprinklered,
                    out double diagM, out double reqSepM, out double actSepM);

                var floorSum = new FloorLifeSafetySummary
                {
                    LevelName = fp.LevelName,
                    MostRemoteRoomName = remoteRoom != null ? remoteRoom.RoomName : "N/A",
                    TotalOccupants = totalOcc,
                    RequiredExitWidthMm = reqExitWMm,
                    ProvidedExitWidthMm = provExitWMm,
                    TravelDistanceM = tdM,
                    MaxAllowedTravelM = maxTdM,
                    CommonPathM = cpM,
                    MaxAllowedCommonPathM = maxCpM,
                    ExitSeparationPass = sepPass,
                    ExitSeparationActualM = actSepM,
                    ExitSeparationReqM = reqSepM,
                    UsedNativePathOfTravel = usedNativePot
                };
                report.FloorSummaries.Add(floorSum);
                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");

                if (textType != null && levelRooms.Count > 0)
                {
                    double maxXMm = levelRooms.Max(r0 => { r0.OuterBoundary.GetBounds(out _, out _, out double x2, out _); return x2; });
                    double maxYMm = levelRooms.Max(r0 => { r0.OuterBoundary.GetBounds(out _, out _, out _, out double y2); return y2; });
                    XYZ tblPt = new XYZ(RevitUnitHelper.MmToFeet(maxXMm + 1800.0), RevitUnitHelper.MmToFeet(maxYMm), floorZFt);

                    string tblTxt =
                        $"LIFE SAFETY COMPLIANCE SUMMARY — {fp.LevelName} (SBC 201 / NFPA 101)\n" +
                        $"Protection: {(opts.IsSprinklered ? "SPRINKLERED" : "NON-SPRINKLERED")}\n" +
                        $"Occupant Load: {totalOcc} Persons  |  Exit Width: {provExitWMm:0} mm / Req {reqExitWMm:0} mm ({(provExitWMm >= reqExitWMm ? "PASS" : "CHECK")})\n" +
                        $"Most Remote Room: {floorSum.MostRemoteRoomName}\n" +
                        $"Travel Distance (TD): {tdM:0.1} m / Max {maxTdM:0} m ({(floorSum.TravelPass ? "PASS" : "FAIL")})\n" +
                        $"Common Path (CP): {cpM:0.1} m / Max {maxCpM:0} m ({(floorSum.CommonPathPass ? "PASS" : "FAIL")})\n" +
                        $"Exit Separation ({(opts.IsSprinklered ? "1/3" : "1/2")} Diag {diagM:0.1}m): {actSepM:0.1} m / Req {reqSepM:0.1} m ({(sepPass ? "PASS" : "CHECK")})\n" +
                        $"Exit Zones: {levelExitZones.Count}  |  Fire-Rated Walls: {levelWalls.Count(w0 => w0.IsFireRated)} (Red=2HR, Orange=1HR)";
                    PlaceLabelNote(doc, floorView, tblPt, textType, tblTxt);
                }
            }

            return report;
        }

        private static PathOfTravel TryCreatePathOfTravel(ViewPlan view, XYZ startPt, XYZ endPt)
        {
            try
            {
                return PathOfTravel.Create(view, startPt, endPt);
            }
            catch
            {
                return null;
            }
        }

        private static double ComputeCurvesLengthM(IList<Curve> curves)
        {
            if (curves == null || curves.Count == 0) return 0.0;
            double ft = 0.0;
            foreach (var c in curves) ft += c.Length;
            return RevitUnitHelper.FeetToMeters(ft);
        }

        private static double ComputeAndHighlightCommonPathM(
            Document doc, ViewPlan view, IList<Curve> path1, IList<Curve> path2, double zFt)
        {
            var pts1 = SampleCurveChain(path1);
            var pts2 = SampleCurveChain(path2);
            if (pts1.Count < 2 || pts2.Count < 2) return 0.0;

            double divergeTolFt = RevitUnitHelper.MmToFeet(1200.0);
            var cpPts = new List<XYZ> { pts1[0] };
            double cpFt = 0.0;

            for (int i = 1; i < pts1.Count; i++)
            {
                XYZ cur = pts1[i];
                double minDistToP2 = pts2.Min(p0 => p0.DistanceTo(cur));
                if (minDistToP2 <= divergeTolFt)
                {
                    cpFt += pts1[i - 1].DistanceTo(cur);
                    cpPts.Add(cur);
                }
                else
                {
                    break;
                }
            }

            // إبراز الجزء المشترك (Common Path) بلون برتقالي/أصفر سميك فوق المسار
            if (cpPts.Count >= 2)
            {
                try
                {
                    var cpOgs = new OverrideGraphicSettings();
                    cpOgs.SetProjectionLineColor(new Color(255, 165, 0));
                    cpOgs.SetProjectionLineWeight(8);
                    for (int k = 0; k < cpPts.Count - 1; k++)
                    {
                        XYZ a = new XYZ(cpPts[k].X, cpPts[k].Y, zFt);
                        XYZ b = new XYZ(cpPts[k + 1].X, cpPts[k + 1].Y, zFt);
                        if (a.DistanceTo(b) < 0.1) continue;
                        DetailCurve dc = doc.Create.NewDetailCurve(view, Line.CreateBound(a, b));
                        if (dc != null) view.SetElementOverrides(dc.Id, cpOgs);
                    }
                }
                catch { }
            }

            return RevitUnitHelper.FeetToMeters(cpFt);
        }

        private static List<XYZ> SampleCurveChain(IList<Curve> curves)
        {
            var pts = new List<XYZ>();
            if (curves == null) return pts;
            foreach (var c in curves)
            {
                IList<XYZ> t = c.Tessellate();
                foreach (var p in t)
                {
                    if (pts.Count == 0 || pts[pts.Count - 1].DistanceTo(p) > 0.05)
                        pts.Add(p);
                }
            }
            return pts;
        }

        private static double EstimateRoomInternalCommonPathM(MepRoomModel rm, MepPt2D remotePtMm)
        {
            if (rm == null || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) return 6.0;
            rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
            return Math.Max(3.0, Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1)) * 0.75 / 1000.0);
        }

        private static XYZ GetMidPointOfCurves(IList<Curve> curves, XYZ fallback)
        {
            if (curves == null || curves.Count == 0) return fallback;
            var midCurve = curves[curves.Count / 2];
            return midCurve.Evaluate(0.5, true);
        }

        private static bool TryCreateExitZoneFilledRegion(
            Document doc, ViewPlan view, FilledRegionType regionType, MepExitZoneModel ez, double zFt)
        {
            try
            {
                var pts = ez.ZoneBoundary.Points;
                if (pts == null || pts.Count < 3) return false;
                var loop = new CurveLoop();
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[i];
                    var b = pts[(i + 1) % pts.Count];
                    XYZ pa = new XYZ(RevitUnitHelper.MmToFeet(a.X), RevitUnitHelper.MmToFeet(a.Y), zFt);
                    XYZ pb = new XYZ(RevitUnitHelper.MmToFeet(b.X), RevitUnitHelper.MmToFeet(b.Y), zFt);
                    if (pa.DistanceTo(pb) < 0.05) continue;
                    loop.Append(Line.CreateBound(pa, pb));
                }

                FilledRegion fr = FilledRegion.Create(doc, regionType.Id, view.Id, new List<CurveLoop> { loop });
                if (fr != null)
                {
                    var ogs = new OverrideGraphicSettings();
                    Color col = ez.Kind == ExitZoneKind.ExteriorEscapeFacade
                        ? new Color(0, 180, 90)
                        : new Color(220, 80, 40);
                    ogs.SetProjectionLineColor(col);
                    ogs.SetSurfaceTransparency(60);
                    view.SetElementOverrides(fr.Id, ogs);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void DrawThickFacadeArrow(Document doc, ViewPlan view, MepPt2D centerMm, double ang, double zMm, double lenMm)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(0, 175, 80));
                ogs.SetProjectionLineWeight(7);

                double zFt = RevitUnitHelper.MmToFeet(zMm);
                double ux = Math.Cos(ang), uy = Math.Sin(ang);
                double px = -uy, py = ux;
                double half = lenMm * 0.5, head = lenMm * 0.35;

                XYZ p0 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X - ux * half), RevitUnitHelper.MmToFeet(centerMm.Y - uy * half), zFt);
                XYZ pTip = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * half), RevitUnitHelper.MmToFeet(centerMm.Y + uy * half), zFt);
                XYZ w1 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) + px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) + py * head * 0.55), zFt);
                XYZ w2 = new XYZ(RevitUnitHelper.MmToFeet(centerMm.X + ux * (half - head) - px * head * 0.55), RevitUnitHelper.MmToFeet(centerMm.Y + uy * (half - head) - py * head * 0.55), zFt);

                foreach (var ln in new[] { Line.CreateBound(p0, pTip), Line.CreateBound(pTip, w1), Line.CreateBound(pTip, w2) })
                {
                    DetailCurve dc = doc.Create.NewDetailCurve(view, ln);
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        private static void DrawPersonMarkerOnPlan(Document doc, ViewPlan view, XYZ centerPt)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(30, 144, 255));
                ogs.SetProjectionLineWeight(6);
                double r = RevitUnitHelper.MmToFeet(280.0);
                Arc circle = Arc.Create(centerPt, r, 0.0, 2.0 * Math.PI, XYZ.BasisX, XYZ.BasisY);
                DetailCurve dc = doc.Create.NewDetailCurve(view, circle);
                if (dc != null) view.SetElementOverrides(dc.Id, ogs);
            }
            catch { }
        }

        private static void DrawFallbackOrthogonalPath(Document doc, ViewPlan view, XYZ startPt, XYZ endPt, double zFt)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(220, 35, 35));
                ogs.SetProjectionLineWeight(6);
                XYZ corner = new XYZ(endPt.X, startPt.Y, zFt);
                if (startPt.DistanceTo(corner) > 0.1)
                {
                    DetailCurve d1 = doc.Create.NewDetailCurve(view, Line.CreateBound(startPt, corner));
                    if (d1 != null) view.SetElementOverrides(d1.Id, ogs);
                }
                if (corner.DistanceTo(endPt) > 0.1)
                {
                    DetailCurve d2 = doc.Create.NewDetailCurve(view, Line.CreateBound(corner, endPt));
                    if (d2 != null) view.SetElementOverrides(d2.Id, ogs);
                }
            }
            catch { }
        }

        private static void PlaceLabelNote(Document doc, ViewPlan view, XYZ pt, TextNoteType type, string text)
        {
            try
            {
                TextNote.Create(doc, view.Id, pt, text, type.Id);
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

        private static FamilySymbol ResolvePersonSymbol(Document doc, string mappedName)
        {
            var cats = new List<BuiltInCategory> { BuiltInCategory.OST_Entourage, BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_DetailComponents };
            var syms = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(cats))
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .ToList();
            if (syms.Count == 0) return null;

            FamilySymbol chosen = null;
            if (!string.IsNullOrWhiteSpace(mappedName))
                chosen = syms.FirstOrDefault(fs => string.Equals($"{fs.FamilyName} : {fs.Name}", mappedName, StringComparison.OrdinalIgnoreCase));
            if (chosen == null)
                chosen = syms.FirstOrDefault(fs =>
                    fs.FamilyName.IndexOf("person", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fs.FamilyName.IndexOf("rpc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fs.FamilyName.IndexOf("man", StringComparison.OrdinalIgnoreCase) >= 0);
            return chosen;
        }

        private static FilledRegionType ResolveFilledRegionType(Document doc, string mappedName)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
            if (!string.IsNullOrWhiteSpace(mappedName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, mappedName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.Name.IndexOf("solid", StringComparison.OrdinalIgnoreCase) >= 0) ?? all.FirstOrDefault();
        }
    }
}
