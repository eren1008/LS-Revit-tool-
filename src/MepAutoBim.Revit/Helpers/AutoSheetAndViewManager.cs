using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using MepAutoBim.Core.Models;

namespace MepAutoBim.Revit.Helpers
{
    public enum MepSystemSheetKind
    {
        FireFighting = 0,
        HvacSupply = 1,
        SmokeExtract = 2,
        FireAlarmAndLighting = 3,
        LifeSafety = 4,
        CleanAgentSuppression = 5,
        FullBuildingHvac = 6
    }

    public class DedicatedOutputOptions
    {
        public bool CreateDedicatedFloorPlanAndTemplate { get; set; } = true;
        public bool CreatePerFloor3DViews { get; set; } = true;
        public bool CreatePrintSheet { get; set; } = true;
        public bool IsolateFromBaseArchPlan { get; set; } = true;
        public bool OpenEditablePlanFirst { get; set; } = true;
        public bool DeletePreviousRunsOfSameSystem { get; set; } = false;
        public double FallbackCeilingHeightMm { get; set; } = 3200.0;
        public double MinTopClipOverrideMm { get; set; } = 0.0;
    }

    public class DedicatedFloorOutput
    {
        public long LevelElementId { get; set; }
        public string LevelName { get; set; } = "";
        public ViewPlan BaseArchPlanView { get; set; }
        public ViewPlan DedicatedPlanView { get; set; }
        public string DedicatedPlanViewName { get; set; } = "";
        public View3D Dedicated3DView { get; set; }
        public string Dedicated3DViewName { get; set; } = "";
        public ViewPlan AppliedTemplateView { get; set; }
        public ViewSheet DedicatedSheet { get; set; }
        public string SheetNumber { get; set; } = "";
        public string SheetName { get; set; } = "";
    }

    public class DedicatedRunSession
    {
        public MepSystemSheetKind SystemKind { get; set; }
        public int RunIndex { get; set; }
        public string RunTag { get; set; } = "";
        public bool IsolateFromBaseArchPlan { get; set; } = true;
        public bool OpenEditablePlanFirst { get; set; } = true;
        public string TemplateNameUsed { get; set; } = "";
        public string Template3DNameUsed { get; set; } = "";
        public View3D CombinedMultiFloor3DView { get; set; }
        public string CombinedMultiFloor3DViewName { get; set; } = "";
        public HashSet<long> PreRunMepElementIds { get; } = new HashSet<long>();
        public Dictionary<long, DedicatedFloorOutput> ByLevelId { get; } = new Dictionary<long, DedicatedFloorOutput>();
        public List<ElementId> CreatedElementIds { get; } = new List<ElementId>();
        public List<string> Notes { get; } = new List<string>();

        public ViewSheet FirstSheet => ByLevelId.Values.Select(v0 => v0.DedicatedSheet).FirstOrDefault(s0 => s0 != null);
        public ViewPlan FirstDedicatedPlan => ByLevelId.Values.Select(v0 => v0.DedicatedPlanView).FirstOrDefault(p0 => p0 != null);
        public View3D FirstDedicated3D => ByLevelId.Values.Select(v0 => v0.Dedicated3DView).FirstOrDefault(v0 => v0 != null) ?? CombinedMultiFloor3DView;

        public ViewPlan GetViewForLevel(long levelId, ViewPlan fallback)
        {
            if (ByLevelId.TryGetValue(levelId, out DedicatedFloorOutput o) && o.DedicatedPlanView != null)
                return o.DedicatedPlanView;
            return fallback;
        }

        public string BuildOutputsSummaryBlock()
        {
            var lines = new List<string>();
            var plans = ByLevelId.Values.Where(v0 => !string.IsNullOrEmpty(v0.DedicatedPlanViewName)).Select(v0 => v0.DedicatedPlanViewName).ToList();
            var views3D = ByLevelId.Values.Where(v0 => !string.IsNullOrEmpty(v0.Dedicated3DViewName)).Select(v0 => v0.Dedicated3DViewName).ToList();
            if (!string.IsNullOrEmpty(CombinedMultiFloor3DViewName))
                views3D.Add(CombinedMultiFloor3DViewName);

            if (plans.Count > 0)
                lines.Add("• Dedicated 2D Floor Plans:\n  - " + string.Join("\n  - ", plans));
            if (views3D.Count > 0)
                lines.Add("• Isolated Per-Floor 3D Views:\n  - " + string.Join("\n  - ", views3D));
            if (!string.IsNullOrEmpty(TemplateNameUsed) || !string.IsNullOrEmpty(Template3DNameUsed))
                lines.Add($"• View Templates Applied: {TemplateNameUsed} | {Template3DNameUsed}");
            lines.Add("• Base Architectural Plan: Preserved & isolated with zero MEP clutter.");

            return lines.Count > 0 ? ("\n" + string.Join("\n", lines)) : "";
        }
    }

    /// <summary>
    /// مدير المساقط المنسوخة ومساقط 3D لكل دور والـ View Templates والشيتات المستقلة (v2.0.0):
    /// 1) لكل دور معلّم (Floor 1, Floor 2, Floor 3...) ينشئ تلقائياً:
    ///    • نسخة Duplicate مستقلة من Floor Plan (MEP-FF - Floor 1, MEP-HV - Floor 1...) بـ View Template و Overhead View Range
    ///    • مسقط 3D مستقل ومنعزل مخصص لهذا الدور فقط (3D-FF - Floor 1, 3D-FF - Floor 2, 3D-HV - Floor 1...) بـ Section Box مقصوص بدقة على الدور!
    ///    • شيت طباعة مستقل (FF-101-R01, HV-201-R01...) مع إمكانية تفعيل/إيقاف الشيت مع بقاء النسخ دائماً!
    /// 2) يوسم تلقائياً كل القطع المنشأة (بما فيها Elbows / Tees / Crosses / Takeoffs / Reducers) بوسم التشغيل [MEP_RUN:...]
    /// 3) يعزل المساقط المعمارية الأصلية 100% فلا يتأثر المسقط الأساسي ولا تتراكب عليه الأنظمة أبداً!
    /// </summary>
    public static class AutoSheetAndViewManager
    {
        private static readonly BuiltInCategory[] AllMepFilterCategories =
        {
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_Sprinklers,
            BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves,
            BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_PlumbingFixtures,
            BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_SecurityDevices, BuiltInCategory.OST_ElectricalFixtures,
            BuiltInCategory.OST_Entourage, BuiltInCategory.OST_GenericModel
        };

        public static string GetSystemPrefix(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return "FF";
                case MepSystemSheetKind.HvacSupply: return "HV";
                case MepSystemSheetKind.SmokeExtract: return "SM";
                case MepSystemSheetKind.FireAlarmAndLighting: return "FA";
                case MepSystemSheetKind.LifeSafety: return "LS";
                case MepSystemSheetKind.CleanAgentSuppression: return "GS";
                case MepSystemSheetKind.FullBuildingHvac: return "FP";
                default: return "MEP";
            }
        }

        public static string GetSystemTitle(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return "FIRE FIGHTING";
                case MepSystemSheetKind.HvacSupply: return "HVAC & VENTILATION";
                case MepSystemSheetKind.SmokeExtract: return "SMOKE EXTRACT";
                case MepSystemSheetKind.FireAlarmAndLighting: return "FIRE ALARM & EL";
                case MepSystemSheetKind.LifeSafety: return "LIFE SAFETY";
                case MepSystemSheetKind.CleanAgentSuppression: return "OTHER FIRE SYSTEMS (GAS)";
                case MepSystemSheetKind.FullBuildingHvac: return "FULL PROJECT HVAC";
                default: return "MEP AUTO BIM";
            }
        }

        public static string GetViewTemplateName(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return "MEP_AUTO_TEMPLATE_FIRE";
                case MepSystemSheetKind.HvacSupply: return "MEP_AUTO_TEMPLATE_HVAC";
                case MepSystemSheetKind.SmokeExtract: return "MEP_AUTO_TEMPLATE_SMOKE";
                case MepSystemSheetKind.FireAlarmAndLighting: return "MEP_AUTO_TEMPLATE_ALARM";
                case MepSystemSheetKind.LifeSafety: return "MEP_AUTO_TEMPLATE_LIFESAFETY";
                case MepSystemSheetKind.CleanAgentSuppression: return "MEP_AUTO_TEMPLATE_GAS";
                case MepSystemSheetKind.FullBuildingHvac: return "MEP_AUTO_TEMPLATE_FULLPROJ";
                default: return "MEP_AUTO_TEMPLATE_GENERAL";
            }
        }

        public static string Get3DViewTemplateName(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return "MEP_AUTO_3D_TEMPLATE_FIRE";
                case MepSystemSheetKind.HvacSupply: return "MEP_AUTO_3D_TEMPLATE_HVAC";
                case MepSystemSheetKind.SmokeExtract: return "MEP_AUTO_3D_TEMPLATE_SMOKE";
                case MepSystemSheetKind.FireAlarmAndLighting: return "MEP_AUTO_3D_TEMPLATE_ALARM";
                case MepSystemSheetKind.LifeSafety: return "MEP_AUTO_3D_TEMPLATE_LIFESAFETY";
                case MepSystemSheetKind.CleanAgentSuppression: return "MEP_AUTO_3D_TEMPLATE_GAS";
                case MepSystemSheetKind.FullBuildingHvac: return "MEP_AUTO_3D_TEMPLATE_FULLPROJ";
                default: return "MEP_AUTO_3D_TEMPLATE_GENERAL";
            }
        }

        public static string GetFilterName(MepSystemSheetKind kind) => $"MEP_AUTO_FILTER_{GetSystemPrefix(kind)}";

        public static string FormatRunCommentTag(string runTag) => $"[MEP_RUN:{runTag}]";

        public static void StampElementRunTag(Element el, string runTag, string extraComment = "")
        {
            if (el == null || string.IsNullOrEmpty(runTag)) return;
            try
            {
                Parameter p = el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                if (p != null && !p.IsReadOnly)
                {
                    string marker = FormatRunCommentTag(runTag);
                    string cur = string.IsNullOrWhiteSpace(extraComment) ? (p.AsString() ?? "") : extraComment;
                    if (cur.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0)
                        p.Set(string.IsNullOrWhiteSpace(cur) ? marker : $"{cur} | {marker}");
                    else if (!string.IsNullOrWhiteSpace(extraComment))
                        p.Set(cur);
                }
            }
            catch { }
        }

        public static DedicatedRunSession PrepareDedicatedViewsAndSheets(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            MepSystemSheetKind kind,
            bool deletePreviousRunsOfSameSystem)
        {
            return PrepareDedicatedViewsAndSheets(doc, selectedFloors, kind, new DedicatedOutputOptions
            {
                CreateDedicatedFloorPlanAndTemplate = true,
                CreatePerFloor3DViews = true,
                CreatePrintSheet = true,
                IsolateFromBaseArchPlan = true,
                OpenEditablePlanFirst = true,
                DeletePreviousRunsOfSameSystem = deletePreviousRunsOfSameSystem
            }, scan: null);
        }

        public static DedicatedRunSession PrepareDedicatedViewsAndSheets(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            MepSystemSheetKind kind,
            DedicatedOutputOptions opts,
            ArchScanResult scan = null)
        {
            if (opts == null) opts = new DedicatedOutputOptions();

            string prefix = GetSystemPrefix(kind);
            string title = GetSystemTitle(kind);
            int nextRunNo = ComputeNextRunNumber(doc, prefix);
            string runTag = $"{prefix}-R{nextRunNo:00}";

            var session = new DedicatedRunSession
            {
                SystemKind = kind,
                RunIndex = nextRunNo,
                RunTag = runTag,
                IsolateFromBaseArchPlan = opts.IsolateFromBaseArchPlan,
                OpenEditablePlanFirst = opts.OpenEditablePlanFirst
            };

            // 1) التأكد من وجود فلاتر الأنظمة الـ 5 في المشروع
            var systemFilters = EnsureAllSystemParameterFilters(doc);

            // 2) حذف/تجميع عناصر التشغيلات السابقة لنفس النظام
            var previousSameSystemIds = CollectRunElementsByPrefix(doc, prefix);
            if (opts.DeletePreviousRunsOfSameSystem && previousSameSystemIds.Count > 0)
            {
                try
                {
                    doc.Delete(previousSameSystemIds);
                    previousSameSystemIds.Clear();
                    session.Notes.Add($"Cleaned previous run elements for system ({prefix}) before creating new views.");
                }
                catch { }
            }

            // 3) أخذ لقطة بجميع عناصر MEP الموجودة قبل الرسم (لوسم كل Fittings الجديدة تلقائياً بعد انتهاء الرسم!)
            SnapshotExistingMepElementIds(doc, session.PreRunMepElementIds);

            var allLevelsAsc = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(lv => lv.Elevation)
                .ToList();

            ElementId titleBlockId = ResolveTitleBlockTypeId(doc);
            var existingViewNames = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v0 => v0.Name),
                StringComparer.OrdinalIgnoreCase);
            var existingSheetNums = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s0 => s0.SheetNumber),
                StringComparer.OrdinalIgnoreCase);

            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int floorIdx = 0;

            ViewPlan systemTemplate = null;
            View3D system3DTemplate = null;

            foreach (var fp in orderedFloors)
            {
                floorIdx++;
                ViewPlan basePlan = FindBaseFloorPlan(doc, fp);
                if (basePlan == null)
                {
                    session.Notes.Add($"No base Floor Plan found for level {fp.LevelName} to duplicate.");
                    continue;
                }

                // حماية وعزل المسقط المعماري الأساسي بدون المساس بإعداداته المعمارية
                if (opts.IsolateFromBaseArchPlan)
                    CleanMepClutterFromBaseArchPlan(doc, basePlan, systemFilters);

                // أ) إنشاء Duplicate مستقل من الـ Floor Plan لهذا الدور ولهذا النظام فقط
                ViewPlan dupView = null;
                try
                {
                    ElementId dupId = basePlan.Duplicate(ViewDuplicateOption.Duplicate);
                    dupView = doc.GetElement(dupId) as ViewPlan;
                }
                catch
                {
                    try
                    {
                        ElementId dupId = basePlan.Duplicate(ViewDuplicateOption.WithDetailing);
                        dupView = doc.GetElement(dupId) as ViewPlan;
                    }
                    catch { }
                }

                if (dupView == null)
                {
                    session.Notes.Add($"Could not duplicate Floor Plan for level {fp.LevelName}.");
                    continue;
                }

                string cleanLvl = SanitizeViewName(fp.LevelName);
                string viewName = MakeUniqueName($"MEP-{prefix} - {cleanLvl} [R{nextRunNo:00}]", existingViewNames);
                try { dupView.Name = viewName; } catch { }
                existingViewNames.Add(viewName);

                // ب) ضبط الـ Overhead View Range والـ View Template المستقل للنظام
                double floorTopClipMm = Math.Max(opts.MinTopClipOverrideMm, ComputeOptimalTopClipMm(fp, allLevelsAsc, scan, opts.FallbackCeilingHeightMm));
                ApplyCompleteMepViewSettings(doc, dupView, kind, floorTopClipMm, systemFilters);

                if (systemTemplate == null)
                {
                    systemTemplate = EnsureSystemViewTemplate(doc, dupView, kind, floorTopClipMm, systemFilters);
                    if (systemTemplate != null)
                        session.TemplateNameUsed = systemTemplate.Name;
                }

                if (systemTemplate != null)
                {
                    try { dupView.ViewTemplateId = systemTemplate.Id; } catch { }
                }

                HideElementIdsInView(doc, dupView, previousSameSystemIds);

                // ج) إنشاء 3D View مستقل ومنعزل لهذا الدور تحديداً (3D-FF - Floor 1, 3D-FF - Floor 2, 3D-HV - Floor 1...)!
                View3D floor3D = null;
                string floor3DName = "";
                if (opts.CreatePerFloor3DViews)
                {
                    string desired3D = MakeUniqueName($"3D-{prefix} - {cleanLvl} [R{nextRunNo:00}]", existingViewNames);
                    existingViewNames.Add(desired3D);

                    floor3D = CreateConfiguredIsolated3DView(
                        doc, desired3D, kind, systemFilters, previousSameSystemIds,
                        ref system3DTemplate, out string tpl3DName);

                    if (floor3D != null)
                    {
                        floor3DName = floor3D.Name;
                        if (string.IsNullOrEmpty(session.Template3DNameUsed))
                            session.Template3DNameUsed = tpl3DName;

                        // قصّ Section Box بدقة على هذا الدور فقط (لا يُظهر الدور الأعلى ولا الأسفل!)
                        ApplySingleFloor3DSectionBox(floor3D, fp, allLevelsAsc, scan, opts.FallbackCeilingHeightMm);
                    }
                }

                // د) إنشاء Sheet طباعة مستقل لهذا الدور (مفعّل افتراضياً)
                ViewSheet sheet = null;
                string sheetNum = "";
                string sheetName = $"{title} - {cleanLvl} (Run {nextRunNo:00})";
                if (opts.CreatePrintSheet)
                {
                    try
                    {
                        sheet = ViewSheet.Create(doc, titleBlockId);
                        int baseNum = GetBaseSheetSeries(kind) + floorIdx;
                        sheetNum = MakeUniqueName($"{prefix}-{baseNum:000}-R{nextRunNo:00}", existingSheetNums);
                        existingSheetNums.Add(sheetNum);
                        sheet.SheetNumber = sheetNum;
                        sheet.Name = sheetName;
                    }
                    catch (Exception ex)
                    {
                        session.Notes.Add($"Could not create Sheet for level {fp.LevelName}: {ex.Message}");
                    }
                }

                session.ByLevelId[fp.LevelElementId] = new DedicatedFloorOutput
                {
                    LevelElementId = fp.LevelElementId,
                    LevelName = fp.LevelName,
                    BaseArchPlanView = basePlan,
                    DedicatedPlanView = dupView,
                    DedicatedPlanViewName = dupView.Name,
                    Dedicated3DView = floor3D,
                    Dedicated3DViewName = floor3DName,
                    AppliedTemplateView = systemTemplate,
                    DedicatedSheet = sheet,
                    SheetNumber = sheetNum,
                    SheetName = sheetName
                };
            }

            // هـ) إذا علّم المستخدم أكثر من دور (مثلاً Floor 1 + Floor 2 + Floor 3): نضيف أيضاً 3D مجمّع لكل الأدوار المحددة بجانب 3D كل دور!
            if (opts.CreatePerFloor3DViews && orderedFloors.Count > 1)
            {
                string all3DName = MakeUniqueName($"3D-{prefix} - ALL FLOORS [R{nextRunNo:00}]", existingViewNames);
                existingViewNames.Add(all3DName);
                View3D all3D = CreateConfiguredIsolated3DView(
                    doc, all3DName, kind, systemFilters, previousSameSystemIds,
                    ref system3DTemplate, out string tplAllName);
                if (all3D != null)
                {
                    session.CombinedMultiFloor3DView = all3D;
                    session.CombinedMultiFloor3DViewName = all3D.Name;
                    if (string.IsNullOrEmpty(session.Template3DNameUsed))
                        session.Template3DNameUsed = tplAllName;
                    ApplyMultiFloor3DSectionBox(all3D, orderedFloors, allLevelsAsc, scan, opts.FallbackCeilingHeightMm);
                }
            }

            return session;
        }

        /// <summary>
        /// بعد اكتمال الرسم مباشرةً:
        /// 1) يوسم تلقائياً جميع العناصر والـ Fittings الجديدة (Elbows / Tees / Crosses / Takeoffs / Reducers) بوسم التشغيل [MEP_RUN:...]
        /// 2) يخفيها تماماً من جميع المساقط المعمارية الأصلية للأدوار المحددة حتى يبقى الفيو الأساسي نظيفاً 100%
        /// 3) ينزّل الـ Viewport على الشيت المستقل لكل دور
        /// </summary>
        public static void FinalizeViewportsOnSheets(Document doc, DedicatedRunSession session)
        {
            if (doc == null || session == null) return;

            // 1) وسم كل ما تم إنشاؤه خلال هذه العملية (بما في ذلك جميع القطع Fittings المولّدة آلياً من الريفت!)
            List<ElementId> newRunIds = StampAllNewlyCreatedRunElements(doc, session);

            // 2) عزل كامل للمساقط المعمارية الأصلية على هذه الأدوار
            if (session.IsolateFromBaseArchPlan && newRunIds.Count > 0)
            {
                var affectedLevelIds = new HashSet<long>(session.ByLevelId.Keys);
                var archBasePlans = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .Where(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan && v0.GenLevel != null &&
                                 affectedLevelIds.Contains(RevitUnitHelper.GetIdValue(v0.GenLevel.Id)) &&
                                 !v0.Name.StartsWith("MEP-", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var archPlan in archBasePlans)
                    HideElementIdsInView(doc, archPlan, newRunIds);
            }

            // 3) تنزيل الـ Viewport لكل مسقط منسوخ في وسط الشيت الخاص به
            foreach (var item in session.ByLevelId.Values)
            {
                if (item.DedicatedSheet == null || item.DedicatedPlanView == null) continue;
                try
                {
                    if (!Viewport.CanAddViewToSheet(doc, item.DedicatedSheet.Id, item.DedicatedPlanView.Id))
                        continue;

                    XYZ center = ComputeSheetCenter(doc, item.DedicatedSheet);
                    Viewport.Create(doc, item.DedicatedSheet.Id, item.DedicatedPlanView.Id, center);
                }
                catch (Exception ex)
                {
                    session.Notes.Add($"Could not place Viewport on Sheet {item.SheetNumber}: {ex.Message}");
                }
            }
        }

        public static void ActivateFirstSheet(UIDocument uidoc, DedicatedRunSession session)
        {
            if (uidoc == null || session == null) return;

            View target = session.OpenEditablePlanFirst
                ? ((View)session.FirstDedicatedPlan ?? session.FirstSheet)
                : ((View)session.FirstSheet ?? session.FirstDedicatedPlan);

            if (target == null) return;

            try { uidoc.RequestViewChange(target); }
            catch
            {
                try { uidoc.ActiveView = target; } catch { }
            }
        }

        public static string RepairAllExistingMepViewsAndCleanBasePlans(Document doc)
        {
            if (doc == null) return "No open Revit document.";

            var systemFilters = EnsureAllSystemParameterFilters(doc);
            var allLevelsAsc = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(lv => lv.Elevation)
                .ToList();

            var allPlans = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan && v0.GenLevel != null)
                .ToList();

            int fixedMepPlans = 0;
            int cleanedArchPlans = 0;
            var allAutoRunIds = CollectAllAutoGeneratedMepElements(doc);

            foreach (var vp in allPlans)
            {
                if (TryDetectMepKindFromViewName(vp.Name, out MepSystemSheetKind kind))
                {
                    double topMm = ComputeOptimalTopClipMmForLevel(vp.GenLevel, allLevelsAsc, 3200.0);
                    ApplyCompleteMepViewSettings(doc, vp, kind, topMm, systemFilters);
                    ViewPlan tpl = EnsureSystemViewTemplate(doc, vp, kind, topMm, systemFilters);
                    if (tpl != null)
                    {
                        try { vp.ViewTemplateId = tpl.Id; } catch { }
                    }
                    fixedMepPlans++;
                }
                else
                {
                    CleanMepClutterFromBaseArchPlan(doc, vp, systemFilters);
                    if (allAutoRunIds.Count > 0)
                        HideElementIdsInView(doc, vp, allAutoRunIds);
                    cleanedArchPlans++;
                }
            }

            int fixed3DViews = 0;
            var all3D = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v0 => !v0.IsTemplate)
                .ToList();
            foreach (var v3 in all3D)
            {
                if (TryDetectMepKindFromViewName(v3.Name, out MepSystemSheetKind k3))
                {
                    ApplyCompleteMep3DSettings(doc, v3, k3, systemFilters);
                    View3D t3 = EnsureSystem3DViewTemplate(doc, v3, k3, systemFilters);
                    if (t3 != null)
                    {
                        try { v3.ViewTemplateId = t3.Id; } catch { }
                    }
                    fixed3DViews++;
                }
            }

            OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, null);

            return $"✅ Repair Complete:\n" +
                   $"• MEP Floor Plans updated with View Templates & Overhead View Range: {fixedMepPlans}\n" +
                   $"• Isolated 3D Views updated: {fixed3DViews}\n" +
                   $"• Base Architectural Plans cleaned & isolated: {cleanedArchPlans}";
        }

        /// <summary>
        /// إنشاء أو تحديث مساقط 3D المستقلة لكل دور معلّم ولكل نظام (3D-FF - Floor 1, 3D-FF - Floor 2, 3D-HV - Floor 1...) بضغطة واحدة!
        /// </summary>
        public static string CreateOrUpdateAllMasterIsolated3DViews(
            Document doc, IList<MepFloorPlanItem> selectedFloors, ArchScanResult scan, out View3D firstCreatedOrUpdated)
        {
            firstCreatedOrUpdated = null;
            if (doc == null) return "No open Revit document.";

            var systemFilters = EnsureAllSystemParameterFilters(doc);
            var allLevelsAsc = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(lv => lv.Elevation)
                .ToList();

            var kinds = new[]
            {
                MepSystemSheetKind.FireFighting,
                MepSystemSheetKind.HvacSupply,
                MepSystemSheetKind.SmokeExtract,
                MepSystemSheetKind.FireAlarmAndLighting,
                MepSystemSheetKind.LifeSafety
            };

            var existing3DByName = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v0 => !v0.IsTemplate)
                .GroupBy(v0 => v0.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g0 => g0.Key, g0 => g0.First(), StringComparer.OrdinalIgnoreCase);

            var createdNames = new List<string>();
            var updatedNames = new List<string>();
            var targetFloors = (selectedFloors != null && selectedFloors.Count > 0)
                ? selectedFloors.OrderBy(f0 => f0.ElevationM).ToList()
                : new List<MepFloorPlanItem>();

            foreach (var kind in kinds)
            {
                View3D tpl3D = null;
                string prefix = GetSystemPrefix(kind);

                if (targetFloors.Count > 0)
                {
                    foreach (var fp in targetFloors)
                    {
                        string cleanLvl = SanitizeViewName(fp.LevelName);
                        string perFloorName = $"3D-{prefix} - {cleanLvl}";
                        if (existing3DByName.TryGetValue(perFloorName, out View3D existingV3))
                        {
                            ApplyCompleteMep3DSettings(doc, existingV3, kind, systemFilters);
                            if (tpl3D == null) tpl3D = EnsureSystem3DViewTemplate(doc, existingV3, kind, systemFilters);
                            if (tpl3D != null) { try { existingV3.ViewTemplateId = tpl3D.Id; } catch { } }
                            ApplySingleFloor3DSectionBox(existingV3, fp, allLevelsAsc, scan, 3200.0);
                            updatedNames.Add(perFloorName);
                            if (firstCreatedOrUpdated == null) firstCreatedOrUpdated = existingV3;
                        }
                        else
                        {
                            View3D v3 = CreateConfiguredIsolated3DView(doc, perFloorName, kind, systemFilters, null, ref tpl3D, out _);
                            if (v3 != null)
                            {
                                ApplySingleFloor3DSectionBox(v3, fp, allLevelsAsc, scan, 3200.0);
                                createdNames.Add(v3.Name);
                                if (firstCreatedOrUpdated == null) firstCreatedOrUpdated = v3;
                            }
                        }
                    }
                }
                else
                {
                    string masterName = $"3D-{prefix}";
                    if (existing3DByName.TryGetValue(masterName, out View3D existingV3))
                    {
                        ApplyCompleteMep3DSettings(doc, existingV3, kind, systemFilters);
                        if (tpl3D == null) tpl3D = EnsureSystem3DViewTemplate(doc, existingV3, kind, systemFilters);
                        if (tpl3D != null) { try { existingV3.ViewTemplateId = tpl3D.Id; } catch { } }
                        updatedNames.Add(masterName);
                        if (firstCreatedOrUpdated == null) firstCreatedOrUpdated = existingV3;
                    }
                    else
                    {
                        View3D v3 = CreateConfiguredIsolated3DView(doc, masterName, kind, systemFilters, null, ref tpl3D, out _);
                        if (v3 != null)
                        {
                            createdNames.Add(v3.Name);
                            if (firstCreatedOrUpdated == null) firstCreatedOrUpdated = v3;
                        }
                    }
                }
            }

            string summary = "✅ Per-Floor Isolated 3D Views Ready (Section Box + Translucent Walls + System Colors):";
            if (createdNames.Count > 0) summary += "\n• Created (" + createdNames.Count + "): " + string.Join(" | ", createdNames.Take(12));
            if (updatedNames.Count > 0) summary += "\n• Updated (" + updatedNames.Count + "): " + string.Join(" | ", updatedNames.Take(12));
            return summary;
        }

        // =====================================================================
        // وسم تلقائي لجميع عناصر و Fittings التشغيل الجديد
        // =====================================================================
        private static void SnapshotExistingMepElementIds(Document doc, HashSet<long> targetSet)
        {
            targetSet.Clear();
            if (doc == null) return;
            try
            {
                var ids = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(new List<BuiltInCategory>(AllMepFilterCategories)))
                    .WhereElementIsNotElementType()
                    .ToElementIds();
                foreach (var id in ids)
                    targetSet.Add(RevitUnitHelper.GetIdValue(id));
            }
            catch { }
        }

        private static List<ElementId> StampAllNewlyCreatedRunElements(Document doc, DedicatedRunSession session)
        {
            var newIds = new List<ElementId>();
            if (doc == null || session == null) return newIds;
            try
            {
                var allAfter = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(new List<BuiltInCategory>(AllMepFilterCategories)))
                    .WhereElementIsNotElementType()
                    .ToList();

                foreach (var el in allAfter)
                {
                    long val = RevitUnitHelper.GetIdValue(el.Id);
                    if (!session.PreRunMepElementIds.Contains(val))
                    {
                        StampElementRunTag(el, session.RunTag);
                        newIds.Add(el.Id);
                    }
                }
            }
            catch { }
            return newIds;
        }

        // =====================================================================
        // 3D Views & Per-Floor Section Boxes
        // =====================================================================
        private static View3D CreateConfiguredIsolated3DView(
            Document doc,
            string desiredViewName,
            MepSystemSheetKind kind,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters,
            List<ElementId> previousSameSystemIds,
            ref View3D cachedSystem3DTemplate,
            out string templateNameUsed)
        {
            templateNameUsed = "";
            try
            {
                ViewFamilyType vft3D = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(v0 => v0.ViewFamily == ViewFamily.ThreeDimensional);
                if (vft3D == null) return null;

                View3D v3d = View3D.CreateIsometric(doc, vft3D.Id);
                if (v3d == null) return null;

                try { v3d.Name = desiredViewName; } catch { }

                ApplyCompleteMep3DSettings(doc, v3d, kind, systemFilters);

                if (cachedSystem3DTemplate == null)
                    cachedSystem3DTemplate = EnsureSystem3DViewTemplate(doc, v3d, kind, systemFilters);

                if (cachedSystem3DTemplate != null)
                {
                    templateNameUsed = cachedSystem3DTemplate.Name;
                    try { v3d.ViewTemplateId = cachedSystem3DTemplate.Id; } catch { }
                }

                HideElementIdsInView(doc, v3d, previousSameSystemIds);
                return v3d;
            }
            catch
            {
                return null;
            }
        }

        private static View3D EnsureSystem3DViewTemplate(
            Document doc,
            View3D sampleConfigured3D,
            MepSystemSheetKind kind,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters)
        {
            string tplName = Get3DViewTemplateName(kind);

            View3D tpl = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .FirstOrDefault(v0 => v0.IsTemplate && string.Equals(v0.Name, tplName, StringComparison.OrdinalIgnoreCase));

            if (tpl == null)
            {
                View3D any3DTpl = new FilteredElementCollector(doc)
                    .OfClass(typeof(View3D))
                    .Cast<View3D>()
                    .FirstOrDefault(v0 => v0.IsTemplate && v0.ViewType == ViewType.ThreeD);

                if (any3DTpl != null)
                {
                    try
                    {
                        ElementId dupId = any3DTpl.Duplicate(ViewDuplicateOption.Duplicate);
                        tpl = doc.GetElement(dupId) as View3D;
                        if (tpl != null) tpl.Name = tplName;
                    }
                    catch { tpl = null; }
                }
            }

            if (tpl == null && sampleConfigured3D != null)
            {
                try
                {
                    MethodInfo mi = typeof(View).GetMethod("CreateViewTemplate", Type.EmptyTypes);
                    if (mi != null)
                    {
                        object created = mi.Invoke(sampleConfigured3D, null);
                        if (created is View3D createdTpl && createdTpl.IsTemplate)
                        {
                            tpl = createdTpl;
                            try { tpl.Name = tplName; } catch { }
                        }
                    }
                }
                catch { tpl = null; }
            }

            if (tpl != null)
                ApplyCompleteMep3DSettings(doc, tpl, kind, systemFilters);

            return tpl;
        }

        private static void ApplyCompleteMep3DSettings(
            Document doc,
            View3D view3D,
            MepSystemSheetKind kind,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters)
        {
            if (view3D == null) return;

            if (!view3D.IsTemplate)
            {
                try { view3D.ViewTemplateId = ElementId.InvalidElementId; } catch { }
            }

            try { view3D.DetailLevel = ViewDetailLevel.Fine; } catch { }
            try { view3D.DisplayStyle = DisplayStyle.ShadingWithEdges; } catch { }

            try
            {
                if (kind == MepSystemSheetKind.FireAlarmAndLighting)
                    view3D.Discipline = ViewDiscipline.Electrical;
                else if (kind == MepSystemSheetKind.LifeSafety)
                    view3D.Discipline = ViewDiscipline.Coordination;
                else
                    view3D.Discipline = ViewDiscipline.Mechanical;
            }
            catch { }

            GetSystemCategories(kind, out BuiltInCategory[] showCats, out BuiltInCategory[] hideCats, out Color systemColor);

            foreach (BuiltInCategory bic in showCats)
            {
                try
                {
                    ElementId catId = new ElementId(bic);
                    if (view3D.CanCategoryBeHidden(catId))
                        view3D.SetCategoryHidden(catId, false);
                }
                catch { }
            }

            var extraHideIn3D = new List<BuiltInCategory>(hideCats)
            {
                BuiltInCategory.OST_Ceilings,
                BuiltInCategory.OST_Roofs
            };
            foreach (BuiltInCategory bic in extraHideIn3D)
            {
                try
                {
                    ElementId catId = new ElementId(bic);
                    if (view3D.CanCategoryBeHidden(catId))
                        view3D.SetCategoryHidden(catId, true);
                }
                catch { }
            }

            try
            {
                var archOgs = new OverrideGraphicSettings();
                archOgs.SetHalftone(true);
                archOgs.SetSurfaceTransparency(72);

                BuiltInCategory[] archCats =
                {
                    BuiltInCategory.OST_Walls,
                    BuiltInCategory.OST_Floors,
                    BuiltInCategory.OST_StructuralFraming,
                    BuiltInCategory.OST_Columns,
                    BuiltInCategory.OST_StructuralColumns
                };
                foreach (BuiltInCategory aCat in archCats)
                {
                    try { view3D.SetCategoryOverrides(new ElementId(aCat), archOgs); } catch { }
                }
            }
            catch { }

            if (systemFilters != null && systemFilters.Count > 0)
            {
                var existingFilterIds = new HashSet<ElementId>(view3D.GetFilters());
                foreach (var kv in systemFilters)
                {
                    ParameterFilterElement pfe = kv.Value;
                    if (pfe == null) continue;
                    try
                    {
                        if (!existingFilterIds.Contains(pfe.Id))
                            view3D.AddFilter(pfe.Id);

                        bool isMySystem = (kv.Key == kind);
                        view3D.SetFilterVisibility(pfe.Id, isMySystem);

                        if (isMySystem)
                        {
                            var ogs = new OverrideGraphicSettings();
                            ogs.SetProjectionLineColor(systemColor);
                            ogs.SetCutLineColor(systemColor);
                            ogs.SetProjectionLineWeight(4);
                            view3D.SetFilterOverrides(pfe.Id, ogs);
                        }
                    }
                    catch { }
                }
            }

            if (kind == MepSystemSheetKind.HvacSupply || kind == MepSystemSheetKind.FullBuildingHvac)
                ApplyDistinctSupplyReturnColorFilters(doc, view3D, includeSolidSurfaceFill: true);
        }

        /// <summary>
        /// يقصّ Section Box بدقة عالية على دور واحد فقط (من أسفل بلاطة الدور بـ 250 مم حتى أسفل بلاطة الدور الأعلى بـ 100 مم)
        /// حتى يظهر فيو 3D-FF - Floor 1 الدور الأول فقط، وفيو 3D-FF - Floor 2 الدور الثاني فقط!
        /// </summary>
        private static void ApplySingleFloor3DSectionBox(
            View3D v3d, MepFloorPlanItem fp, List<Level> allLevelsAsc, ArchScanResult scan, double fallbackCeilMm)
        {
            if (v3d == null || fp == null) return;
            try
            {
                if (!ComputePlanFootprintBoundsMm(scan, fp.LevelElementId, out double minXMm, out double minYMm, out double maxXMm, out double maxYMm, out double maxCeilMm))
                    return;

                if (maxCeilMm < 2000.0) maxCeilMm = fallbackCeilMm;
                double curElevMm = fp.ElevationM * 1000.0;
                double minZMm = curElevMm - 250.0;

                Level nextLvl = allLevelsAsc?.FirstOrDefault(lv => RevitUnitHelper.FeetToMm(lv.Elevation) > curElevMm + 1800.0);
                double maxZMm = nextLvl != null
                    ? (RevitUnitHelper.FeetToMm(nextLvl.Elevation) - 100.0)
                    : (curElevMm + maxCeilMm + 1600.0);

                if (maxZMm <= minZMm + 1500.0) maxZMm = curElevMm + maxCeilMm + 1600.0;

                double padMm = 2000.0;
                var bb = new BoundingBoxXYZ
                {
                    Min = new XYZ(RevitUnitHelper.MmToFeet(minXMm - padMm), RevitUnitHelper.MmToFeet(minYMm - padMm), RevitUnitHelper.MmToFeet(minZMm)),
                    Max = new XYZ(RevitUnitHelper.MmToFeet(maxXMm + padMm), RevitUnitHelper.MmToFeet(maxYMm + padMm), RevitUnitHelper.MmToFeet(maxZMm))
                };
                v3d.IsSectionBoxActive = true;
                v3d.SetSectionBox(bb);
            }
            catch { }
        }

        private static void ApplyMultiFloor3DSectionBox(
            View3D v3d, IList<MepFloorPlanItem> orderedFloors, List<Level> allLevelsAsc, ArchScanResult scan, double fallbackCeilMm)
        {
            if (v3d == null || orderedFloors == null || orderedFloors.Count == 0) return;
            try
            {
                if (!ComputePlanFootprintBoundsMm(scan, null, out double minXMm, out double minYMm, out double maxXMm, out double maxYMm, out double maxCeilMm))
                    return;

                if (maxCeilMm < 2000.0) maxCeilMm = fallbackCeilMm;
                double lowElevMm = orderedFloors.Min(f0 => f0.ElevationM) * 1000.0;
                double topElevMm = orderedFloors.Max(f0 => f0.ElevationM) * 1000.0;

                Level aboveTop = allLevelsAsc?.FirstOrDefault(lv => RevitUnitHelper.FeetToMm(lv.Elevation) > topElevMm + 1800.0);
                double maxZMm = aboveTop != null
                    ? (RevitUnitHelper.FeetToMm(aboveTop.Elevation) - 100.0)
                    : (topElevMm + maxCeilMm + 1600.0);

                double padMm = 2400.0;
                var bb = new BoundingBoxXYZ
                {
                    Min = new XYZ(RevitUnitHelper.MmToFeet(minXMm - padMm), RevitUnitHelper.MmToFeet(minYMm - padMm), RevitUnitHelper.MmToFeet(lowElevMm - 350.0)),
                    Max = new XYZ(RevitUnitHelper.MmToFeet(maxXMm + padMm), RevitUnitHelper.MmToFeet(maxYMm + padMm), RevitUnitHelper.MmToFeet(maxZMm))
                };
                v3d.IsSectionBoxActive = true;
                v3d.SetSectionBox(bb);
            }
            catch { }
        }

        private static bool ComputePlanFootprintBoundsMm(
            ArchScanResult scan, long? specificLevelId,
            out double minXMm, out double minYMm, out double maxXMm, out double maxYMm, out double maxCeilMm)
        {
            minXMm = double.MaxValue; minYMm = double.MaxValue;
            maxXMm = double.MinValue; maxYMm = double.MinValue;
            maxCeilMm = 0.0;
            if (scan == null || scan.Rooms == null || scan.Rooms.Count == 0) return false;

            var rooms = specificLevelId.HasValue
                ? scan.Rooms.Where(r0 => r0.LevelElementId == specificLevelId.Value).ToList()
                : scan.Rooms.ToList();
            if (rooms.Count == 0) rooms = scan.Rooms.ToList();

            int used = 0;
            foreach (var rm in rooms)
            {
                if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;
                rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                if (x1 < minXMm) minXMm = x1;
                if (y1 < minYMm) minYMm = y1;
                if (x2 > maxXMm) maxXMm = x2;
                if (y2 > maxYMm) maxYMm = y2;
                if (rm.CeilingHeightMm > maxCeilMm) maxCeilMm = rm.CeilingHeightMm;
                used++;
            }
            return used > 0 && maxXMm > minXMm && maxYMm > minYMm;
        }

        // =====================================================================
        // Floor Plan View Templates & Overhead View Range
        // =====================================================================
        private static ViewPlan EnsureSystemViewTemplate(
            Document doc,
            ViewPlan sampleConfiguredView,
            MepSystemSheetKind kind,
            double topClipMm,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters)
        {
            string tplName = GetViewTemplateName(kind);

            ViewPlan tpl = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .FirstOrDefault(v0 => v0.IsTemplate && string.Equals(v0.Name, tplName, StringComparison.OrdinalIgnoreCase));

            if (tpl == null)
            {
                ViewPlan anyFloorTpl = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .FirstOrDefault(v0 => v0.IsTemplate && v0.ViewType == ViewType.FloorPlan);

                if (anyFloorTpl != null)
                {
                    try
                    {
                        ElementId dupTplId = anyFloorTpl.Duplicate(ViewDuplicateOption.Duplicate);
                        tpl = doc.GetElement(dupTplId) as ViewPlan;
                        if (tpl != null) tpl.Name = tplName;
                    }
                    catch { tpl = null; }
                }
            }

            if (tpl == null && sampleConfiguredView != null)
            {
                try
                {
                    MethodInfo mi = typeof(View).GetMethod("CreateViewTemplate", Type.EmptyTypes);
                    if (mi != null)
                    {
                        object created = mi.Invoke(sampleConfiguredView, null);
                        if (created is ViewPlan createdTpl && createdTpl.IsTemplate)
                        {
                            tpl = createdTpl;
                            try { tpl.Name = tplName; } catch { }
                        }
                    }
                }
                catch { tpl = null; }
            }

            if (tpl != null)
                ApplyCompleteMepViewSettings(doc, tpl, kind, topClipMm, systemFilters);

            return tpl;
        }

        private static void ApplyCompleteMepViewSettings(
            Document doc,
            ViewPlan view,
            MepSystemSheetKind kind,
            double topClipMm,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters)
        {
            if (view == null) return;

            if (!view.IsTemplate)
            {
                try { view.ViewTemplateId = ElementId.InvalidElementId; } catch { }
            }

            try { view.DetailLevel = ViewDetailLevel.Fine; } catch { }

            try
            {
                if (kind == MepSystemSheetKind.FireAlarmAndLighting)
                    view.Discipline = ViewDiscipline.Electrical;
                else if (kind == MepSystemSheetKind.LifeSafety)
                    view.Discipline = ViewDiscipline.Coordination;
                else
                    view.Discipline = ViewDiscipline.Mechanical;
            }
            catch { }

            try
            {
                PlanViewRange vr = view.GetViewRange();
                double safeTopMm = Math.Max(3900.0, topClipMm);
                double safeCutMm = Math.Min(1500.0, safeTopMm - 500.0);

                vr.SetLevelId(PlanViewPlane.TopClipPlane, PlanViewRange.Current);
                vr.SetOffset(PlanViewPlane.TopClipPlane, RevitUnitHelper.MmToFeet(safeTopMm));

                vr.SetLevelId(PlanViewPlane.CutPlane, PlanViewRange.Current);
                vr.SetOffset(PlanViewPlane.CutPlane, RevitUnitHelper.MmToFeet(safeCutMm));

                vr.SetLevelId(PlanViewPlane.BottomClipPlane, PlanViewRange.Current);
                vr.SetOffset(PlanViewPlane.BottomClipPlane, 0.0);

                vr.SetLevelId(PlanViewPlane.ViewDepthPlane, PlanViewRange.Current);
                vr.SetOffset(PlanViewPlane.ViewDepthPlane, RevitUnitHelper.MmToFeet(-300.0));

                view.SetViewRange(vr);
            }
            catch { }

            GetSystemCategories(kind, out BuiltInCategory[] showCats, out BuiltInCategory[] hideCats, out Color systemColor);

            foreach (BuiltInCategory bic in showCats)
            {
                try
                {
                    ElementId catId = new ElementId(bic);
                    if (view.CanCategoryBeHidden(catId))
                        view.SetCategoryHidden(catId, false);
                }
                catch { }
            }

            foreach (BuiltInCategory bic in hideCats)
            {
                try
                {
                    ElementId catId = new ElementId(bic);
                    if (view.CanCategoryBeHidden(catId))
                        view.SetCategoryHidden(catId, true);
                }
                catch { }
            }

            if (systemFilters != null && systemFilters.Count > 0)
            {
                var existingFilterIds = new HashSet<ElementId>(view.GetFilters());
                foreach (var kv in systemFilters)
                {
                    ParameterFilterElement pfe = kv.Value;
                    if (pfe == null) continue;
                    try
                    {
                        if (!existingFilterIds.Contains(pfe.Id))
                            view.AddFilter(pfe.Id);

                        bool isMySystem = (kv.Key == kind);
                        view.SetFilterVisibility(pfe.Id, isMySystem);

                        if (isMySystem)
                        {
                            var ogs = new OverrideGraphicSettings();
                            ogs.SetProjectionLineColor(systemColor);
                            ogs.SetCutLineColor(systemColor);
                            ogs.SetProjectionLineWeight(4);
                            view.SetFilterOverrides(pfe.Id, ogs);
                        }
                    }
                    catch { }
                }
            }

            if (kind == MepSystemSheetKind.HvacSupply || kind == MepSystemSheetKind.FullBuildingHvac)
                ApplyDistinctSupplyReturnColorFilters(doc, view, includeSolidSurfaceFill: false);
        }

        /// <summary>
        /// Adds dedicated Supply Air (Blue) and Return Air (Magenta/Pink) System-Classification View Filters
        /// so Return ducts, risers, fittings, flex ducts, and grilles ALWAYS render in distinct Magenta/Pink instead of Blue!
        /// </summary>
        private static void ApplyDistinctSupplyReturnColorFilters(Document doc, View targetView, bool includeSolidSurfaceFill)
        {
            if (doc == null || targetView == null) return;
            try
            {
                var hvacCatIds = new List<ElementId>
                {
                    new ElementId(BuiltInCategory.OST_DuctCurves),
                    new ElementId(BuiltInCategory.OST_DuctFitting),
                    new ElementId(BuiltInCategory.OST_DuctAccessory),
                    new ElementId(BuiltInCategory.OST_DuctTerminal),
                    new ElementId(BuiltInCategory.OST_FlexDuctCurves)
                };
                ElementId sysClassParamId = new ElementId(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);

                ParameterFilterElement supFilter = EnsureClassificationColorFilter(doc, "MEP_AUTO_COLOR_HVAC_SUPPLY", "Supply Air", hvacCatIds, sysClassParamId);
                ParameterFilterElement retFilter = EnsureClassificationColorFilter(doc, "MEP_AUTO_COLOR_HVAC_RETURN", "Return Air", hvacCatIds, sysClassParamId);

                ElementId solidFillId = ElementId.InvalidElementId;
                if (includeSolidSurfaceFill)
                {
                    FillPatternElement solidPat = new FilteredElementCollector(doc)
                        .OfClass(typeof(FillPatternElement))
                        .Cast<FillPatternElement>()
                        .FirstOrDefault(fp =>
                        {
                            try { return fp.GetFillPattern().IsSolidFill; }
                            catch { return false; }
                        });
                    if (solidPat != null) solidFillId = solidPat.Id;
                }

                var existingIds = new HashSet<ElementId>(targetView.GetFilters());

                if (supFilter != null)
                {
                    if (!existingIds.Contains(supFilter.Id)) targetView.AddFilter(supFilter.Id);
                    targetView.SetFilterVisibility(supFilter.Id, true);
                    var ogsSup = new OverrideGraphicSettings();
                    var blueCol = new Color(18, 130, 225);
                    ogsSup.SetProjectionLineColor(blueCol);
                    ogsSup.SetCutLineColor(blueCol);
                    ogsSup.SetProjectionLineWeight(4);
                    if (includeSolidSurfaceFill && solidFillId != ElementId.InvalidElementId)
                    {
                        ogsSup.SetSurfaceForegroundPatternId(solidFillId);
                        ogsSup.SetSurfaceForegroundPatternColor(new Color(45, 152, 235));
                    }
                    targetView.SetFilterOverrides(supFilter.Id, ogsSup);
                }

                if (retFilter != null)
                {
                    if (!existingIds.Contains(retFilter.Id)) targetView.AddFilter(retFilter.Id);
                    targetView.SetFilterVisibility(retFilter.Id, true);
                    var ogsRet = new OverrideGraphicSettings();
                    var magCol = new Color(218, 48, 152);
                    ogsRet.SetProjectionLineColor(magCol);
                    ogsRet.SetCutLineColor(magCol);
                    ogsRet.SetProjectionLineWeight(4);
                    if (includeSolidSurfaceFill && solidFillId != ElementId.InvalidElementId)
                    {
                        ogsRet.SetSurfaceForegroundPatternId(solidFillId);
                        ogsRet.SetSurfaceForegroundPatternColor(new Color(224, 62, 162));
                    }
                    targetView.SetFilterOverrides(retFilter.Id, ogsRet);
                }
            }
            catch { }
        }

        private static ParameterFilterElement EnsureClassificationColorFilter(
            Document doc, string filterName, string classificationToken, IList<ElementId> catIds, ElementId paramId)
        {
            var existing = new FilteredElementCollector(doc)
                .OfClass(typeof(ParameterFilterElement))
                .Cast<ParameterFilterElement>()
                .FirstOrDefault(f0 => string.Equals(f0.Name, filterName, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            try
            {
                FilterRule rule = CreateContainsRuleSafe(paramId, classificationToken);
                var elemFilter = new ElementParameterFilter(rule);
                return ParameterFilterElement.Create(doc, filterName, catIds, elemFilter);
            }
            catch
            {
                return null;
            }
        }

        private static void CleanMepClutterFromBaseArchPlan(
            Document doc,
            ViewPlan basePlan,
            Dictionary<MepSystemSheetKind, ParameterFilterElement> systemFilters)
        {
            if (basePlan == null || systemFilters == null) return;
            try
            {
                var existing = new HashSet<ElementId>(basePlan.GetFilters());
                foreach (var kv in systemFilters)
                {
                    ParameterFilterElement pfe = kv.Value;
                    if (pfe == null) continue;
                    try
                    {
                        if (!existing.Contains(pfe.Id))
                            basePlan.AddFilter(pfe.Id);
                        basePlan.SetFilterVisibility(pfe.Id, false);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static Dictionary<MepSystemSheetKind, ParameterFilterElement> EnsureAllSystemParameterFilters(Document doc)
        {
            var dict = new Dictionary<MepSystemSheetKind, ParameterFilterElement>();
            if (doc == null) return dict;

            var catIds = new List<ElementId>();
            foreach (BuiltInCategory bic in AllMepFilterCategories)
                catIds.Add(new ElementId(bic));

            var existingByName = new FilteredElementCollector(doc)
                .OfClass(typeof(ParameterFilterElement))
                .Cast<ParameterFilterElement>()
                .GroupBy(f0 => f0.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g0 => g0.Key, g0 => g0.First(), StringComparer.OrdinalIgnoreCase);

            ElementId commentsParamId = new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);

            foreach (MepSystemSheetKind kind in (MepSystemSheetKind[])Enum.GetValues(typeof(MepSystemSheetKind)))
            {
                string fName = GetFilterName(kind);
                if (existingByName.TryGetValue(fName, out ParameterFilterElement found))
                {
                    dict[kind] = found;
                    continue;
                }

                try
                {
                    string token = $"[MEP_RUN:{GetSystemPrefix(kind)}-";
                    FilterRule rule = CreateContainsRuleSafe(commentsParamId, token);
                    var elemFilter = new ElementParameterFilter(rule);
                    ParameterFilterElement created = ParameterFilterElement.Create(doc, fName, catIds, elemFilter);
                    if (created != null) dict[kind] = created;
                }
                catch { }
            }

            return dict;
        }

        private static FilterRule CreateContainsRuleSafe(ElementId paramId, string value)
        {
#if REVIT2023_OR_GREATER
            return ParameterFilterRuleFactory.CreateContainsRule(paramId, value);
#else
            return ParameterFilterRuleFactory.CreateContainsRule(paramId, value, false);
#endif
        }

        private static void GetSystemCategories(
            MepSystemSheetKind kind,
            out BuiltInCategory[] showCats,
            out BuiltInCategory[] hideCats,
            out Color systemColor)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting:
                    systemColor = new Color(215, 25, 25);
                    showCats = new[]
                    {
                        BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_MechanicalEquipment,
                        BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves,
                        BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures
                    };
                    break;

                case MepSystemSheetKind.HvacSupply:
                    systemColor = new Color(18, 120, 215);
                    showCats = new[]
                    {
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_MechanicalEquipment,
                        BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
                        BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures
                    };
                    break;

                case MepSystemSheetKind.SmokeExtract:
                    systemColor = new Color(16, 155, 130);
                    showCats = new[]
                    {
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_MechanicalEquipment,
                        BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
                        BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures
                    };
                    break;

                case MepSystemSheetKind.FireAlarmAndLighting:
                    systemColor = new Color(210, 35, 95);
                    showCats = new[]
                    {
                        BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_SecurityDevices,
                        BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory
                    };
                    break;

                case MepSystemSheetKind.CleanAgentSuppression:
                    systemColor = new Color(185, 45, 195); // بنفسجي مميز لأنظمة الغاز (CO2 / FM-200 / Novec 1230)
                    showCats = new[]
                    {
                        BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_SpecialityEquipment,
                        BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves,
                        BuiltInCategory.OST_LightingFixtures
                    };
                    break;

                case MepSystemSheetKind.FullBuildingHvac:
                    systemColor = new Color(18, 128, 210); // Full Building Coordinated HVAC (Ducts + CHW Pipes + Roof Plant!)
                    showCats = new[]
                    {
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
                        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_MechanicalEquipment,
                        BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory,
                        BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures
                    };
                    break;

                default:
                    systemColor = new Color(20, 165, 80);
                    showCats = new[]
                    {
                        BuiltInCategory.OST_Entourage, BuiltInCategory.OST_GenericModel,
                        BuiltInCategory.OST_Lines, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_TextNotes
                    };
                    hideCats = new[]
                    {
                        BuiltInCategory.OST_Ceilings,
                        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctTerminal,
                        BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves,
                        BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_FireAlarmDevices
                    };
                    break;
            }
        }

        private static double ComputeOptimalTopClipMm(
            MepFloorPlanItem fp, List<Level> allLevelsAsc, ArchScanResult scan, double fallbackCeilMm)
        {
            double ceilMm = fallbackCeilMm;
            if (scan != null)
            {
                var lRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                if (lRooms.Count > 0) ceilMm = lRooms.Max(r0 => r0.CeilingHeightMm);
            }

            double curElevMm = fp.ElevationM * 1000.0;
            Level nextLvl = allLevelsAsc.FirstOrDefault(lv => RevitUnitHelper.FeetToMm(lv.Elevation) > curElevMm + 1800.0);
            if (nextLvl != null)
            {
                double storyHeightMm = RevitUnitHelper.FeetToMm(nextLvl.Elevation) - curElevMm;
                return Math.Max(ceilMm + 1050.0, Math.Min(storyHeightMm - 100.0, ceilMm + 1800.0));
            }
            return Math.Max(5200.0, ceilMm + 2000.0);
        }

        private static double ComputeOptimalTopClipMmForLevel(Level lvl, List<Level> allLevelsAsc, double fallbackCeilMm)
        {
            if (lvl == null) return 5200.0;
            double curElevMm = RevitUnitHelper.FeetToMm(lvl.Elevation);
            Level nextLvl = allLevelsAsc.FirstOrDefault(lv => RevitUnitHelper.FeetToMm(lv.Elevation) > curElevMm + 1800.0);
            if (nextLvl != null)
            {
                double storyH = RevitUnitHelper.FeetToMm(nextLvl.Elevation) - curElevMm;
                return Math.Max(fallbackCeilMm + 1050.0, Math.Min(storyH - 100.0, fallbackCeilMm + 1800.0));
            }
            return Math.Max(5200.0, fallbackCeilMm + 2000.0);
        }

        private static bool TryDetectMepKindFromViewName(string name, out MepSystemSheetKind kind)
        {
            kind = MepSystemSheetKind.FireFighting;
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name.StartsWith("MEP-FF", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-FF", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.FireFighting; return true; }
            if (name.StartsWith("MEP-HV", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-HV", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.HvacSupply; return true; }
            if (name.StartsWith("MEP-SM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-SM", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.SmokeExtract; return true; }
            if (name.StartsWith("MEP-FA", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-FA", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.FireAlarmAndLighting; return true; }
            if (name.StartsWith("MEP-LS", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-LS", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.LifeSafety; return true; }
            if (name.StartsWith("MEP-GS", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-GS", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.CleanAgentSuppression; return true; }
            if (name.StartsWith("MEP-FP", StringComparison.OrdinalIgnoreCase) || name.StartsWith("3D-FP", StringComparison.OrdinalIgnoreCase)) { kind = MepSystemSheetKind.FullBuildingHvac; return true; }
            return false;
        }

        private static void HideElementIdsInView(Document doc, View view, List<ElementId> ids)
        {
            if (doc == null || view == null || ids == null || ids.Count == 0) return;
            var validToHide = new List<ElementId>();
            foreach (var id in ids)
            {
                try
                {
                    Element el = doc.GetElement(id);
                    if (el != null && el.CanBeHidden(view))
                        validToHide.Add(id);
                }
                catch { }
            }
            if (validToHide.Count > 0)
            {
                try { view.HideElements(validToHide); } catch { }
            }
        }

        private static List<ElementId> CollectRunElementsByPrefix(Document doc, string systemPrefix) =>
            CollectElementsWithCommentToken(doc, $"[MEP_RUN:{systemPrefix}-R");

        private static List<ElementId> CollectAllAutoGeneratedMepElements(Document doc) =>
            CollectElementsWithCommentToken(doc, "[MEP_RUN:");

        private static List<ElementId> CollectElementsWithCommentToken(Document doc, string token)
        {
            var ids = new List<ElementId>();
            if (doc == null || string.IsNullOrEmpty(token)) return ids;
            try
            {
                var all = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(new List<BuiltInCategory>(AllMepFilterCategories)))
                    .WhereElementIsNotElementType()
                    .ToList();

                foreach (var el in all)
                {
                    Parameter pc = el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    string val = pc != null && pc.HasValue ? (pc.AsString() ?? "") : "";
                    if (val.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        ids.Add(el.Id);
                }
            }
            catch { }
            return ids;
        }

        private static int ComputeNextRunNumber(Document doc, string prefix)
        {
            int maxRun = 0;
            var rx = new Regex($@"{Regex.Escape(prefix)}[^R]*R(\d+)", RegexOptions.IgnoreCase);
            foreach (var sh in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                var m = rx.Match(sh.SheetNumber ?? "");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int r) && r > maxRun) maxRun = r;
            }
            foreach (var vp in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>())
            {
                var m = rx.Match(vp.Name ?? "");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int r) && r > maxRun) maxRun = r;
            }
            return maxRun + 1;
        }

        private static ViewPlan FindBaseFloorPlan(Document doc, MepFloorPlanItem fp)
        {
            if (fp.FloorPlanViewId > 0)
            {
                if (doc.GetElement(RevitUnitHelper.MakeId(fp.FloorPlanViewId)) is ViewPlan vp &&
                    !vp.IsTemplate &&
                    !vp.Name.StartsWith("MEP-", StringComparison.OrdinalIgnoreCase))
                    return vp;
            }

            var plans = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan && v0.GenLevel != null)
                .ToList();

            var match = plans.FirstOrDefault(v0 =>
                RevitUnitHelper.GetIdValue(v0.GenLevel.Id) == fp.LevelElementId &&
                !v0.Name.StartsWith("MEP-", StringComparison.OrdinalIgnoreCase));
            return match ?? plans.FirstOrDefault(v0 => RevitUnitHelper.GetIdValue(v0.GenLevel.Id) == fp.LevelElementId) ?? doc.ActiveView as ViewPlan;
        }

        private static ElementId ResolveTitleBlockTypeId(Document doc)
        {
            var tbs = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .ToList();
            if (tbs.Count == 0) return ElementId.InvalidElementId;

            var pref = tbs.FirstOrDefault(t0 =>
                t0.FamilyName.IndexOf("A1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t0.Name.IndexOf("A1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t0.FamilyName.IndexOf("A0", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t0.FamilyName.IndexOf("E1", StringComparison.OrdinalIgnoreCase) >= 0);
            return (pref ?? tbs[0]).Id;
        }

        private static XYZ ComputeSheetCenter(Document doc, ViewSheet sheet)
        {
            try
            {
                var tb = new FilteredElementCollector(doc, sheet.Id)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsNotElementType()
                    .FirstOrDefault();
                if (tb != null)
                {
                    BoundingBoxXYZ bb = tb.get_BoundingBox(sheet);
                    if (bb != null)
                        return new XYZ((bb.Min.X + bb.Max.X) * 0.48, (bb.Min.Y + bb.Max.Y) * 0.52, 0.0);
                }
            }
            catch { }
            return new XYZ(1.4, 1.0, 0.0);
        }

        private static int GetBaseSheetSeries(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return 100;
                case MepSystemSheetKind.HvacSupply: return 200;
                case MepSystemSheetKind.SmokeExtract: return 250;
                case MepSystemSheetKind.FireAlarmAndLighting: return 300;
                case MepSystemSheetKind.LifeSafety: return 400;
                case MepSystemSheetKind.CleanAgentSuppression: return 150;
                case MepSystemSheetKind.FullBuildingHvac: return 600;
                default: return 500;
            }
        }

        private static string SanitizeViewName(string raw)
        {
            string s = Regex.Replace(raw ?? "Level", @"[\\:{}\[\]|;<>?`~]", "-").Trim();
            return string.IsNullOrEmpty(s) ? "Level" : s;
        }

        /// <summary>
        /// يفتح فوراً مسقط 2D المنسوخ والمنعزل لنظام محدد (Fire / HVAC / Smoke / Alarm / LifeSafety) للدور المختار؛
        /// وإذا لم يكن موجوداً ينشئه تلقائياً بالـ View Template و Overhead View Range ويعزل المعماري ويفتحه مباشرةً!
        /// </summary>
        public static ViewPlan OpenOrCreateIsolatedSystem2DView(
            UIDocument uidoc,
            MepSystemSheetKind kind,
            MepFloorPlanItem targetFloor,
            ArchScanResult scan,
            out string statusMessage)
        {
            statusMessage = "";
            if (uidoc == null || uidoc.Document == null)
            {
                statusMessage = "Please open a Revit project first.";
                return null;
            }

            Document doc = uidoc.Document;
            string prefix = GetSystemPrefix(kind);
            string expectedPrefix = $"MEP-{prefix}";

            var allPlans = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan && v0.GenLevel != null)
                .ToList();

            // البحث عن أحدث مسقط 2D منسوخ لهذا النظام على هذا الدور (أو أي دور لو لم يحدد دور)
            ViewPlan found = null;
            if (targetFloor != null)
            {
                found = allPlans
                    .Where(v0 => v0.Name.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) &&
                                 RevitUnitHelper.GetIdValue(v0.GenLevel.Id) == targetFloor.LevelElementId)
                    .OrderByDescending(v0 => v0.Name)
                    .FirstOrDefault();
            }
            if (found == null)
            {
                found = allPlans
                    .Where(v0 => v0.Name.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(v0 => v0.Name)
                    .FirstOrDefault();
            }

            if (found == null && targetFloor != null)
            {
                using (var tx = new Transaction(doc, $"MEP AUTO BIM — Create 2D View ({prefix})"))
                {
                    tx.Start();
                    var sess = PrepareDedicatedViewsAndSheets(doc, new List<MepFloorPlanItem> { targetFloor }, kind, new DedicatedOutputOptions
                    {
                        CreateDedicatedFloorPlanAndTemplate = true,
                        CreatePerFloor3DViews = false,
                        CreatePrintSheet = false,
                        IsolateFromBaseArchPlan = true,
                        OpenEditablePlanFirst = true
                    }, scan);
                    found = sess?.FirstDedicatedPlan;
                    tx.Commit();
                }
            }

            if (found != null)
            {
                try { uidoc.RequestViewChange(found); }
                catch { try { uidoc.ActiveView = found; } catch { } }
                statusMessage = $"✅ Opened isolated 2D view: {found.Name}";
            }
            else
            {
                statusMessage = $"⚠️ No 2D view found for {GetSystemTitle(kind)} — check a floor in Arch or run Auto Design first.";
            }
            return found;
        }

        /// <summary>
        /// يفتح فوراً مسقط 3D المستقل والمنعزل لنظام محدد فقط (3D-FF / 3D-HV / 3D-SM / 3D-FA / 3D-LS) للدور المختار؛
        /// وإذا لم يكن موجوداً ينشئه بالـ 3D View Template والـ Section Box ويفتحه فوراً!
        /// </summary>
        public static View3D OpenOrCreateIsolatedSystem3DView(
            UIDocument uidoc,
            MepSystemSheetKind kind,
            MepFloorPlanItem targetFloor,
            ArchScanResult scan,
            out string statusMessage)
        {
            statusMessage = "";
            if (uidoc == null || uidoc.Document == null)
            {
                statusMessage = "Please open a Revit project first.";
                return null;
            }

            Document doc = uidoc.Document;
            string prefix = GetSystemPrefix(kind);
            string expectedPrefix = $"3D-{prefix}";
            string cleanLvl = targetFloor != null ? SanitizeViewName(targetFloor.LevelName) : "";

            var all3D = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v0 => !v0.IsTemplate && v0.Name.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            View3D found = null;
            if (!string.IsNullOrEmpty(cleanLvl))
            {
                found = all3D
                    .Where(v0 => v0.Name.IndexOf(cleanLvl, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(v0 => v0.Name)
                    .FirstOrDefault();
            }
            if (found == null)
                found = all3D.OrderByDescending(v0 => v0.Name).FirstOrDefault();

            if (found == null)
            {
                using (var tx = new Transaction(doc, $"MEP AUTO BIM — Create Isolated 3D View ({prefix})"))
                {
                    tx.Start();
                    var systemFilters = EnsureAllSystemParameterFilters(doc);
                    var allLevelsAsc = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(lv => lv.Elevation).ToList();
                    var existingNames = new HashSet<string>(
                        new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v0 => v0.Name),
                        StringComparer.OrdinalIgnoreCase);

                    string desiredName = !string.IsNullOrEmpty(cleanLvl)
                        ? MakeUniqueName($"3D-{prefix} - {cleanLvl}", existingNames)
                        : MakeUniqueName($"3D-{prefix}", existingNames);

                    View3D tpl3D = null;
                    found = CreateConfiguredIsolated3DView(doc, desiredName, kind, systemFilters, null, ref tpl3D, out _);
                    if (found != null && targetFloor != null)
                        ApplySingleFloor3DSectionBox(found, targetFloor, allLevelsAsc, scan, 3200.0);

                    tx.Commit();
                }
            }

            if (found != null)
            {
                try { uidoc.RequestViewChange(found); }
                catch { try { uidoc.ActiveView = found; } catch { } }
                statusMessage = $"✅ Opened isolated 3D view ({GetSystemTitle(kind)}): {found.Name}";
            }
            else
            {
                statusMessage = $"⚠️ Could not create/open 3D view for {GetSystemTitle(kind)}.";
            }
            return found;
        }

        public static List<(string KindTag, string ViewName, long ViewElementId)> CollectSystemViewsForBrowser(
            Document doc, params MepSystemSheetKind[] kinds)
        {
            var items = new List<(string KindTag, string ViewName, long ViewElementId)>();
            if (doc == null || kinds == null || kinds.Length == 0) return items;

            var prefixes = new HashSet<string>(kinds.Select(GetSystemPrefix), StringComparer.OrdinalIgnoreCase);

            foreach (var vp in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan)
                .OrderByDescending(v0 => v0.Name))
            {
                if (prefixes.Any(p0 => vp.Name.StartsWith($"MEP-{p0}", StringComparison.OrdinalIgnoreCase)))
                    items.Add(("2D Plan", vp.Name, RevitUnitHelper.GetIdValue(vp.Id)));
            }

            foreach (var v3 in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v0 => !v0.IsTemplate)
                .OrderByDescending(v0 => v0.Name))
            {
                if (prefixes.Any(p0 => v3.Name.StartsWith($"3D-{p0}", StringComparison.OrdinalIgnoreCase)))
                    items.Add(("3D View", v3.Name, RevitUnitHelper.GetIdValue(v3.Id)));
            }

            foreach (var sh in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .OrderByDescending(s0 => s0.SheetNumber))
            {
                if (prefixes.Any(p0 => (sh.SheetNumber ?? "").StartsWith($"{p0}-", StringComparison.OrdinalIgnoreCase)))
                    items.Add(("Sheet", $"{sh.SheetNumber} — {sh.Name}", RevitUnitHelper.GetIdValue(sh.Id)));
            }

            return items;
        }

        private static string MakeUniqueName(string desired, HashSet<string> existing)
        {
            if (!existing.Contains(desired)) return desired;
            for (int i = 2; i < 200; i++)
            {
                string cand = $"{desired}_{i}";
                if (!existing.Contains(cand)) return cand;
            }
            return $"{desired}_{Guid.NewGuid().ToString("N").Substring(0, 4)}";
        }
    }
}
