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
        /// يربط مخرج التكييف (Diffuser / Grille) بـ Flex Duct ثلاثي الأبعاد حقيقي (8" افتراضي) بمسار منحني ناعم
        /// بنصف قطر انحناء واسع (> 3 أضعاف نصف القطر) حتى يرسمه Revit كأنبوب مرن ثلاثي الأبعاد دائماً وليس كخط رفيع!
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

                XYZ ductDir = (lc.Curve.GetEndPoint(1) - lc.Curve.GetEndPoint(0)).Normalize();
                double clampedDiaMm = Math.Max(150.0, Math.Min(250.0, diaMm)); // 6" to 10" max (never 12"!)
                double diaFt = RevitUnitHelper.MmToFeet(clampedDiaMm);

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
                    // جريلة وسطية: نخرج من الوجه الجانبي للصاج (ناحية الجريلة) بمسافة واضحة حتى لا ينكسر انحناء الفليكسيبل
                    XYZ proj = lc.Curve.Project(termPt)?.XYZPoint ?? lc.Curve.Evaluate(0.5, true);
                    XYZ sideVec = new XYZ(termPt.X - proj.X, termPt.Y - proj.Y, 0.0);
                    if (sideVec.GetLength() < RevitUnitHelper.MmToFeet(50.0))
                        sideVec = new XYZ(-ductDir.Y, ductDir.X, 0.0);
                    sideVec = sideVec.Normalize();

                    Parameter pW = branchDuct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                    double halfW = pW != null && pW.HasValue ? pW.AsDouble() * 0.5 : RevitUnitHelper.MmToFeet(125.0);

                    startPt = new XYZ(proj.X + sideVec.X * halfW, proj.Y + sideVec.Y * halfW, proj.Z);
                    startTan = sideVec;
                }

                // مسافة أفقية ورأسية ناعمة لضمان 3D sweep كامل (بدون أي كسرة حادة تجعل Revit يرسم خطاً فقط!)
                double horiz = Math.Sqrt(Math.Pow(termPt.X - startPt.X, 2) + Math.Pow(termPt.Y - startPt.Y, 2));
                double dz = Math.Max(RevitUnitHelper.MmToFeet(180.0), startPt.Z - termPt.Z);

                XYZ p1 = startPt + startTan * Math.Min(horiz * 0.45, RevitUnitHelper.MmToFeet(280.0));
                p1 = new XYZ(p1.X, p1.Y, startPt.Z - dz * 0.12);

                XYZ p2 = new XYZ(termPt.X, termPt.Y, termPt.Z + Math.Min(dz * 0.58, RevitUnitHelper.MmToFeet(300.0)));
                XYZ endTan = new XYZ(0, 0, -1);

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

                // ضبط القطر القياسي المناسب (6" / 8" / 10") — وليس 12"!
                Parameter pDia = fd.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (pDia != null && !pDia.IsReadOnly)
                    pDia.Set(diaFt);

                AutoSheetAndViewManager.StampElementRunTag(fd, runTag, $"Flex Duct Ø{clampedDiaMm:0}mm → Diffuser");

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

                // 5) التأكد أن قواعد المواسير (Segments) تغطي كل الأقطار (1" حتى 12") بدون حد أدنى يعطّل DN25!
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Segments);
                EnsureExistingRulesCoverAllSizes(rpm, RoutingPreferenceRuleGroupType.Junctions);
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
                try
                {
                    if (!fs.IsActive) fs.Activate();
                    var rule = new RoutingPreferenceRule(fs.Id, desc);
                    rule.AddCriterion(PrimarySizeCriterion.All());
                    rpm.AddRule(groupType, rule, insertIdx);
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
        /// يبحث في المشروع عن فاميلي Take-Off مائلة (45° Beveled / Shoe Tap) ويضبطها كأولوية في DuctType
        /// حتى يظهر الـ Take-Off بشكل هندسي واضح بدلاً من مجرد التقاء صاج على صاج!
        /// </summary>
        public static void EnsureBeveledTakeoffIfAvailable(Document doc, DuctType dt)
        {
            if (doc == null || dt == null || dt.RoutingPreferenceManager == null) return;
            try
            {
                var fittings = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_DuctFitting)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .ToList();

                var beveled = fittings.FirstOrDefault(fs =>
                    (fs.FamilyName.IndexOf("bevel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fs.FamilyName.IndexOf("45", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fs.FamilyName.IndexOf("shoe", StringComparison.OrdinalIgnoreCase) >= 0) &&
                    (fs.FamilyName.IndexOf("tap", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fs.FamilyName.IndexOf("takeoff", StringComparison.OrdinalIgnoreCase) >= 0));

                if (beveled == null) return;

                var rpm = dt.RoutingPreferenceManager;
                var rule = new RoutingPreferenceRule(beveled.Id, "MEP AUTO BIM Beveled Take-Off");
                rpm.AddRule(RoutingPreferenceRuleGroupType.Junctions, rule, 0);
            }
            catch { }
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
