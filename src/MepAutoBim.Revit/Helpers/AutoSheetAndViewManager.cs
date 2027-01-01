using System;
using System.Collections.Generic;
using System.Linq;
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
        LifeSafety = 4
    }

    public class DedicatedFloorOutput
    {
        public long LevelElementId { get; set; }
        public string LevelName { get; set; } = "";
        public ViewPlan DedicatedPlanView { get; set; }
        public ViewSheet DedicatedSheet { get; set; }
        public string SheetNumber { get; set; } = "";
        public string SheetName { get; set; } = "";
    }

    public class DedicatedRunSession
    {
        public MepSystemSheetKind SystemKind { get; set; }
        public int RunIndex { get; set; }
        public string RunTag { get; set; } = "";
        public Dictionary<long, DedicatedFloorOutput> ByLevelId { get; } = new Dictionary<long, DedicatedFloorOutput>();
        public List<ElementId> CreatedElementIds { get; } = new List<ElementId>();
        public List<string> Notes { get; } = new List<string>();

        public ViewSheet FirstSheet => ByLevelId.Values.Select(v0 => v0.DedicatedSheet).FirstOrDefault(s0 => s0 != null);

        public ViewPlan GetViewForLevel(long levelId, ViewPlan fallback)
        {
            if (ByLevelId.TryGetValue(levelId, out DedicatedFloorOutput o) && o.DedicatedPlanView != null)
                return o.DedicatedPlanView;
            return fallback;
        }
    }

    /// <summary>
    /// مدير الشيتات والمساقط المستقلة (v1.4.0):
    /// • لكل نظام ولكل ضغطة تشغيل: ينشئ نسخة مستقلة تماماً من Floor Plan (بدون المساس بالمسقط المعماري الأصلي)
    /// • يعزل عناصر التشغيلات السابقة ويخفي الأنظمة الأخرى حتى لا يتراكم شيء فوق بعضه أبداً
    /// • ينزل النسخة في Sheet مستقل جديد برقم متسلسل (FF-101-R01, HV-201-R01...) ويفتحه تلقائياً بعد انتهاء الرسم!
    /// </summary>
    public static class AutoSheetAndViewManager
    {
        public static string GetSystemPrefix(MepSystemSheetKind kind)
        {
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting: return "FF";
                case MepSystemSheetKind.HvacSupply: return "HV";
                case MepSystemSheetKind.SmokeExtract: return "SM";
                case MepSystemSheetKind.FireAlarmAndLighting: return "FA";
                case MepSystemSheetKind.LifeSafety: return "LS";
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
                default: return "MEP AUTO BIM";
            }
        }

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

        /// <summary>
        /// يجهّز مساقط منسوخة مستقلة وشيتات جديدة لكل دور معلّم قبل بدء الرسم
        /// </summary>
        public static DedicatedRunSession PrepareDedicatedViewsAndSheets(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            MepSystemSheetKind kind,
            bool deletePreviousRunsOfSameSystem)
        {
            string prefix = GetSystemPrefix(kind);
            string title = GetSystemTitle(kind);
            int nextRunNo = ComputeNextRunNumber(doc, prefix);
            string runTag = $"{prefix}-R{nextRunNo:00}";

            var session = new DedicatedRunSession
            {
                SystemKind = kind,
                RunIndex = nextRunNo,
                RunTag = runTag
            };

            // جمع عناصر التشغيلات السابقة لنفس النظام (لحذفها أو إخفائها في المسقط الجديد حتى لا تتراكم أبداً)
            var previousSameSystemIds = CollectPreviousRunElements(doc, prefix);
            if (deletePreviousRunsOfSameSystem && previousSameSystemIds.Count > 0)
            {
                try
                {
                    doc.Delete(previousSameSystemIds);
                    previousSameSystemIds.Clear();
                    session.Notes.Add($"تم تنظيف عناصر المحاولة السابقة للنظام ({prefix}) قبل إنشاء اللوحة الجديدة.");
                }
                catch { }
            }

            ElementId titleBlockId = ResolveTitleBlockTypeId(doc);
            var existingViewNames = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v0 => v0.Name),
                StringComparer.OrdinalIgnoreCase);
            var existingSheetNums = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s0 => s0.SheetNumber),
                StringComparer.OrdinalIgnoreCase);

            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int floorIdx = 0;

            foreach (var fp in orderedFloors)
            {
                floorIdx++;
                ViewPlan basePlan = FindBaseFloorPlan(doc, fp);
                if (basePlan == null)
                {
                    session.Notes.Add($"لم يتم العثور على Floor Plan أصلي للدور {fp.LevelName} لنسخه.");
                    continue;
                }

                // 1. نسخ المسقط المعماري إلى نسخة مستقلة تماماً لهذا النظام وهذا التشغيل فقط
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
                    session.Notes.Add($"تعذر نسخ مسقط الدور {fp.LevelName}.");
                    continue;
                }

                string cleanLvl = SanitizeViewName(fp.LevelName);
                string viewName = MakeUniqueName($"MEP-{prefix} - {cleanLvl} [R{nextRunNo:00}]", existingViewNames);
                try { dupView.Name = viewName; } catch { }
                existingViewNames.Add(viewName);

                // 2. تهيئة الرؤية وعزل التخصص وإخفاء المحاولات السابقة تماماً داخل المسقط الجديد
                ConfigureDedicatedViewAppearance(doc, dupView, kind, previousSameSystemIds);

                // 3. إنشاء Sheet مستقل جديد باسم ورقم فريد لكل ضغطة
                ViewSheet sheet = null;
                string sheetNum = "";
                string sheetName = $"{title} - {cleanLvl} (Run {nextRunNo:00})";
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
                    session.Notes.Add($"تعذر إنشاء Sheet للدور {fp.LevelName}: {ex.Message}");
                }

                session.ByLevelId[fp.LevelElementId] = new DedicatedFloorOutput
                {
                    LevelElementId = fp.LevelElementId,
                    LevelName = fp.LevelName,
                    DedicatedPlanView = dupView,
                    DedicatedSheet = sheet,
                    SheetNumber = sheetNum,
                    SheetName = sheetName
                };
            }

            return session;
        }

        /// <summary>
        /// بعد اكتمال الرسم: يضع كل مسقط منسوخ في وسط الشيت الخاص به عبر Viewport.Create
        /// </summary>
        public static void FinalizeViewportsOnSheets(Document doc, DedicatedRunSession session)
        {
            if (doc == null || session == null) return;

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
                    session.Notes.Add($"تعذر وضع المسقط على الشيت {item.SheetNumber}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// يفتح الشيت الجديد تلقائياً في نافذة Revit بعد انتهاء الـ Transaction
        /// </summary>
        public static void ActivateFirstSheet(UIDocument uidoc, DedicatedRunSession session)
        {
            if (uidoc == null || session == null) return;
            View target = (View)session.FirstSheet ?? session.ByLevelId.Values.Select(v0 => v0.DedicatedPlanView).FirstOrDefault(v0 => v0 != null);
            if (target == null) return;

            try { uidoc.RequestViewChange(target); }
            catch
            {
                try { uidoc.ActiveView = target; } catch { }
            }
        }

        private static void ConfigureDedicatedViewAppearance(
            Document doc, ViewPlan view, MepSystemSheetKind kind, List<ElementId> previousSameSystemIds)
        {
            try { view.ViewTemplateId = ElementId.InvalidElementId; } catch { }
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

            // إخفاء الكاتيجوريز غير المتعلقة بهذا النظام ليبقى الشيت نظيفاً تماماً
            var hideCats = new List<BuiltInCategory>();
            switch (kind)
            {
                case MepSystemSheetKind.FireFighting:
                    hideCats.AddRange(new[] { BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures });
                    break;
                case MepSystemSheetKind.HvacSupply:
                case MepSystemSheetKind.SmokeExtract:
                    hideCats.AddRange(new[] { BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures });
                    break;
                case MepSystemSheetKind.FireAlarmAndLighting:
                    hideCats.AddRange(new[] { BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting });
                    break;
                case MepSystemSheetKind.LifeSafety:
                    hideCats.AddRange(new[] { BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FireAlarmDevices });
                    break;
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

            // إخفاء جميع عناصر المحاولات السابقة لنفس النظام داخل هذا المسقط الجديد حتى لا تتراكم فوق بعضها
            if (previousSameSystemIds != null && previousSameSystemIds.Count > 0)
            {
                var validToHide = new List<ElementId>();
                foreach (var id in previousSameSystemIds)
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
        }

        private static List<ElementId> CollectPreviousRunElements(Document doc, string systemPrefix)
        {
            var ids = new List<ElementId>();
            string token = $"[MEP_RUN:{systemPrefix}-R";
            try
            {
                var cats = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_Sprinklers,
                    BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal,
                    BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_PlumbingFixtures,
                    BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_SecurityDevices,
                    BuiltInCategory.OST_Entourage, BuiltInCategory.OST_GenericModel
                };
                var all = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(cats))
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
                if (m.Success && int.TryParse(m.Groups[1].Value, out int r) && r > maxRun)
                    maxRun = r;
            }
            foreach (var vp in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>())
            {
                var m = rx.Match(vp.Name ?? "");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int r) && r > maxRun)
                    maxRun = r;
            }
            return maxRun + 1;
        }

        private static ViewPlan FindBaseFloorPlan(Document doc, MepFloorPlanItem fp)
        {
            if (fp.FloorPlanViewId > 0)
            {
                if (doc.GetElement(RevitUnitHelper.MakeId(fp.FloorPlanViewId)) is ViewPlan vp && !vp.IsTemplate)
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
                default: return 500;
            }
        }

        private static string SanitizeViewName(string raw)
        {
            string s = Regex.Replace(raw ?? "Level", @"[\\:{}\[\]|;<>?`~]", "-").Trim();
            return string.IsNullOrEmpty(s) ? "Level" : s;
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
