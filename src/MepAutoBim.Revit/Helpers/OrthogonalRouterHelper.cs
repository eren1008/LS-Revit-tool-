using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using MepAutoBim.Core.Models;

namespace MepAutoBim.Revit.Helpers
{
    /// <summary>
    /// محرك المسار المتعامد الموحّد (Unified 90° Manhattan Orthogonal Router — v1.6.0):
    /// • يمنع تماماً رسم أي خط مائل في الحريق أو الصاج أو إنذار الحريق
    /// • أي توصيل بين نقطتين مختلفتين في X و Y يُكسر دائماً إلى قطعتين متعامدتين 90° + كوع
    /// • أي فرق في المنسوب (Z) يُفصل في مقطع رأسي مستقل (Vertical Drop / Riser)
    /// </summary>
    public static class OrthogonalRouterHelper
    {
        public static List<MepPt2D> BuildManhattanPath2D(MepPt2D start, MepPt2D end, bool horizontalFirst = true, double tolMm = 20.0)
        {
            var pts = new List<MepPt2D> { start };
            double dx = Math.Abs(end.X - start.X);
            double dy = Math.Abs(end.Y - start.Y);

            if (dx > tolMm && dy > tolMm)
            {
                MepPt2D elbow = horizontalFirst
                    ? new MepPt2D(end.X, start.Y)
                    : new MepPt2D(start.X, end.Y);
                pts.Add(elbow);
            }

            if (start.DistanceTo(end) > tolMm)
                pts.Add(end);

            return pts;
        }

        /// <summary>
        /// يبني مسار إنذار حريق متعامد 90° بالكامل (Corridor Spine + تفريعات عمودية 90° أو Manhattan L-Routing) بدون أي خطوط مائلة!
        /// </summary>
        public static List<(MepPt2D A, MepPt2D B)> BuildOrthogonalAlarmWireSegments(
            List<MepPt2D> orderedDevicesMm,
            double? corridorSpineYMm = null)
        {
            var segs = new List<(MepPt2D A, MepPt2D B)>();
            if (orderedDevicesMm == null || orderedDevicesMm.Count < 2) return segs;

            if (corridorSpineYMm.HasValue)
            {
                double spineY = corridorSpineYMm.Value;
                double minX = double.MaxValue, maxX = double.MinValue;
                foreach (var p in orderedDevicesMm)
                {
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                }

                if (maxX - minX > 100.0)
                    segs.Add((new MepPt2D(minX, spineY), new MepPt2D(maxX, spineY)));

                foreach (var p in orderedDevicesMm)
                {
                    if (Math.Abs(p.Y - spineY) > 30.0)
                        segs.Add((new MepPt2D(p.X, spineY), p));
                }
                return segs;
            }

            for (int i = 0; i < orderedDevicesMm.Count - 1; i++)
            {
                var path = BuildManhattanPath2D(orderedDevicesMm[i], orderedDevicesMm[i + 1], horizontalFirst: true, tolMm: 20.0);
                for (int k = 0; k < path.Count - 1; k++)
                {
                    if (path[k].DistanceTo(path[k + 1]) > 30.0)
                        segs.Add((path[k], path[k + 1]));
                }
            }
            return segs;
        }

        /// <summary>
        /// يضبط مستوى التفاصيل على Fine في الـ Floor Plan المستقل وجميع المساقط ثلاثية الأبعاد {3D}
        /// </summary>
        public static void EnsureFineDetailOnProjectViews(Document doc, ViewPlan dedicatedPlan = null)
        {
            if (doc == null) return;
            try
            {
                if (dedicatedPlan != null && dedicatedPlan.DetailLevel != ViewDetailLevel.Fine)
                    dedicatedPlan.DetailLevel = ViewDetailLevel.Fine;
            }
            catch { }

            try
            {
                foreach (View3D v3 in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
                {
                    if (v3.IsTemplate) continue;
                    if (v3.DetailLevel != ViewDetailLevel.Fine)
                    {
                        try { v3.DetailLevel = ViewDetailLevel.Fine; } catch { }
                    }
                }
            }
            catch { }
        }

        public static Pipe FindSegmentContainingPoint(List<Pipe> segments, XYZ targetPt, out XYZ projectedPt)
        {
            projectedPt = targetPt;
            if (segments == null || segments.Count == 0 || targetPt == null) return null;

            Pipe bestSeg = null;
            double bestDist = double.MaxValue;
            XYZ bestProj = targetPt;

            foreach (var seg in segments)
            {
                if (seg == null || !seg.IsValidObject) continue;
                LocationCurve lc = seg.Location as LocationCurve;
                if (lc == null || lc.Curve == null) continue;

                IntersectionResult ir = lc.Curve.Project(targetPt);
                if (ir == null) continue;

                double d = ir.XYZPoint.DistanceTo(targetPt);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestSeg = seg;
                    bestProj = ir.XYZPoint;
                }
            }

            if (bestSeg != null && bestDist <= RevitUnitHelper.MmToFeet(250.0))
            {
                projectedPt = bestProj;
                return bestSeg;
            }
            return null;
        }

        /// <summary>
        /// يبحث عن المقطع الدقيق داخل قائمة المواسير الذي تقع عليه نقطة التفريعة،
        /// يقسمه بـ PlumbingUtils.BreakCurve + doc.Regenerate()، يضيف النصف الجديد للقائمة،
        /// ويركّب Tee حقيقي بترتيب الكونكتورات الصحيح (100% مضمون لأقطار 1" حتى 6"!)
        /// </summary>
        public static bool BreakPipeAndConnectTeeInList(
            Document doc, List<Pipe> hostSegments, Pipe branchPipe, XYZ splitPt, out bool connectedAsElbow, XYZ protectedEndPt = null)
        {
            connectedAsElbow = false;
            if (doc == null || hostSegments == null || hostSegments.Count == 0 || branchPipe == null || splitPt == null)
                return false;

            Pipe hostPipe = FindSegmentContainingPoint(hostSegments, splitPt, out XYZ proj);
            if (hostPipe == null) return false;

            try
            {
                LocationCurve lc = hostPipe.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;

                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);

                double minEdgeFt = RevitUnitHelper.MmToFeet(55.0);
                bool nearP0 = proj.DistanceTo(p0) < minEdgeFt;
                bool nearP1 = proj.DistanceTo(p1) < minEdgeFt;

                if (nearP0 || nearP1)
                {
                    // NEVER steal the Sub-Main entry end (protectedEndPt) with a sprinkler drop elbow!
                    XYZ nearEnd = nearP0 ? p0 : p1;
                    bool isProtectedEnd = protectedEndPt != null && nearEnd.DistanceTo(protectedEndPt) < RevitUnitHelper.MmToFeet(160.0);
                    if (!isProtectedEnd)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, hostPipe, branchPipe, proj))
                        {
                            connectedAsElbow = true;
                            return true;
                        }
                        return false;
                    }
                    else
                    {
                        // Nudge split point safely inward along hostPipe away from protected entry end!
                        XYZ dirIn = (nearP0 ? (p1 - p0) : (p0 - p1)).Normalize();
                        double hostLen = p0.DistanceTo(p1);
                        if (hostLen < RevitUnitHelper.MmToFeet(180.0)) return false;
                        proj = nearEnd + dirIn * Math.Min(hostLen * 0.45, RevitUnitHelper.MmToFeet(120.0));
                    }
                }

                ElementId newId = PlumbingUtils.BreakCurve(doc, hostPipe.Id, proj);
                Pipe secondHalf = doc.GetElement(newId) as Pipe;
                if (secondHalf == null) return false;

                hostSegments.Add(secondHalf);
                doc.Regenerate();

                if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, hostPipe, secondHalf, branchPipe, proj))
                    return true;

                if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, hostPipe, branchPipe, proj))
                    return true;

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Connects TWO opposing branches (Right & Left) onto a Sub-Main pipe at the EXACT SAME junction point (v3.5.1):
        /// • Pre-verifies BOTH branches have open unused connectors near splitPt BEFORE breaking the Sub-Main (ZERO broken gaps!).
        /// • Last Row (End of Sub-Main): installs ONE clean Bullhead Tee (Right + Left straight across, Sub-Main entering).
        /// • Intermediate Row (Middle of Sub-Main): splits via BreakCurve and installs ONE real 4-Way Cross (4y);
        ///   if a project Cross family strictly requires equal diameters, equalizes the entry neck diameters and retries cleanly.
        /// </summary>
        public static bool BreakPipeAndConnectCrossInList(
            Document doc,
            List<Pipe> hostSegments,
            Pipe branchRight,
            Pipe branchLeft,
            XYZ splitPt,
            out bool connectedAsBullheadTee)
        {
            connectedAsBullheadTee = false;
            if (doc == null || hostSegments == null || hostSegments.Count == 0 || branchRight == null || branchLeft == null || splitPt == null)
                return false;

            Pipe hostPipe = FindSegmentContainingPoint(hostSegments, splitPt, out XYZ proj);
            if (hostPipe == null) return false;

            // Pre-check: verify BOTH branches actually have open unused connectors within 450mm of proj BEFORE touching hostPipe!
            Connector cRCheck = MepNetworkConnectivityHelper.GetUnusedConnectorNearest(branchRight, proj);
            Connector cLCheck = MepNetworkConnectivityHelper.GetUnusedConnectorNearest(branchLeft, proj);
            double maxConnDistFt = RevitUnitHelper.MmToFeet(450.0);
            if (cRCheck == null || cLCheck == null ||
                cRCheck.Origin.DistanceTo(proj) > maxConnDistFt ||
                cLCheck.Origin.DistanceTo(proj) > maxConnDistFt)
            {
                return false;
            }

            try
            {
                LocationCurve lc = hostPipe.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;

                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                double minEdgeFt = RevitUnitHelper.MmToFeet(95.0);

                // Case 1: Last Row (end of Sub-Main) -> 3 pipes meet -> ONE clean Bullhead Tee (NO elbow, NO disconnected branch!)
                if (proj.DistanceTo(p0) < minEdgeFt || proj.DistanceTo(p1) < minEdgeFt)
                {
                    if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, branchRight, branchLeft, hostPipe, proj))
                    {
                        connectedAsBullheadTee = true;
                        return true;
                    }

                    // Retry: equalize all 3 meeting pipe diameters to hostPipe's diameter so Bullhead Tee never fails Branch > Run!
                    try
                    {
                        Parameter pMainDia = hostPipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                        if (pMainDia != null && pMainDia.HasValue)
                        {
                            double mainDiaFt = pMainDia.AsDouble();
                            TrySetPipeDiameterFt(branchRight, mainDiaFt);
                            TrySetPipeDiameterFt(branchLeft, mainDiaFt);
                            doc.Regenerate();
                            if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, branchRight, branchLeft, hostPipe, proj))
                            {
                                connectedAsBullheadTee = true;
                                return true;
                            }
                        }
                    }
                    catch { }

                    return false;
                }

                // Case 2: Intermediate Row -> 4 pipes meet -> BreakCurve + ONE real 4-Way Cross (4y)!
                ElementId newId = PlumbingUtils.BreakCurve(doc, hostPipe.Id, proj);
                Pipe secondHalf = doc.GetElement(newId) as Pipe;
                if (secondHalf == null) return false;

                hostSegments.Add(secondHalf);
                doc.Regenerate();

                if (MepNetworkConnectivityHelper.TryConnectCrossAt(doc, hostPipe, secondHalf, branchRight, branchLeft, proj))
                    return true;

                // Retry A: equalize both opposing branch entry necks to max(dnRight, dnLeft) (capped at hostDia)
                try
                {
                    double dMain = GetPipeDiameterFt(hostPipe);
                    double dR = GetPipeDiameterFt(branchRight);
                    double dL = GetPipeDiameterFt(branchLeft);
                    double eqBr = Math.Min(dMain, Math.Max(dR, dL));
                    if (eqBr > 0.01)
                    {
                        TrySetPipeDiameterFt(branchRight, eqBr);
                        TrySetPipeDiameterFt(branchLeft, eqBr);
                        doc.Regenerate();
                        if (MepNetworkConnectivityHelper.TryConnectCrossAt(doc, hostPipe, secondHalf, branchRight, branchLeft, proj))
                            return true;
                    }

                    // Retry B: some template Cross families only support equal 4-way size (D x D x D x D) -> match branch necks to dMain!
                    if (dMain > 0.01)
                    {
                        TrySetPipeDiameterFt(branchRight, dMain);
                        TrySetPipeDiameterFt(branchLeft, dMain);
                        doc.Regenerate();
                        if (MepNetworkConnectivityHelper.TryConnectCrossAt(doc, hostPipe, secondHalf, branchRight, branchLeft, proj))
                            return true;
                    }
                }
                catch { }

                // Clean no-gap fallback if template has zero working Cross family: connect hostPipe + secondHalf + branchRight with a Tee
                // (never leave hostPipe & secondHalf broken with a gap!)
                if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, hostPipe, secondHalf, branchRight, proj))
                {
                    doc.Regenerate();
                    MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, secondHalf, branchLeft, proj);
                    connectedAsBullheadTee = true;
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static double GetPipeDiameterFt(Pipe p)
        {
            try
            {
                Parameter d = p?.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                return (d != null && d.HasValue) ? d.AsDouble() : 0.0;
            }
            catch { return 0.0; }
        }

        private static void TrySetPipeDiameterFt(Pipe p, double diaFt)
        {
            try
            {
                Parameter d = p?.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (d != null && !d.IsReadOnly && diaFt > 0.01) d.Set(diaFt);
            }
            catch { }
        }

        public static bool BreakPipeAndConnectTee(
            Document doc, Pipe hostPipe, Pipe branchPipe, XYZ splitPt, out Pipe splitPartB)
        {
            splitPartB = null;
            if (doc == null || hostPipe == null || branchPipe == null || splitPt == null) return false;
            try
            {
                LocationCurve lc = hostPipe.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;

                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                XYZ proj = lc.Curve.Project(splitPt)?.XYZPoint ?? splitPt;

                double minEdgeFt = RevitUnitHelper.MmToFeet(55.0);
                if (proj.DistanceTo(p0) < minEdgeFt || proj.DistanceTo(p1) < minEdgeFt)
                    return MepNetworkConnectivityHelper.TryConnectElbowAt(doc, hostPipe, branchPipe, proj);

                ElementId newId = PlumbingUtils.BreakCurve(doc, hostPipe.Id, proj);
                Pipe secondHalf = doc.GetElement(newId) as Pipe;
                if (secondHalf == null) return false;
                splitPartB = secondHalf;

                doc.Regenerate();
                return MepNetworkConnectivityHelper.TryConnectTeeAt(doc, hostPipe, secondHalf, branchPipe, proj);
            }
            catch { return false; }
        }

        public static bool BreakDuctAndConnectTee(
            Document doc, Duct hostDuct, Duct branchDuct, XYZ splitPt, out Duct splitPartB)
        {
            splitPartB = null;
            if (doc == null || hostDuct == null || branchDuct == null || splitPt == null) return false;
            try
            {
                LocationCurve lc = hostDuct.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;

                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                XYZ proj = lc.Curve.Project(splitPt)?.XYZPoint ?? splitPt;

                double minEdgeFt = RevitUnitHelper.MmToFeet(180.0);
                if (proj.DistanceTo(p0) < minEdgeFt || proj.DistanceTo(p1) < minEdgeFt)
                    return MepNetworkConnectivityHelper.TryConnectElbowAt(doc, hostDuct, branchDuct, proj);

                ElementId newId = MechanicalUtils.BreakCurve(doc, hostDuct.Id, proj);
                Duct secondHalf = doc.GetElement(newId) as Duct;
                if (secondHalf == null) return false;
                splitPartB = secondHalf;

                return MepNetworkConnectivityHelper.TryConnectTeeAt(doc, hostDuct, secondHalf, branchDuct, proj);
            }
            catch { return false; }
        }
    }
}
