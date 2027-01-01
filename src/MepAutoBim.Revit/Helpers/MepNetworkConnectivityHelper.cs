using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace MepAutoBim.Revit.Helpers
{
    public static class MepNetworkConnectivityHelper
    {
        public static Connector GetConnectorNearest(MEPCurve curve, XYZ targetPt)
        {
            if (curve == null || curve.ConnectorManager == null) return null;
            Connector best = null;
            double bestD = double.MaxValue;
            foreach (Connector c in curve.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End) continue;
                double d = c.Origin.DistanceTo(targetPt);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        public static Connector GetUnusedConnectorNearest(MEPCurve curve, XYZ targetPt)
        {
            if (curve == null || curve.ConnectorManager == null) return null;
            Connector best = null;
            double bestD = double.MaxValue;
            foreach (Connector c in curve.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End || c.IsConnected) continue;
                double d = c.Origin.DistanceTo(targetPt);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        public static List<Connector> GetElementMepConnectors(Element el, Domain domain)
        {
            var list = new List<Connector>();
            if (el == null) return list;
            ConnectorManager cm = null;
            if (el is FamilyInstance fi && fi.MEPModel != null)
                cm = fi.MEPModel.ConnectorManager;
            else if (el is MEPCurve mc)
                cm = mc.ConnectorManager;

            if (cm == null) return list;
            foreach (Connector c in cm.Connectors)
            {
                if (c.Domain == domain || domain == Domain.DomainUndefined)
                    list.Add(c);
            }
            return list;
        }

        public static Connector GetPrimaryConnector(Element el, Domain domain)
        {
            var list = GetElementMepConnectors(el, domain);
            return list.FirstOrDefault(c0 => !c0.IsConnected) ?? list.FirstOrDefault();
        }

        public static bool ConnectCurveToElementConnector(Document doc, MEPCurve curve, Connector targetConn)
        {
            if (doc == null || curve == null || targetConn == null) return false;
            try
            {
                Connector cCurve = GetUnusedConnectorNearest(curve, targetConn.Origin);
                if (cCurve == null) return false;

                // تقريب نهاية الماسورة أو الصاج إن كانت قريبة جداً ثم ربط الكونكتور فعلياً
                if (cCurve.Origin.DistanceTo(targetConn.Origin) <= RevitUnitHelper.MmToFeet(120.0))
                {
                    if (!targetConn.IsConnected)
                    {
                        cCurve.ConnectTo(targetConn);
                        return true;
                    }
                }

                // محاولة تركيب مسلوب (Transition) إن كان هناك فرق مقاس بين الكونكتور والفرع
                try
                {
                    doc.Create.NewTransitionFitting(cCurve, targetConn);
                    return true;
                }
                catch { }

                try
                {
                    if (!targetConn.IsConnected)
                    {
                        cCurve.ConnectTo(targetConn);
                        return true;
                    }
                }
                catch { }
            }
            catch { }
            return false;
        }

        public static bool TryConnectElbowAt(Document doc, MEPCurve cA, MEPCurve cB, XYZ cornerPt)
        {
            if (doc == null || cA == null || cB == null) return false;
            try
            {
                Connector a = GetUnusedConnectorNearest(cA, cornerPt);
                Connector b = GetUnusedConnectorNearest(cB, cornerPt);
                if (a == null || b == null) return false;
                doc.Create.NewElbowFitting(a, b);
                return true;
            }
            catch { return false; }
        }

        public static bool TryConnectTransitionAt(Document doc, MEPCurve cA, MEPCurve cB, XYZ midPt)
        {
            if (doc == null || cA == null || cB == null) return false;
            try
            {
                Connector a = GetUnusedConnectorNearest(cA, midPt);
                Connector b = GetUnusedConnectorNearest(cB, midPt);
                if (a == null || b == null) return false;
                doc.Create.NewTransitionFitting(a, b);
                return true;
            }
            catch
            {
                // إذا كان المقاس متساوياً تماماً جرّب UnionFitting
                try
                {
                    Connector a = GetUnusedConnectorNearest(cA, midPt);
                    Connector b = GetUnusedConnectorNearest(cB, midPt);
                    if (a != null && b != null)
                    {
                        doc.Create.NewUnionFitting(a, b);
                        return true;
                    }
                }
                catch { }
                return false;
            }
        }

        public static bool TryConnectTeeAt(Document doc, MEPCurve mainIn, MEPCurve mainOut, MEPCurve branch, XYZ nodePt)
        {
            if (doc == null || mainIn == null || mainOut == null || branch == null) return false;
            try
            {
                Connector c1 = GetUnusedConnectorNearest(mainIn, nodePt);
                Connector c2 = GetUnusedConnectorNearest(mainOut, nodePt);
                Connector c3 = GetUnusedConnectorNearest(branch, nodePt);
                if (c1 == null || c2 == null || c3 == null) return false;

                // التأكد أن c1 و c2 هما الخط المستقيم (المتوازيان) و c3 هو الفرع العمودي
                XYZ dir1 = c1.CoordinateSystem.BasisZ;
                XYZ dir2 = c2.CoordinateSystem.BasisZ;
                XYZ dir3 = c3.CoordinateSystem.BasisZ;

                double dot12 = Math.Abs(dir1.DotProduct(dir2));
                double dot13 = Math.Abs(dir1.DotProduct(dir3));
                double dot23 = Math.Abs(dir2.DotProduct(dir3));

                if (dot12 >= dot13 && dot12 >= dot23)
                    doc.Create.NewTeeFitting(c1, c2, c3);
                else if (dot13 >= dot12 && dot13 >= dot23)
                    doc.Create.NewTeeFitting(c1, c3, c2);
                else
                    doc.Create.NewTeeFitting(c2, c3, c1);

                return true;
            }
            catch { return false; }
        }

        public static bool TryConnectCrossAt(Document doc, MEPCurve mainIn, MEPCurve mainOut, MEPCurve branchA, MEPCurve branchB, XYZ nodePt)
        {
            if (doc == null || mainIn == null || mainOut == null || branchA == null || branchB == null) return false;
            try
            {
                Connector c1 = GetUnusedConnectorNearest(mainIn, nodePt);
                Connector c2 = GetUnusedConnectorNearest(mainOut, nodePt);
                Connector c3 = GetUnusedConnectorNearest(branchA, nodePt);
                Connector c4 = GetUnusedConnectorNearest(branchB, nodePt);
                if (c1 == null || c2 == null || c3 == null || c4 == null) return false;
                doc.Create.NewCrossFitting(c1, c2, c3, c4);
                return true;
            }
            catch { return false; }
        }

        public static bool TryConnectTakeoffAt(Document doc, MEPCurve mainCurve, MEPCurve branchCurve, XYZ junctionPt)
        {
            if (doc == null || mainCurve == null || branchCurve == null) return false;
            try
            {
                Connector cBr = GetUnusedConnectorNearest(branchCurve, junctionPt);
                if (cBr == null) return false;
                doc.Create.NewTakeoffFitting(cBr, mainCurve);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// يربط VCD (أو أي ملحق صاج له 2 Duct Connectors) على التوالي بين مقطعي صاج داخل نفس الـ System (يسمح بـ TAB كامل)
        /// </summary>
        public static bool ConnectInlineAccessoryBetweenDucts(Document doc, Element accessory, Duct ductIn, Duct ductOut)
        {
            if (doc == null || accessory == null || ductIn == null || ductOut == null) return false;
            var accConns = GetElementMepConnectors(accessory, Domain.DomainHvac);
            if (accConns.Count < 2) return false;

            try
            {
                XYZ midIn = GetMidPoint(ductIn);
                XYZ midOut = GetMidPoint(ductOut);

                Connector accForIn = accConns.OrderBy(c0 => c0.Origin.DistanceTo(midIn)).First();
                Connector accForOut = accConns.Where(c0 => c0 != accForIn).OrderBy(c0 => c0.Origin.DistanceTo(midOut)).First();

                bool ok1 = ConnectCurveEndToTargetConnector(doc, ductIn, accForIn);
                bool ok2 = ConnectCurveEndToTargetConnector(doc, ductOut, accForOut);
                return ok1 || ok2;
            }
            catch { return false; }
        }

        private static bool ConnectCurveEndToTargetConnector(Document doc, MEPCurve curve, Connector target)
        {
            if (curve == null || target == null) return false;
            Connector cEnd = GetUnusedConnectorNearest(curve, target.Origin);
            if (cEnd == null) return false;

            try
            {
                // إذا كان المقاس مختلفاً أو هناك مسافة صغيرة نركّب Transition، وإلا نربط مباشرةً
                double distFt = cEnd.Origin.DistanceTo(target.Origin);
                if (distFt > RevitUnitHelper.MmToFeet(25.0))
                {
                    try
                    {
                        doc.Create.NewTransitionFitting(cEnd, target);
                        return true;
                    }
                    catch { }
                }

                if (!target.IsConnected)
                {
                    cEnd.ConnectTo(target);
                    return true;
                }
            }
            catch
            {
                try
                {
                    doc.Create.NewTransitionFitting(cEnd, target);
                    return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// يربط مخرج التكييف (Diffuser / Grille) بـ Flex Duct أوتوماتيكياً بمسار منحني ناعم ومربوط فعلياً بالشبكة (TAB)!
        /// • allowEndConnector = true فقط لآخر جريلة على الفرع (لمنع سرقة كونكتور الـ Reducer من الجريلات الوسطية!)
        /// • يدعم كلاً من الكونكتور الدائري والمستطيل للجريلة (مثل 12x12 Connection)
        /// </summary>
        public static FlexDuct ConnectBranchToTerminalWithFlexDuct(
            Document doc,
            ElementId mechSysTypeId,
            ElementId flexDuctTypeId,
            ElementId levelId,
            Duct branchDuct,
            Element terminalElement,
            XYZ fallbackTerminalTopPt,
            double diaMm,
            string runTag,
            bool allowEndConnector = true)
        {
            if (doc == null || flexDuctTypeId == null || flexDuctTypeId == ElementId.InvalidElementId || branchDuct == null)
                return null;

            try
            {
                Connector termConn = GetPrimaryConnector(terminalElement, Domain.DomainHvac);
                XYZ termPt = termConn != null ? termConn.Origin : fallbackTerminalTopPt;
                if (termPt == null) return null;

                LocationCurve lc = branchDuct.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return null;

                Connector brConn = allowEndConnector ? GetUnusedConnectorNearest(branchDuct, termPt) : null;
                XYZ startPt;
                XYZ startTan;

                if (brConn != null)
                {
                    startPt = brConn.Origin;
                    startTan = brConn.CoordinateSystem.BasisZ.Normalize();
                }
                else
                {
                    // جريلة وسطية على الفرع: نبدأ من جدار/أسفل الصاج (أو نقطة مسقط الجريلة على الصاج) دون لمس كونكتور الـ Reducer!
                    XYZ proj = lc.Curve.Project(termPt)?.XYZPoint ?? lc.Curve.Evaluate(0.5, true);
                    Parameter pH = branchDuct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                    double halfH = pH != null && pH.HasValue ? pH.AsDouble() * 0.5 : RevitUnitHelper.MmToFeet(125.0);
                    startPt = new XYZ(proj.X, proj.Y, proj.Z - halfH);
                    XYZ dir = (lc.Curve.GetEndPoint(1) - lc.Curve.GetEndPoint(0)).Normalize();
                    startTan = new XYZ(dir.X * 0.35, dir.Y * 0.35, -0.93).Normalize();
                }

                double dist = startPt.DistanceTo(termPt);
                if (dist < RevitUnitHelper.MmToFeet(90.0)) return null;

                double dz = startPt.Z - termPt.Z;
                double horiz = Math.Sqrt(Math.Pow(termPt.X - startPt.X, 2) + Math.Pow(termPt.Y - startPt.Y, 2));

                // ضمان وجود انحناء أفقي ناعم حتى لو كانت الجريلة أسفل الصاج مباشرةً (لمنع فشل FlexDuct.Create على خط رأسي بحت!)
                XYZ bow = XYZ.Zero;
                if (horiz < RevitUnitHelper.MmToFeet(140.0))
                {
                    XYZ ductDir = (lc.Curve.GetEndPoint(1) - lc.Curve.GetEndPoint(0)).Normalize();
                    bow = new XYZ(-ductDir.Y, ductDir.X, 0.0) * RevitUnitHelper.MmToFeet(180.0);
                }

                XYZ mid1 = new XYZ(
                    startPt.X + (termPt.X - startPt.X) * 0.33,
                    startPt.Y + (termPt.Y - startPt.Y) * 0.33,
                    startPt.Z - dz * 0.28) + bow;
                XYZ mid2 = new XYZ(
                    startPt.X + (termPt.X - startPt.X) * 0.70,
                    startPt.Y + (termPt.Y - startPt.Y) * 0.70,
                    termPt.Z + dz * 0.32) + bow * 0.5;

                XYZ endTan = termConn != null
                    ? (-termConn.CoordinateSystem.BasisZ).Normalize()
                    : new XYZ(0, 0, -1);

                var pts = new List<XYZ> { startPt, mid1, mid2, termPt };
                FlexDuct fd = null;
                try
                {
                    fd = FlexDuct.Create(doc, mechSysTypeId, flexDuctTypeId, levelId, startTan, endTan, pts);
                }
                catch
                {
                    try { fd = FlexDuct.Create(doc, mechSysTypeId, flexDuctTypeId, levelId, pts); } catch { }
                }
                if (fd == null) return null;

                Parameter pDia = fd.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (pDia != null && !pDia.IsReadOnly)
                {
                    double targetDiaFt;
                    if (termConn != null && termConn.Shape == ConnectorProfileType.Round)
                        targetDiaFt = termConn.Radius * 2.0;
                    else if (termConn != null && termConn.Shape == ConnectorProfileType.Rectangular)
                        targetDiaFt = Math.Min(termConn.Width, termConn.Height);
                    else
                        targetDiaFt = RevitUnitHelper.MmToFeet(Math.Max(150.0, Math.Min(350.0, diaMm)));

                    pDia.Set(Math.Max(RevitUnitHelper.MmToFeet(150.0), Math.Min(RevitUnitHelper.MmToFeet(350.0), targetDiaFt)));
                }

                AutoSheetAndViewManager.StampElementRunTag(fd, runTag, $"Flex Duct Ø{diaMm:0} → Diffuser");

                Connector fdStart = GetUnusedConnectorNearest(fd, startPt);
                Connector fdEnd = GetUnusedConnectorNearest(fd, termPt);

                if (brConn != null && fdStart != null)
                {
                    try { doc.Create.NewTransitionFitting(brConn, fdStart); }
                    catch
                    {
                        try { brConn.ConnectTo(fdStart); } catch { }
                    }
                }
                else if (fdStart != null)
                {
                    try { doc.Create.NewTakeoffFitting(fdStart, branchDuct); } catch { }
                }

                if (termConn != null && fdEnd != null && !termConn.IsConnected)
                {
                    if (termConn.Shape == ConnectorProfileType.Round)
                    {
                        try { fdEnd.ConnectTo(termConn); }
                        catch
                        {
                            try { doc.Create.NewTransitionFitting(fdEnd, termConn); } catch { }
                        }
                    }
                    else
                    {
                        // كونكتور الجريلة مستطيل (مثل 12x12) -> نربط بـ Transition أو ConnectTo
                        try { doc.Create.NewTransitionFitting(fdEnd, termConn); }
                        catch
                        {
                            try { fdEnd.ConnectTo(termConn); } catch { }
                        }
                    }
                }

                return fd;
            }
            catch
            {
                return null;
            }
        }

        public static FlexDuctType ResolveRoundFlexDuctType(Document doc)
        {
            if (doc == null) return null;
            var all = new FilteredElementCollector(doc).OfClass(typeof(FlexDuctType)).Cast<FlexDuctType>().ToList();
            return all.FirstOrDefault(f0 => f0.Shape == ConnectorProfileType.Round) ?? all.FirstOrDefault();
        }

        public static bool IsTapPreferred(DuctType dt)
        {
            if (dt == null) return true;
            try { return string.Equals(dt.PreferredJunctionType.ToString(), "Tap", StringComparison.OrdinalIgnoreCase); }
            catch { return true; }
        }

        private static XYZ GetMidPoint(MEPCurve c)
        {
            if (c?.Location is LocationCurve lc && lc.Curve != null)
                return lc.Curve.Evaluate(0.5, true);
            return XYZ.Zero;
        }
    }
}
