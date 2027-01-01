using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace MepAutoBim.Revit.Helpers
{
    /// <summary>
    /// Automatically suppresses non-fatal Revit MEP warnings (and safely resolves/deletes any orphan tap warning)
    /// so generation runs smoothly without interrupting the engineer with Revit error popups!
    /// </summary>
    public class MepSilentFailurePreprocessor : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            if (failuresAccessor == null) return FailureProcessingResult.Continue;
            try
            {
                IList<FailureMessageAccessor> failures = failuresAccessor.GetFailureMessages();
                if (failures == null || failures.Count == 0) return FailureProcessingResult.Continue;

                bool resolvedAnyError = false;
                foreach (FailureMessageAccessor f in failures)
                {
                    FailureSeverity sev = f.GetSeverity();
                    if (sev == FailureSeverity.Warning)
                    {
                        failuresAccessor.DeleteWarning(f);
                    }
                    else if (sev == FailureSeverity.Error)
                    {
                        if (f.HasResolutions())
                        {
                            failuresAccessor.ResolveFailure(f);
                            resolvedAnyError = true;
                        }
                        else
                        {
                            ICollection<ElementId> badIds = f.GetFailingElementIds();
                            if (badIds != null && badIds.Count > 0)
                            {
                                failuresAccessor.DeleteElements(new List<ElementId>(badIds));
                                resolvedAnyError = true;
                            }
                        }
                    }
                }
                if (resolvedAnyError) return FailureProcessingResult.ProceedWithCommit;
            }
            catch { }
            return FailureProcessingResult.Continue;
        }
    }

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

                // Ensure c1/c2 are collinear (main line) and c3/c4 are collinear (branch line) as strictly required by Revit NewCrossFitting!
                XYZ d1 = c1.CoordinateSystem.BasisZ;
                XYZ d2 = c2.CoordinateSystem.BasisZ;
                XYZ d3 = c3.CoordinateSystem.BasisZ;
                XYZ d4 = c4.CoordinateSystem.BasisZ;

                double dot12 = Math.Abs(d1.DotProduct(d2));
                double dot13 = Math.Abs(d1.DotProduct(d3));
                double dot14 = Math.Abs(d1.DotProduct(d4));

                if (dot12 >= dot13 && dot12 >= dot14)
                    doc.Create.NewCrossFitting(c1, c2, c3, c4);
                else if (dot13 >= dot12 && dot13 >= dot14)
                    doc.Create.NewCrossFitting(c1, c3, c2, c4);
                else
                    doc.Create.NewCrossFitting(c1, c4, c2, c3);

                return true;
            }
            catch { return false; }
        }

        public static void AttachSilentFailureHandler(Transaction tx)
        {
            if (tx == null) return;
            try
            {
                FailureHandlingOptions fho = tx.GetFailureHandlingOptions();
                fho.SetFailuresPreprocessor(new MepSilentFailurePreprocessor());
                fho.SetClearAfterRollback(true);
                tx.SetFailureHandlingOptions(fho);
            }
            catch { }
        }

        /// <summary>
        /// Safely attaches a branch Take-Off strictly onto the straight body of mainCurve:
        /// Verifies the branch axis projects strictly inside mainCurve (away from ends/reducers) BEFORE calling NewTakeoffFitting!
        /// Never leaves an unattached Tap!
        /// </summary>
        public static bool TryConnectTakeoffAt(Document doc, MEPCurve mainCurve, MEPCurve branchCurve, XYZ junctionPt)
        {
            return TryConnectTakeoffAtWithInstance(doc, mainCurve, branchCurve, junctionPt, out _);
        }

        public static bool TryConnectTakeoffAtWithInstance(
            Document doc, MEPCurve mainCurve, MEPCurve branchCurve, XYZ junctionPt, out FamilyInstance createdTakeoff)
        {
            createdTakeoff = null;
            if (doc == null || mainCurve == null || branchCurve == null) return false;
            try
            {
                Connector cBr = GetUnusedConnectorNearest(branchCurve, junctionPt);
                if (cBr == null) return false;

                LocationCurve mainLc = mainCurve.Location as LocationCurve;
                if (mainLc == null || mainLc.Curve == null) return false;

                XYZ m0 = mainLc.Curve.GetEndPoint(0);
                XYZ m1 = mainLc.Curve.GetEndPoint(1);
                double mainLen = m0.DistanceTo(m1);
                if (mainLen < RevitUnitHelper.MmToFeet(120.0)) return false;

                XYZ mainDir = (m1 - m0).Normalize();
                XYZ proj = mainLc.Curve.Project(cBr.Origin)?.XYZPoint;
                if (proj == null) return false;

                double tFromStart = mainDir.DotProduct(proj - m0);
                double brWidthFt = RevitUnitHelper.MmToFeet(150.0);
                Parameter pBw = branchCurve.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)
                    ?? branchCurve.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (pBw != null && pBw.HasValue) brWidthFt = pBw.AsDouble();

                double edgeMarginFt = Math.Min(mainLen * 0.28, (brWidthFt * 0.5) + RevitUnitHelper.MmToFeet(35.0));
                if (tFromStart < edgeMarginFt || tFromStart > (mainLen - edgeMarginFt))
                {
                    return TryConnectElbowAt(doc, mainCurve, branchCurve, proj);
                }

                double perpDist = cBr.Origin.DistanceTo(proj);
                if (perpDist > RevitUnitHelper.MmToFeet(950.0)) return false;

                FamilyInstance fi = doc.Create.NewTakeoffFitting(cBr, mainCurve);
                if (fi == null) return false;
                createdTakeoff = fi;

                if (branchCurve is Duct)
                    ApplySmacnaTakeoffLengthAndBevel(fi, branchCurve);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Connects a branch duct to parentDuct via native Revit Take-Off AND seats our exact upstream-facing
        /// 45° Beveled Shoe Take-Off (LH or RH computed mathematically from airflow direction!) flush on the main duct wall!
        /// </summary>
        public static bool TryConnectTakeoffWith45Bevel(
            Document doc, Level lvl, Duct parentDuct, Duct branchDuct, XYZ junctionPt,
            double branchWMm, double branchHMm, bool projectHasNativeBevel, string runTag)
        {
            if (doc == null || parentDuct == null || branchDuct == null) return false;

            // Read parent airflow direction BEFORE connecting (all trunks & sub-mains are drawn from upstream p0 -> downstream p1!)
            XYZ mainFlowDir = XYZ.BasisX;
            XYZ projOnParent = junctionPt;
            double halfParentW = RevitUnitHelper.MmToFeet(150.0);
            try
            {
                LocationCurve plc = parentDuct.Location as LocationCurve;
                if (plc != null && plc.Curve != null)
                {
                    XYZ p0 = plc.Curve.GetEndPoint(0);
                    XYZ p1 = plc.Curve.GetEndPoint(1);
                    if (p0.DistanceTo(p1) > 1e-4) mainFlowDir = (p1 - p0).Normalize();
                    projOnParent = plc.Curve.Project(junctionPt)?.XYZPoint ?? junctionPt;
                }
                Parameter pw = parentDuct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                if (pw != null && pw.HasValue) halfParentW = pw.AsDouble() * 0.5;
            }
            catch { }

            FamilyInstance nativeTakeoffFi = null;
            bool ok = TryConnectTakeoffAtWithInstance(doc, parentDuct, branchDuct, junctionPt, out nativeTakeoffFi);
            if (!ok) return false;

            // If Revit inserted a native beveled takeoff, ensure it is NOT flipped downstream!
            if (projectHasNativeBevel && nativeTakeoffFi != null)
            {
                try
                {
                    XYZ upstreamDir = -mainFlowDir;
                    XYZ facing = nativeTakeoffFi.FacingOrientation;
                    XYZ hand = nativeTakeoffFi.HandOrientation;
                    // On rectangular takeoffs, the axis parallel to the main duct is either Hand or Facing; align it with upstreamDir!
                    if (Math.Abs(hand.DotProduct(mainFlowDir)) > 0.7 && hand.DotProduct(upstreamDir) < -0.5 && nativeTakeoffFi.CanFlipHand)
                        nativeTakeoffFi.flipHand();
                    else if (Math.Abs(facing.DotProduct(mainFlowDir)) > 0.7 && facing.DotProduct(upstreamDir) < -0.5 && nativeTakeoffFi.CanFlipFacing)
                        nativeTakeoffFi.flipFacing();
                }
                catch { }
            }

            // Place our flush upstream-facing 45° Beveled Shoe ONLY when native Take-Off succeeded and template lacks native bevel!
            if (!projectHasNativeBevel && lvl != null)
            {
                try
                {
                    LocationCurve blc = branchDuct.Location as LocationCurve;
                    if (blc != null && blc.Curve != null)
                    {
                        XYZ b0 = blc.Curve.GetEndPoint(0);
                        XYZ b1 = blc.Curve.GetEndPoint(1);
                        XYZ nearEnd = b0.DistanceTo(projOnParent) <= b1.DistanceTo(projOnParent) ? b0 : b1;
                        XYZ farEnd = nearEnd.IsAlmostEqualTo(b0) ? b1 : b0;
                        XYZ branchDir = (farEnd - nearEnd).Normalize();
                        double rotRad = Math.Atan2(branchDir.Y, branchDir.X);

                        // Exact upstream direction = -mainFlowDir (toward FCU / AHU)!
                        // Local +Y of rotated family is (-branchDir.Y, branchDir.X).
                        // If local +Y aligns with upstreamDir -> LH (bevel on +Y); else -> RH (bevel on -Y)!
                        XYZ upstreamDir = -mainFlowDir;
                        double dotPosYWithUpstream = (-branchDir.Y) * upstreamDir.X + (branchDir.X) * upstreamDir.Y;
                        bool bevelOnPosY = dotPosYWithUpstream >= 0.0;

                        // Seat shoe flush onto parent duct outer wall: shoe's -X face is at -95mm from center -> center at halfParentW + 88mm!
                        XYZ shoeCenter = new XYZ(projOnParent.X, projOnParent.Y, nearEnd.Z) + branchDir * (halfParentW + RevitUnitHelper.MmToFeet(88.0));

                        Mapping.BuiltInStandardFamilyEngine.PlaceBeveled45TakeoffShoe(
                            doc, shoeCenter, lvl, rotRad, branchWMm, branchHMm, bevelOnPosY, runTag);
                    }
                }
                catch { }
            }
            return true;
        }

        /// <summary>
        /// يضبط طول الـ Take-Off حسب كود SMACNA ومقاس الصاج الفرعي (150 مم حتى 250 مم) وزاوية الشطف 45° إن كانت متاحة بالفاميلي
        /// </summary>
        private static void ApplySmacnaTakeoffLengthAndBevel(FamilyInstance takeoffFi, MEPCurve branchCurve)
        {
            if (takeoffFi == null) return;
            try
            {
                double branchWidthMm = 250.0;
                Parameter pw = branchCurve?.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)
                    ?? branchCurve?.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (pw != null && pw.HasValue)
                    branchWidthMm = RevitUnitHelper.FeetToMm(pw.AsDouble());

                // SMACNA 45° Shoe / Beveled Take-Off length: 150mm (<=250mm), 200mm (<=500mm), 250mm (>500mm)
                double targetLenMm = branchWidthMm <= 250.0 ? 150.0 : (branchWidthMm <= 500.0 ? 200.0 : 250.0);
                double targetLenFt = RevitUnitHelper.MmToFeet(targetLenMm);

                string[] lenParamNames = { "Takeoff Length", "Length", "Neck Length", "Collar Length", "Transition Length", "Tap Length", "Duct Length" };
                foreach (string pName in lenParamNames)
                {
                    Parameter p = takeoffFi.LookupParameter(pName);
                    if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
                    {
                        try { p.Set(targetLenFt); break; } catch { }
                    }
                }

                string[] bevelParamNames = { "Bevel Length", "Shoe Length", "Bevel", "Offset" };
                foreach (string bName in bevelParamNames)
                {
                    Parameter p = takeoffFi.LookupParameter(bName);
                    if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
                    {
                        try { p.Set(RevitUnitHelper.MmToFeet(Math.Min(120.0, targetLenMm * 0.6))); break; } catch { }
                    }
                }

                string[] angParamNames = { "Takeoff Angle", "Bevel Angle", "Angle" };
                foreach (string aName in angParamNames)
                {
                    Parameter p = takeoffFi.LookupParameter(aName);
                    if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
                    {
                        try { p.Set(Math.PI / 4.0); break; } catch { }
                    }
                }
            }
            catch { }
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
        /// حساب قطر الفليكسيبل المناسب حسب الـ CFM (6"/8"/10" بحد أقصى 250 مم — لا يتضخم أبداً إلى 12"!)
        /// </summary>
        public static double ComputeRecommendedFlexDiameterMm(double diffuserCfm, double maxBranchDimMm)
        {
            double dia;
            if (diffuserCfm <= 220.0) dia = 150.0;       // 6 inch
            else if (diffuserCfm <= 480.0) dia = 200.0;  // 8 inch (القياسي لأغلب الديفيوزرات)
            else dia = 250.0;                            // 10 inch max
            return Math.Max(150.0, Math.Min(dia, Math.Max(150.0, maxBranchDimMm)));
        }

        /// <summary>
        /// يربط مخرج التكييف (Square 60×60 أو Linear Slot + Plenum Box) بـ Flex Duct قصير قياسي (40–60 سم افتراضياً وبحد أقصى صارم 1.5 م!):
        /// • إذا كان الصاج معدي فوق الجريلة مباشرةً -> ينزل فليكسيبل قصير (40–55 سم) من بطن الصاج مباشرةً إلى الجريلة!
        /// • إذا كان المخرج Linear Slot + Plenum Box (كونكتور أفقي جانبي) -> يخرج فليكسيبل قصير من بطن/جنب الصاج إلى جنب البلينام بوكس!
        /// • حارس صارم: لو زادت المسافة الأفقية عن 1.05 م لا يمد فليكسيبل طويلاً أبداً، بل يمد فرع صاج صلب عمودي 90° فوق الجريلة ثم فليكسيبل قصير 45–55 سم!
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
            bool takeOffFromBottom = false,
            double maxFlexLengthMm = 1500.0)
        {
            if (doc == null || flexDuctTypeId == null || flexDuctTypeId == ElementId.InvalidElementId || branchDuct == null)
                return null;

            try
            {
                Connector termConn = GetPrimaryConnector(terminalElement, Domain.DomainHvac);
                XYZ termPt = termConn != null ? termConn.Origin : fallbackTerminalTopPt;
                if (termPt == null) return null;

                // Detect Linear Slot Plenum Box (horizontal side collar) vs Top-entry Square Diffuser
                XYZ termNormal = termConn != null ? termConn.CoordinateSystem.BasisZ.Normalize() : XYZ.BasisZ;
                bool isSidePlenumCollar = Math.Abs(termNormal.Z) < 0.5;

                LocationCurve lc = branchDuct.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return null;

                // AUTO-ROTATE Plenum Box 180° if its Side Collar faces AWAY from the passing branch duct!
                if (isSidePlenumCollar && terminalElement is FamilyInstance fiSlot && fiSlot.Location is LocationPoint lpSlot)
                {
                    XYZ ductProjForRot = lc.Curve.Project(lpSlot.Point)?.XYZPoint ?? lc.Curve.Evaluate(0.5, true);
                    XYZ toDuct = new XYZ(ductProjForRot.X - lpSlot.Point.X, ductProjForRot.Y - lpSlot.Point.Y, 0.0);
                    if (toDuct.GetLength() > RevitUnitHelper.MmToFeet(60.0))
                    {
                        XYZ toDuctDir = toDuct.Normalize();
                        XYZ collarHorz = new XYZ(termNormal.X, termNormal.Y, 0.0);
                        if (collarHorz.GetLength() > 0.1 && collarHorz.Normalize().DotProduct(toDuctDir) < -0.15)
                        {
                            try
                            {
                                Line rotAxis = Line.CreateBound(lpSlot.Point, lpSlot.Point + XYZ.BasisZ);
                                ElementTransformUtils.RotateElement(doc, fiSlot.Id, rotAxis, Math.PI);
                                doc.Regenerate();
                                termConn = GetPrimaryConnector(terminalElement, Domain.DomainHvac);
                                if (termConn != null)
                                {
                                    termPt = termConn.Origin;
                                    termNormal = termConn.CoordinateSystem.BasisZ.Normalize();
                                }
                            }
                            catch { }
                        }
                    }
                }

                XYZ ductP0 = lc.Curve.GetEndPoint(0);
                XYZ ductP1 = lc.Curve.GetEndPoint(1);
                XYZ ductDir = (ductP1 - ductP0).Normalize();

                double clampedDiaMm = Math.Max(150.0, Math.Min(250.0, diaMm));
                double diaFt = RevitUnitHelper.MmToFeet(clampedDiaMm);

                // مسقط الجريلة على محور الصاج مع مسافة أمان 160 مم عن طرفَي الصاج (لا يركب أبداً على الوش الأمامي!)
                XYZ proj = lc.Curve.Project(termPt)?.XYZPoint ?? lc.Curve.Evaluate(0.5, true);
                double ductLen = ductP0.DistanceTo(ductP1);
                double safeMarginFt = Math.Min(ductLen * 0.25, RevitUnitHelper.MmToFeet(160.0));
                double tAlong = ductDir.DotProduct(proj - ductP0);
                tAlong = Math.Max(safeMarginFt, Math.Min(ductLen - safeMarginFt, tAlong));
                XYZ safeProj = ductP0 + ductDir * tAlong;

                // حارس الطول الصارم (SMACNA Max Flex <= 1.5m): لو المسافة الأفقية > 950 مم نمد فرع صاج صلب 90° حتى فوق/بجانب الجريلة!
                double horizFromDuctFt = Math.Sqrt(Math.Pow(termPt.X - safeProj.X, 2) + Math.Pow(termPt.Y - safeProj.Y, 2));
                double maxAllowedHorizFt = RevitUnitHelper.MmToFeet(Math.Max(650.0, Math.Min(1150.0, maxFlexLengthMm - 450.0)));
                Duct effectiveHostDuct = branchDuct;

                if (horizFromDuctFt > maxAllowedHorizFt)
                {
                    Duct stubDuct = TryCreateRigidBranchStubToTerminal(
                        doc, mechSysTypeId, branchDuct, levelId, safeProj, termPt, isSidePlenumCollar, termNormal, runTag);
                    if (stubDuct != null)
                    {
                        effectiveHostDuct = stubDuct;
                        LocationCurve slc = stubDuct.Location as LocationCurve;
                        if (slc != null && slc.Curve != null)
                        {
                            ductP0 = slc.Curve.GetEndPoint(0);
                            ductP1 = slc.Curve.GetEndPoint(1);
                            ductDir = (ductP1 - ductP0).Normalize();
                            proj = slc.Curve.Project(termPt)?.XYZPoint ?? slc.Curve.Evaluate(0.65, true);
                            ductLen = ductP0.DistanceTo(ductP1);
                            safeMarginFt = Math.Min(ductLen * 0.25, RevitUnitHelper.MmToFeet(140.0));
                            tAlong = Math.Max(safeMarginFt, Math.Min(ductLen - safeMarginFt, ductDir.DotProduct(proj - ductP0)));
                            safeProj = ductP0 + ductDir * tAlong;
                        }
                    }
                }

                Parameter pW = effectiveHostDuct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter pH = effectiveHostDuct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                double halfW = pW != null && pW.HasValue ? pW.AsDouble() * 0.5 : RevitUnitHelper.MmToFeet(110.0);
                double halfH = pH != null && pH.HasValue ? pH.AsDouble() * 0.5 : RevitUnitHelper.MmToFeet(90.0);

                double horizNowFt = Math.Sqrt(Math.Pow(termPt.X - safeProj.X, 2) + Math.Pow(termPt.Y - safeProj.Y, 2));
                bool ductIsRightAbove = !isSidePlenumCollar && (takeOffFromBottom || horizNowFt <= RevitUnitHelper.MmToFeet(260.0));

                XYZ startPt;
                XYZ startTan;
                XYZ p1;
                XYZ p2;
                XYZ endTan;

                if (isSidePlenumCollar)
                {
                    // سلوت ديفيوزر + بلينام بوكس: الربط في جنب البلينام بوكس (-termNormal) من بطن أو جنب الصاج المعدّي فوقه/بجانبه!
                    endTan = (-termNormal).Normalize();
                    if (takeOffFromBottom || horizNowFt <= RevitUnitHelper.MmToFeet(320.0))
                    {
                        startPt = new XYZ(safeProj.X, safeProj.Y, safeProj.Z - halfH);
                        startTan = new XYZ(0, 0, -1);
                        double dzB = Math.Max(RevitUnitHelper.MmToFeet(160.0), startPt.Z - termPt.Z);
                        p1 = new XYZ(startPt.X, startPt.Y, startPt.Z - dzB * 0.55);
                        p2 = termPt + termNormal * RevitUnitHelper.MmToFeet(180.0);
                    }
                    else
                    {
                        XYZ sideVec = new XYZ(termPt.X - safeProj.X, termPt.Y - safeProj.Y, 0.0).Normalize();
                        startPt = new XYZ(safeProj.X + sideVec.X * halfW, safeProj.Y + sideVec.Y * halfW, safeProj.Z);
                        startTan = sideVec;
                        double dzS = Math.Max(RevitUnitHelper.MmToFeet(140.0), startPt.Z - termPt.Z);
                        p1 = startPt + sideVec * Math.Min(horizNowFt * 0.45, RevitUnitHelper.MmToFeet(220.0)) - new XYZ(0, 0, dzS * 0.25);
                        p2 = termPt + termNormal * RevitUnitHelper.MmToFeet(200.0);
                    }
                }
                else if (ductIsRightAbove)
                {
                    // الصاج معدي فوق الجريلة مباشرةً -> فليكسيبل قصير (40–55 سم) نازل من بطن الصاج مباشرةً إلى الجريلة!
                    startPt = new XYZ(safeProj.X, safeProj.Y, safeProj.Z - halfH);
                    startTan = new XYZ(0, 0, -1);
                    endTan = new XYZ(0, 0, -1);

                    double actualDz = Math.Max(RevitUnitHelper.MmToFeet(180.0), startPt.Z - termPt.Z);
                    // انحناء أفقي خفيف (100 مم) فقط عندما تكون النقطتان على خط رأسي بحت لضمان نجاح 3D Sweep للـ FlexDuct في الريفت
                    XYZ microBow = horizNowFt < RevitUnitHelper.MmToFeet(80.0)
                        ? new XYZ(-ductDir.Y, ductDir.X, 0.0) * RevitUnitHelper.MmToFeet(100.0)
                        : XYZ.Zero;

                    p1 = new XYZ(
                        startPt.X + (termPt.X - startPt.X) * 0.30,
                        startPt.Y + (termPt.Y - startPt.Y) * 0.30,
                        startPt.Z - actualDz * 0.35) + microBow;
                    p2 = new XYZ(
                        startPt.X + (termPt.X - startPt.X) * 0.72,
                        startPt.Y + (termPt.Y - startPt.Y) * 0.72,
                        termPt.Z + actualDz * 0.32) + microBow * 0.45;
                }
                else
                {
                    // تفريعة قصيرة من الجنب (Side Take-Off <= 1.2m) للجريلات المجاورة مباشرةً للصاج
                    XYZ sideVec = new XYZ(termPt.X - safeProj.X, termPt.Y - safeProj.Y, 0.0);
                    if (sideVec.GetLength() < RevitUnitHelper.MmToFeet(60.0))
                        sideVec = new XYZ(-ductDir.Y, ductDir.X, 0.0);
                    sideVec = sideVec.Normalize();

                    startPt = new XYZ(safeProj.X + sideVec.X * halfW, safeProj.Y + sideVec.Y * halfW, safeProj.Z);
                    startTan = sideVec;
                    endTan = new XYZ(0, 0, -1);

                    double dz = Math.Max(RevitUnitHelper.MmToFeet(200.0), startPt.Z - termPt.Z);
                    double leadOutFt = Math.Max(RevitUnitHelper.MmToFeet(160.0), Math.Min(horizNowFt * 0.48, RevitUnitHelper.MmToFeet(260.0)));
                    p1 = new XYZ(startPt.X + sideVec.X * leadOutFt, startPt.Y + sideVec.Y * leadOutFt, startPt.Z - dz * 0.12);
                    p2 = new XYZ(termPt.X, termPt.Y, termPt.Z + Math.Max(RevitUnitHelper.MmToFeet(180.0), dz * 0.50));
                }

                var pts = new List<XYZ> { startPt, p1, p2, termPt };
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
                    pDia.Set(diaFt);

                string tagMode = isSidePlenumCollar ? "Side-Plenum" : (ductIsRightAbove ? "Short Bottom" : "Short Side");
                AutoSheetAndViewManager.StampElementRunTag(fd, runTag, $"Flex Duct ({tagMode}) Ø{clampedDiaMm:0}mm → Diffuser");

                doc.Regenerate();

                Connector fdStart = GetUnusedConnectorNearest(fd, startPt);
                Connector fdEnd = GetUnusedConnectorNearest(fd, termPt);

                if (fdStart != null)
                {
                    try { doc.Create.NewTakeoffFitting(fdStart, effectiveHostDuct); } catch { }
                }

                if (termConn != null && fdEnd != null && !termConn.IsConnected)
                {
                    try { fdEnd.ConnectTo(termConn); }
                    catch
                    {
                        try { doc.Create.NewTransitionFitting(fdEnd, termConn); } catch { }
                    }
                }

                return fd;
            }
            catch
            {
                return null;
            }
        }

        private static Duct TryCreateRigidBranchStubToTerminal(
            Document doc, ElementId mechSysTypeId, Duct parentDuct, ElementId levelId,
            XYZ projOnParent, XYZ termPt, bool isSidePlenumCollar, XYZ termNormal, string runTag)
        {
            try
            {
                Parameter pw = parentDuct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter ph = parentDuct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                double parentHalfW = pw != null && pw.HasValue ? pw.AsDouble() * 0.5 : RevitUnitHelper.MmToFeet(150.0);
                double parentHMm = ph != null && ph.HasValue ? RevitUnitHelper.FeetToMm(ph.AsDouble()) : 200.0;

                // اتجاه عمودي 90° من الصاج الرئيسي نحو الجريلة (منع أي خطوط مائلة!)
                XYZ delta = new XYZ(termPt.X - projOnParent.X, termPt.Y - projOnParent.Y, 0.0);
                double dist = delta.GetLength();
                if (dist < RevitUnitHelper.MmToFeet(450.0)) return null;
                XYZ dir = delta.Normalize();

                XYZ stubStart = projOnParent + dir * (parentHalfW + RevitUnitHelper.MmToFeet(95.0));
                // ينتهي الصاج الفرعي فوق الجريلة مباشرةً (مع تمديد 240 مم بعد مركزها حتى يخرج الفليكسيبل من البطن/الجنب وليس من الوش!)
                double endOffset = isSidePlenumCollar ? (-RevitUnitHelper.MmToFeet(320.0)) : RevitUnitHelper.MmToFeet(240.0);
                XYZ stubEnd = new XYZ(termPt.X, termPt.Y, projOnParent.Z) + dir * endOffset;

                if (stubStart.DistanceTo(stubEnd) < RevitUnitHelper.MmToFeet(240.0)) return null;

                double stubW = 200.0;
                double stubH = Math.Min(200.0, Math.Max(150.0, parentHMm));
                Duct stub = Duct.Create(doc, mechSysTypeId, parentDuct.GetTypeId(), levelId, stubStart, stubEnd);
                if (stub == null) return null;

                Parameter sw = stub.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter sh = stub.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                if (sw != null && !sw.IsReadOnly) sw.Set(RevitUnitHelper.MmToFeet(stubW));
                if (sh != null && !sh.IsReadOnly) sh.Set(RevitUnitHelper.MmToFeet(stubH));
                AutoSheetAndViewManager.StampElementRunTag(stub, runTag, $"Rigid Sub-Branch {stubW:0}x{stubH:0} (Short Flex Guard)");

                doc.Regenerate();
                Level stubLvl = doc.GetElement(levelId) as Level;
                DuctType pDt = doc.GetElement(parentDuct.GetTypeId()) as DuctType;
                bool hasNativeBevel = EnsureBeveledTakeoffIfAvailable(doc, pDt);
                TryConnectTakeoffWith45Bevel(doc, stubLvl, parentDuct, stub, projOnParent, stubW, stubH, hasNativeBevel, runTag);
                return stub;
            }
            catch { return null; }
        }

        /// <summary>
        /// يجهّز PipeType مخصص للحريق ("MEP AUTO BIM - Fire Protection") مضبوط داخله Routing Preferences
        /// لتغطية جميع الأقطار من 1/2" (DN15) حتى 12" (DN300) عبر PrimarySizeCriterion.All()
        /// مع أولوية لفاميليز Tee - Generic / Threaded / Grooved قبل Welded حتى تعمل تيهات 1 بوصة و 1.5 و 2 و 3 و 6 بوصة 100%!
        /// </summary>
        public static PipeType EnsureAllSizeFirePipeType(Document doc, PipeType basePipeType)
        {
            if (doc == null || basePipeType == null) return basePipeType;
            const string dedicatedName = "MEP AUTO BIM - Fire Protection";

            PipeType firePt = new FilteredElementCollector(doc)
                .OfClass(typeof(PipeType))
                .Cast<PipeType>()
                .FirstOrDefault(p0 => string.Equals(p0.Name, dedicatedName, StringComparison.OrdinalIgnoreCase));

            if (firePt == null)
            {
                try { firePt = basePipeType.Duplicate(dedicatedName) as PipeType; }
                catch { firePt = basePipeType; }
            }
            if (firePt == null || firePt.RoutingPreferenceManager == null) return basePipeType;

            try
            {
                var rpm = firePt.RoutingPreferenceManager;

                // 1) ضبط نوع التفريعة المفضل على Tee بأمان تام على جميع نسخ Revit 2020-2027
                try
                {
                    var prop = rpm.GetType().GetProperty("PreferredJunctionType");
                    if (prop != null && prop.CanWrite && prop.PropertyType.IsEnum)
                    {
                        object teeVal = Enum.Parse(prop.PropertyType, "Tee", true);
                        prop.SetValue(rpm, teeVal, null);
                    }
                }
                catch { }

                var allPipeFittings = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PipeFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                // 2) تيهات 1" حتى 12": أولوية لـ Tee - Generic ثم Threaded ثم Grooved ثم Copper/PVC ثم Welded!
                var teeCands = allPipeFittings
                    .Where(fs =>
                        fs.FamilyName.IndexOf("tee", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        fs.FamilyName.IndexOf("wye", StringComparison.OrdinalIgnoreCase) < 0 &&
                        fs.FamilyName.IndexOf("sanitary", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName))
                    .ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Junctions, teeCands, "MEP AUTO BIM All-Size Tee");

                // 3) كيعان 1" حتى 12": أولوية لـ Elbow - Generic ثم Threaded ثم Grooved ثم Welded!
                var elbowCands = allPipeFittings
                    .Where(fs =>
                        fs.FamilyName.IndexOf("elbow", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        fs.FamilyName.IndexOf("45", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName))
                    .ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Elbows, elbowCands, "MEP AUTO BIM All-Size Elbow");

                // 4) مساليب (Reducers / Transitions) لكل الأقطار
                var transCands = allPipeFittings
                    .Where(fs =>
                        fs.FamilyName.IndexOf("transition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        fs.FamilyName.IndexOf("reducer", StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName))
                    .ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Transitions, transCands, "MEP AUTO BIM All-Size Transition");

                // 5) 4-Way Pipe Cross (4y) لكل الأقطار (1" حتى 12"): البحث بالمشروع -> مكتبة Autodesk على القرص -> الفاميلي المدمجة v8!
                var crossCands = allPipeFittings
                    .Where(fs =>
                        fs.FamilyName.IndexOf("cross", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        fs.FamilyName.IndexOf("sanitary", StringComparison.OrdinalIgnoreCase) < 0 &&
                        fs.FamilyName.IndexOf("dwv", StringComparison.OrdinalIgnoreCase) < 0 &&
                        fs.FamilyName.IndexOf("wye", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName))
                    .ToList();

                if (crossCands.Count == 0)
                {
                    FamilySymbol loadedCross = LoadOfficialOrBuiltInPipeCrossSymbol(doc);
                    if (loadedCross != null) crossCands.Add(loadedCross);
                }
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Crosses, crossCands, "MEP AUTO BIM All-Size 4-Way Cross");

                // 6) التأكد أن قواعد المواسير والقطع (بما فيها Crosses) تغطي كل الأقطار (1" حتى 12")!
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Segments);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Junctions);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Crosses);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Elbows);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Transitions);
            }
            catch { }

            return firePt;
        }

        private static int ScorePipeFittingForAllSizes(string famName)
        {
            string n = (famName ?? "").ToLowerInvariant();
            if (n.Contains("generic") && !n.Contains("welded")) return 0; // يدعم كل الأقطار 1/2" - 24" بلا قيود جدول!
            if (n.Contains("threaded") || n.Contains("screwed") || n.Contains("malleable") || n.Contains("mi")) return 1;
            if (n.Contains("grooved") || n.Contains("victaulic")) return 2;
            if (n.Contains("standard") && !n.Contains("welded")) return 3;
            if (n.Contains("copper") || n.Contains("pvc")) return 4;
            if (n.Contains("welded")) return 5; // Welded غالباً يبدأ من 2" أو 2.5" فقط
            return 6;
        }

        private static void PrependAllSizeRules(
            RoutingPreferenceManager rpm,
            RoutingPreferenceRuleGroupType groupType,
            List<FamilySymbol> candidates,
            string desc)
        {
            if (rpm == null || candidates == null || candidates.Count == 0) return;

            var existingPartIds = new HashSet<ElementId>();
            try
            {
                int cnt = rpm.GetNumberOfRules(groupType);
                for (int i = 0; i < cnt; i++)
                {
                    var r = rpm.GetRule(groupType, i);
                    if (r != null && r.MEPPartId != null && r.MEPPartId != ElementId.InvalidElementId)
                        existingPartIds.Add(r.MEPPartId);
                }
            }
            catch { }

            int insertIdx = 0;
            foreach (var fs in candidates.Take(3))
            {
                if (existingPartIds.Contains(fs.Id)) continue;
                try
                {
                    if (!fs.IsActive) fs.Activate();
                    var rule = new RoutingPreferenceRule(fs.Id, desc);
                    rule.AddCriterion(PrimarySizeCriterion.All());
                    rpm.AddRule(groupType, rule, insertIdx);
                    existingPartIds.Add(fs.Id);
                    insertIdx++;
                }
                catch { }
            }
        }

        private static void EnsureExistingRulesCoverAllSizes(
            RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType groupType)
        {
            if (rpm == null) return;
            try
            {
                int cnt = rpm.GetNumberOfRules(groupType);
                for (int i = 0; i < cnt; i++)
                {
                    var r = rpm.GetRule(groupType, i);
                    if (r == null || r.MEPPartId == null || r.MEPPartId == ElementId.InvalidElementId) continue;
                    if (r.NumberOfCriteria == 0)
                    {
                        try { r.AddCriterion(PrimarySizeCriterion.All()); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Ensures a dedicated Chilled Water PipeType ("MEP AUTO BIM - Chilled Water") with full all-size
        /// Tee, Elbow, and Transition rules (DN25 to DN250) for Roof Chiller -> Pump -> AHU CHWS/CHWR piping!
        /// </summary>
        public static PipeType EnsureAllSizeChwPipeType(Document doc)
        {
            if (doc == null) return null;
            const string dedicatedName = "MEP AUTO BIM - Chilled Water";

            var allPts = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().ToList();
            PipeType chwPt = allPts.FirstOrDefault(p0 => string.Equals(p0.Name, dedicatedName, StringComparison.OrdinalIgnoreCase));
            if (chwPt == null)
            {
                PipeType basePt = allPts.FirstOrDefault(p0 => p0.Name.IndexOf("chilled", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? allPts.FirstOrDefault(p0 => p0.Name.IndexOf("standard", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? allPts.FirstOrDefault();
                if (basePt == null) return null;
                try { chwPt = basePt.Duplicate(dedicatedName) as PipeType; }
                catch { chwPt = basePt; }
            }
            if (chwPt == null || chwPt.RoutingPreferenceManager == null) return chwPt;

            try
            {
                var rpm = chwPt.RoutingPreferenceManager;
                try
                {
                    var prop = rpm.GetType().GetProperty("PreferredJunctionType");
                    if (prop != null && prop.CanWrite && prop.PropertyType.IsEnum)
                        prop.SetValue(rpm, Enum.Parse(prop.PropertyType, "Tee", true), null);
                }
                catch { }

                var allPipeFittings = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PipeFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                var teeCands = allPipeFittings
                    .Where(fs => fs.FamilyName.IndexOf("tee", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                 fs.FamilyName.IndexOf("wye", StringComparison.OrdinalIgnoreCase) < 0 &&
                                 fs.FamilyName.IndexOf("sanitary", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName)).ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Junctions, teeCands, "MEP AUTO BIM CHW Tee");

                var elbowCands = allPipeFittings
                    .Where(fs => fs.FamilyName.IndexOf("elbow", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                 fs.FamilyName.IndexOf("45", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName)).ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Elbows, elbowCands, "MEP AUTO BIM CHW Elbow");

                var transCands = allPipeFittings
                    .Where(fs => fs.FamilyName.IndexOf("transition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 fs.FamilyName.IndexOf("reducer", StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(fs => ScorePipeFittingForAllSizes(fs.FamilyName)).ToList();
                PrependAllSizeRules(rpm, RoutingPreferenceRuleGroupType.Transitions, transCands, "MEP AUTO BIM CHW Reducer");

                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Segments);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Junctions);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Elbows);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Transitions);
            }
            catch { }

            return chwPt;
        }

        public static bool HasPipeCrossRule(PipeType pt)
        {
            if (pt == null || pt.RoutingPreferenceManager == null) return false;
            try
            {
                var rpm = pt.RoutingPreferenceManager;
                int cnt = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Crosses);
                for (int i = 0; i < cnt; i++)
                {
                    var r = rpm.GetRule(RoutingPreferenceRuleGroupType.Crosses, i);
                    if (r != null && r.MEPPartId != null && r.MEPPartId != ElementId.InvalidElementId)
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Loads a real 4-Way Pipe Cross family from Autodesk Revit Libraries on disk (2020-2027),
        /// or falls back to our native built-in MepAutoBim_Pipe_Cross_v8.rfa so 4-Way Cross ALWAYS works!
        /// </summary>
        private static FamilySymbol LoadOfficialOrBuiltInPipeCrossSymbol(Document doc)
        {
            if (doc == null) return null;
            try
            {
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                var roots = new List<string>();
                string curVer = doc.Application?.VersionNumber ?? "";
                if (!string.IsNullOrEmpty(curVer))
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {curVer}", "Libraries"));

                string[] years = { "2027", "2026", "2025", "2024", "2023", "2022", "2021", "2020" };
                foreach (string y in years)
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {y}", "Libraries"));

                string[] globs =
                {
                    "*Cross*Generic*.rfa",
                    "*Cross*Threaded*.rfa",
                    "*Cross*Grooved*.rfa",
                    "*Cross*Standard*.rfa",
                    "*Cross*Class*.rfa",
                    "*Pipe*Cross*.rfa",
                    "*Cross*.rfa"
                };

                foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string g in globs)
                    {
                        try
                        {
                            var hits = Directory.GetFiles(root, g, SearchOption.AllDirectories)
                                .Where(p =>
                                {
                                    string low = p.ToLowerInvariant();
                                    return low.Contains("pipe") &&
                                           !low.Contains("duct") && !low.Contains("conduit") &&
                                           !low.Contains("tray") && !low.Contains("sanitary") &&
                                           !low.Contains("dwv") && !low.Contains("wye");
                                })
                                .ToList();

                            if (hits.Count > 0)
                            {
                                if (doc.LoadFamily(hits[0], out Family lf) && lf != null)
                                {
                                    ElementId sid = lf.GetFamilySymbolIds().FirstOrDefault();
                                    if (sid != null && doc.GetElement(sid) is FamilySymbol fs)
                                    {
                                        if (!fs.IsActive) fs.Activate();
                                        return fs;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }

                // Fallback: load our built-in native OST_PipeFitting PartType.Cross family!
                string builtInPath = Mapping.BuiltInStandardFamilyEngine.GetBuiltInPipeCrossRfaPath();
                if (File.Exists(builtInPath))
                {
                    if (doc.LoadFamily(builtInPath, out Family bf) && bf != null)
                    {
                        ElementId sid = bf.GetFamilySymbolIds().FirstOrDefault();
                        if (sid != null && doc.GetElement(sid) is FamilySymbol fs)
                        {
                            if (!fs.IsActive) fs.Activate();
                            return fs;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool IsForbiddenRoundOrNonRectTakeoff(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            return n.Contains("round") || n.Contains("oval") || n.Contains("conical") ||
                   n.Contains("spin") || n.Contains("collar") || n.Contains("spigot") ||
                   n.Contains("saddle") || n.Contains("circular") || n.Contains("cylinder") ||
                   n.Contains("flex") || n.Contains("tee") || n.Contains("wye") ||
                   n.Contains("cross") || n.Contains("transition");
        }

        private static bool IsPureRectangularTakeoff(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (IsForbiddenRoundOrNonRectTakeoff(n)) return false;
            bool isTakeoff = n.Contains("takeoff") || n.Contains("tap") || n.Contains("shoe") || n.Contains("entry");
            return isTakeoff;
        }

        private static bool IsPureRectangularBeveledTakeoff(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (!IsPureRectangularTakeoff(n)) return false;
            return n.Contains("bevel") || n.Contains("45") || n.Contains("shoe") || n.Contains("dovetail");
        }

        /// <summary>
        /// Guarantees that a Rectangular DuctType ALWAYS uses a PURE RECTANGULAR-TO-RECTANGULAR Take-Off
        /// at Rule #0 (NEVER a Round, Conical, Spin-In, or Rectangular-to-Round Takeoff!).
        /// Returns true ONLY if a native 45° Beveled Pure-Rectangular Takeoff is active; otherwise places
        /// a pure Rectangular Takeoff at Rule #0 and returns false so our exact upstream 45° Beveled Shoe is applied!
        /// </summary>
        public static bool EnsureBeveledTakeoffIfAvailable(Document doc, DuctType dt)
        {
            if (doc == null || dt == null || dt.RoutingPreferenceManager == null) return false;
            if (dt.Shape != ConnectorProfileType.Rectangular) return false;

            // Always ensure Rectangular Elbow - Radius is promoted to Rule #0 of Elbows (instead of sharp Mitered Elbow)!
            EnsureRadiusElbowIfAvailable(doc, dt);

            try
            {
                var rpm = dt.RoutingPreferenceManager;

                // Ensure PreferredJunctionType = Tap safely across Revit 2020-2027
                try
                {
                    var prop = rpm.GetType().GetProperty("PreferredJunctionType");
                    if (prop != null && prop.CanWrite && prop.PropertyType.IsEnum)
                    {
                        object tapVal = Enum.Parse(prop.PropertyType, "Tap", true);
                        prop.SetValue(rpm, tapVal, null);
                    }
                }
                catch { }

                // Check if Rule #0 is ALREADY a pure rectangular takeoff (avoid stacking duplicate rules!)
                try
                {
                    if (rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Junctions) > 0)
                    {
                        var r0 = rpm.GetRule(RoutingPreferenceRuleGroupType.Junctions, 0);
                        if (r0 != null && r0.MEPPartId != null && r0.MEPPartId != ElementId.InvalidElementId)
                        {
                            if (doc.GetElement(r0.MEPPartId) is FamilySymbol fs0 && IsPureRectangularBeveledTakeoff(fs0.FamilyName))
                                return true;
                        }
                    }
                }
                catch { }

                var allDuctFittings = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_DuctFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                // 1) Look for PURE Rectangular 45° Beveled Takeoff loaded in project (NO Round / Rect-to-Round / Conical!)
                FamilySymbol beveledRect = allDuctFittings
                    .Where(fs => IsPureRectangularBeveledTakeoff(fs.FamilyName))
                    .OrderByDescending(fs => fs.FamilyName.IndexOf("rect", StringComparison.OrdinalIgnoreCase) >= 0)
                    .FirstOrDefault();

                // 2) If not loaded, search Autodesk Libraries on disk strictly for PURE Rectangular Beveled Takeoff!
                if (beveledRect == null)
                {
                    string diskRfa = FindOfficialPureRectBeveledTakeoffRfaOnDisk(doc);
                    if (!string.IsNullOrEmpty(diskRfa))
                    {
                        try
                        {
                            if (doc.LoadFamily(diskRfa, out Family loadedFam) && loadedFam != null)
                            {
                                ElementId sid = loadedFam.GetFamilySymbolIds().FirstOrDefault();
                                if (sid != null && doc.GetElement(sid) is FamilySymbol lfs && IsPureRectangularTakeoff(lfs.FamilyName))
                                    beveledRect = lfs;
                            }
                        }
                        catch { }
                    }
                }

                if (beveledRect != null)
                {
                    if (!beveledRect.IsActive) beveledRect.Activate();
                    PromoteRuleToTopWithoutDuplicate(rpm, RoutingPreferenceRuleGroupType.Junctions, beveledRect.Id, "MEP AUTO BIM Pure Rect 45° Take-Off");
                    return true;
                }

                // 3) No native beveled rect takeoff -> STILL enforce a PURE RECTANGULAR (non-round) Takeoff at Rule #0
                //    so Rectangular branches NEVER pick a Round / Conical / Spin-In takeoff!
                FamilySymbol pureRectTap = allDuctFittings
                    .Where(fs => IsPureRectangularTakeoff(fs.FamilyName))
                    .OrderByDescending(fs => fs.FamilyName.IndexOf("rect", StringComparison.OrdinalIgnoreCase) >= 0)
                    .FirstOrDefault();

                if (pureRectTap != null)
                {
                    if (!pureRectTap.IsActive) pureRectTap.Activate();
                    PromoteRuleToTopWithoutDuplicate(rpm, RoutingPreferenceRuleGroupType.Junctions, pureRectTap.Id, "MEP AUTO BIM Pure Rect Take-Off");
                }

                return false;
            }
            catch { return false; }
        }

        private static void PromoteRuleToTopWithoutDuplicate(
            RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType groupType, ElementId partId, string desc)
        {
            try
            {
                int cnt = rpm.GetNumberOfRules(groupType);
                if (cnt > 0)
                {
                    var first = rpm.GetRule(groupType, 0);
                    if (first != null && first.MEPPartId == partId) return;
                }
                for (int i = cnt - 1; i >= 0; i--)
                {
                    var r = rpm.GetRule(groupType, i);
                    if (r != null && r.MEPPartId == partId)
                    {
                        try { rpm.RemoveRule(groupType, i); } catch { }
                    }
                }
                var newRule = new RoutingPreferenceRule(partId, desc);
                newRule.AddCriterion(PrimarySizeCriterion.All());
                rpm.AddRule(groupType, newRule, 0);
            }
            catch { }
        }

        private static string FindOfficialPureRectBeveledTakeoffRfaOnDisk(Document doc)
        {
            try
            {
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                var roots = new List<string>();
                string curVer = doc?.Application?.VersionNumber ?? "";
                if (!string.IsNullOrEmpty(curVer))
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {curVer}", "Libraries"));

                string[] years = { "2027", "2026", "2025", "2024", "2023", "2022", "2021", "2020" };
                foreach (string y in years)
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {y}", "Libraries"));

                string[] globs =
                {
                    "*Rectangular*Takeoff*Bevel*.rfa",
                    "*Beveled*Rectangular*Takeoff*.rfa",
                    "*Takeoff*Bevel*Rect*.rfa",
                    "*Rectangular*Takeoff*45*.rfa",
                    "*Rectangular*Shoe*Tap*.rfa"
                };

                foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string g in globs)
                    {
                        try
                        {
                            var hits = Directory.GetFiles(root, g, SearchOption.AllDirectories)
                                .Where(p =>
                                {
                                    string fn = Path.GetFileNameWithoutExtension(p);
                                    return IsPureRectangularBeveledTakeoff(fn);
                                })
                                .ToList();
                            if (hits.Count > 0) return hits[0];
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return "";
        }

        private static bool IsPureRectangularRadiusElbow(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("round") || n.Contains("oval") || n.Contains("miter") ||
                n.Contains("pipe") || n.Contains("conduit") || n.Contains("tray") ||
                n.Contains("tee") || n.Contains("takeoff") || n.Contains("tap") ||
                n.Contains("cross") || n.Contains("transition") || n.Contains("wye"))
                return false;

            return n.Contains("elbow") && (n.Contains("radius") || n.Contains("rad") || n.Contains("curved") || n.Contains("sweep"));
        }

        /// <summary>
        /// Searches loaded families and Autodesk Revit Libraries (2020-2027) for "Rectangular Elbow - Radius"
        /// and promotes it to Rule #0 in RoutingPreferenceRuleGroupType.Elbows (PrimarySizeCriterion.All()),
        /// replacing sharp Mitered Elbows with smooth curved Radius Elbows automatically!
        /// </summary>
        public static bool EnsureRadiusElbowIfAvailable(Document doc, DuctType dt)
        {
            if (doc == null || dt == null || dt.RoutingPreferenceManager == null) return false;
            if (dt.Shape != ConnectorProfileType.Rectangular) return false;

            try
            {
                var rpm = dt.RoutingPreferenceManager;

                // Fast check: if Rule #0 of Elbows is ALREADY a Rectangular Radius Elbow, nothing to do!
                try
                {
                    if (rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Elbows) > 0)
                    {
                        var r0 = rpm.GetRule(RoutingPreferenceRuleGroupType.Elbows, 0);
                        if (r0 != null && r0.MEPPartId != null && r0.MEPPartId != ElementId.InvalidElementId)
                        {
                            if (doc.GetElement(r0.MEPPartId) is FamilySymbol fs0 && IsPureRectangularRadiusElbow(fs0.FamilyName))
                                return true;
                        }
                    }
                }
                catch { }

                // 1) Look for already-loaded Rectangular Radius Elbow in project
                var allDuctFittings = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_DuctFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                FamilySymbol radiusElbow = allDuctFittings
                    .Where(fs => IsPureRectangularRadiusElbow(fs.FamilyName))
                    .OrderByDescending(fs => fs.FamilyName.IndexOf("rect", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ThenBy(fs => fs.FamilyName.IndexOf("1.5", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                    .FirstOrDefault();

                // 2) If not loaded in project, auto-load from Autodesk Revit Libraries on disk (2020-2027)
                if (radiusElbow == null)
                {
                    string diskRfa = FindOfficialRectRadiusElbowRfaOnDisk(doc);
                    if (!string.IsNullOrEmpty(diskRfa))
                    {
                        try
                        {
                            if (doc.LoadFamily(diskRfa, out Family loadedFam) && loadedFam != null)
                            {
                                ElementId sid = loadedFam.GetFamilySymbolIds().FirstOrDefault();
                                if (sid != null && doc.GetElement(sid) is FamilySymbol lfs && IsPureRectangularRadiusElbow(lfs.FamilyName))
                                    radiusElbow = lfs;
                            }
                        }
                        catch { }
                    }
                }

                if (radiusElbow == null) return false;
                if (!radiusElbow.IsActive) radiusElbow.Activate();

                PromoteRuleToTopWithoutDuplicate(rpm, RoutingPreferenceRuleGroupType.Elbows, radiusElbow.Id, "MEP AUTO BIM Rectangular Radius Elbow");
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string FindOfficialRectRadiusElbowRfaOnDisk(Document doc)
        {
            try
            {
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                var roots = new List<string>();
                string curVer = doc?.Application?.VersionNumber ?? "";
                if (!string.IsNullOrEmpty(curVer))
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {curVer}", "Libraries"));

                string[] years = { "2027", "2026", "2025", "2024", "2023", "2022", "2021", "2020" };
                foreach (string y in years)
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {y}", "Libraries"));

                string[] globs =
                {
                    "*Rectangular*Elbow*Radius*.rfa",
                    "*Elbow*Radius*Rect*.rfa",
                    "*M_Rectangular Elbow - Radius*.rfa",
                    "*Rectangular Elbow - Radius*.rfa"
                };

                foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string g in globs)
                    {
                        try
                        {
                            var hits = Directory.GetFiles(root, g, SearchOption.AllDirectories)
                                .Where(p =>
                                {
                                    string fn = Path.GetFileNameWithoutExtension(p);
                                    return IsPureRectangularRadiusElbow(fn);
                                })
                                .OrderBy(p => p.IndexOf("1.5", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                                .ToList();
                            if (hits.Count > 0) return hits[0];
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return "";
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
