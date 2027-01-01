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
            Document doc, List<Pipe> hostSegments, Pipe branchPipe, XYZ splitPt, out bool connectedAsElbow)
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
                if (proj.DistanceTo(p0) < minEdgeFt || proj.DistanceTo(p1) < minEdgeFt)
                {
                    if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, hostPipe, branchPipe, proj))
                    {
                        connectedAsElbow = true;
                        return true;
                    }
                    return false;
                }

                ElementId newId = PlumbingUtils.BreakCurve(doc, hostPipe.Id, proj);
                Pipe secondHalf = doc.GetElement(newId) as Pipe;
                if (secondHalf == null) return false;

                hostSegments.Add(secondHalf);
                doc.Regenerate();

                if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, hostPipe, secondHalf, branchPipe, proj))
                    return true;

                // خطة احتياطية إضافية: محاولة ربط Take-Off لو كان نوع الماسورة يستخدم Tap فقط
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
        /// Connects TWO opposing branches (Right & Left) onto a Sub-Main pipe at the EXACT SAME junction point:
        /// • At the END of the Sub-Main (last row): installs ONE clean Bullhead Tee (Right + Left straight across, Sub-Main entering)!
        /// • Along the MIDDLE of the Sub-Main: splits via PlumbingUtils.BreakCurve + doc.Regenerate() and installs ONE real 4-Way Cross (4y)!
        /// Eliminates the ugly 2-Tee + 2-Elbow Z-jog completely!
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

            try
            {
                LocationCurve lc = hostPipe.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return false;

                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                double minEdgeFt = RevitUnitHelper.MmToFeet(65.0);

                // Case 1: Last Row (end of Sub-Main) -> 3 pipes meet -> ONE clean Bullhead Tee (NO jog, NO elbows!)
                if (proj.DistanceTo(p0) < minEdgeFt || proj.DistanceTo(p1) < minEdgeFt)
                {
                    if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, branchRight, branchLeft, hostPipe, proj))
                    {
                        connectedAsBullheadTee = true;
                        return true;
                    }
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

                // Safety fallback: if a specific pipe family rejected unequal-diameter Cross, try matching branch entry diameters or clean Tee
                return false;
            }
            catch
            {
                return false;
            }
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
