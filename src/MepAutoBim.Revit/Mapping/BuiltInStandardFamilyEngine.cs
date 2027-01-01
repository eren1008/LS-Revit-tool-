using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using MepAutoBim.Revit.Helpers;
using RevitAppServices = Autodesk.Revit.ApplicationServices.Application;

namespace MepAutoBim.Revit.Mapping
{
    public enum StandardMepFamilyKind
    {
        PendentSprinkler = 0,
        UprightSprinkler = 1,
        FireHoseCabinet = 2,
        ZoneControlValve = 3,
        TestDrainValve = 4,
        PressureReducingValve = 5,
        BreechingInlet = 6,
        SupplyDiffuser = 7,
        SmokeGrille = 8,
        VolumeDamperVcd = 9,
        FireSmokeDamperFsd = 10,
        SmokeFanSef = 11,
        SmokeDetector = 12,
        HeatDetector = 13,
        CoSensor = 14,
        ManualCallPoint = 15,
        HornStrobeSiren = 16,
        EmergencyLight = 17,
        ExitSign = 18,
        EscapeDirectionSign = 19,
        StandingPerson = 20
    }

    public class StandardFamilySpec
    {
        public StandardMepFamilyKind Kind { get; set; }
        public string FamilyFileName { get; set; }
        public string SymbolCode { get; set; }
        public BuiltInCategory TargetCategory { get; set; }
        public double WidthMm { get; set; }
        public double DepthMm { get; set; }
        public double HeightMm { get; set; }
        public bool IsCylinder { get; set; }
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }
    }

    /// <summary>
    /// محرك الفاميليز القياسية المدمج داخل البرنامج (v1.4.0):
    /// 1) يولّد ملفات Revit Family (.rfa) قياسية حقيقية 3D+2D في %LOCALAPPDATA%\MepAutoBim\StandardFamilies\
    ///    تلقائياً باستخدام قوالب Revit (.rft) إن وُجدت ويحمّلها مباشرةً إلى المشروع (doc.LoadFamily)
    /// 2) وإذا لم تتوفر قوالب .rft على جهاز المستخدم: ينشئ مجسماً ثلاثي الأبعاد حقيقياً في نفس الكاتيجوري
    ///    (DirectShape 3D Solid) + رمز المخطط القياسي (NFPA / ASHRAE / BS 5266) على الشيت المستقل بدون أي تعطل
    ///    ودون اختيار فاميليز خاطئة مثل Duplex Receptacle أو Brick Standard!
    /// </summary>
    public static class BuiltInStandardFamilyEngine
    {
        public const string BuiltInOptionLabel = "[Built-in Standard — MEP AUTO BIM] (فاميلي قياسية مدمجة)";

        public static string FamiliesCacheFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepAutoBim",
            "StandardFamilies");

        private static readonly Dictionary<StandardMepFamilyKind, StandardFamilySpec> Specs =
            new Dictionary<StandardMepFamilyKind, StandardFamilySpec>
            {
                { StandardMepFamilyKind.PendentSprinkler,     new StandardFamilySpec { Kind = StandardMepFamilyKind.PendentSprinkler,     FamilyFileName = "MepAutoBim_Sprinkler_Pendent",  SymbolCode = "SPK",  TargetCategory = BuiltInCategory.OST_Sprinklers,          WidthMm = 70,   DepthMm = 70,  HeightMm = 85,   IsCylinder = true,  R = 220, G = 38,  B = 38  } },
                { StandardMepFamilyKind.UprightSprinkler,     new StandardFamilySpec { Kind = StandardMepFamilyKind.UprightSprinkler,     FamilyFileName = "MepAutoBim_Sprinkler_Upright",  SymbolCode = "SPKU", TargetCategory = BuiltInCategory.OST_Sprinklers,          WidthMm = 70,   DepthMm = 70,  HeightMm = 85,   IsCylinder = true,  R = 200, G = 30,  B = 30  } },
                { StandardMepFamilyKind.FireHoseCabinet,      new StandardFamilySpec { Kind = StandardMepFamilyKind.FireHoseCabinet,      FamilyFileName = "MepAutoBim_FHC_Cabinet",        SymbolCode = "FHC",  TargetCategory = BuiltInCategory.OST_SpecialityEquipment, WidthMm = 800,  DepthMm = 260, HeightMm = 800,  IsCylinder = false, R = 215, G = 25,  B = 25  } },
                { StandardMepFamilyKind.ZoneControlValve,     new StandardFamilySpec { Kind = StandardMepFamilyKind.ZoneControlValve,     FamilyFileName = "MepAutoBim_ZCV_Assembly",       SymbolCode = "ZCV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 320,  DepthMm = 220, HeightMm = 260,  IsCylinder = false, R = 220, G = 55,  B = 20  } },
                { StandardMepFamilyKind.TestDrainValve,       new StandardFamilySpec { Kind = StandardMepFamilyKind.TestDrainValve,       FamilyFileName = "MepAutoBim_TDV_Valve",          SymbolCode = "TDV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 180,  DepthMm = 140, HeightMm = 180,  IsCylinder = false, R = 200, G = 80,  B = 20  } },
                { StandardMepFamilyKind.PressureReducingValve,new StandardFamilySpec { Kind = StandardMepFamilyKind.PressureReducingValve,FamilyFileName = "MepAutoBim_PRV_Valve",          SymbolCode = "PRV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 260,  DepthMm = 180, HeightMm = 220,  IsCylinder = false, R = 190, G = 45,  B = 90  } },
                { StandardMepFamilyKind.BreechingInlet,       new StandardFamilySpec { Kind = StandardMepFamilyKind.BreechingInlet,       FamilyFileName = "MepAutoBim_Breeching_Inlet",    SymbolCode = "FDC",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 500,  DepthMm = 280, HeightMm = 450,  IsCylinder = false, R = 220, G = 20,  B = 20  } },
                { StandardMepFamilyKind.SupplyDiffuser,       new StandardFamilySpec { Kind = StandardMepFamilyKind.SupplyDiffuser,       FamilyFileName = "MepAutoBim_Supply_Diffuser",    SymbolCode = "SCD",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 600,  DepthMm = 600, HeightMm = 140,  IsCylinder = false, R = 25,  G = 140, B = 220 } },
                { StandardMepFamilyKind.SmokeGrille,          new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeGrille,          FamilyFileName = "MepAutoBim_Smoke_Grille",       SymbolCode = "SMG",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 600,  DepthMm = 300, HeightMm = 140,  IsCylinder = false, R = 35,  G = 165, B = 155 } },
                { StandardMepFamilyKind.VolumeDamperVcd,      new StandardFamilySpec { Kind = StandardMepFamilyKind.VolumeDamperVcd,      FamilyFileName = "MepAutoBim_Damper_VCD",         SymbolCode = "VCD",  TargetCategory = BuiltInCategory.OST_DuctAccessory,       WidthMm = 400,  DepthMm = 180, HeightMm = 300,  IsCylinder = false, R = 40,  G = 125, B = 205 } },
                { StandardMepFamilyKind.FireSmokeDamperFsd,   new StandardFamilySpec { Kind = StandardMepFamilyKind.FireSmokeDamperFsd,   FamilyFileName = "MepAutoBim_Damper_FSD",         SymbolCode = "FSD",  TargetCategory = BuiltInCategory.OST_DuctAccessory,       WidthMm = 450,  DepthMm = 220, HeightMm = 350,  IsCylinder = false, R = 225, G = 70,  B = 20  } },
                { StandardMepFamilyKind.SmokeFanSef,          new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeFanSef,          FamilyFileName = "MepAutoBim_Smoke_Fan_SEF",      SymbolCode = "SEF",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 1100, DepthMm = 850, HeightMm = 750,  IsCylinder = false, R = 20,  G = 135, B = 135 } },
                { StandardMepFamilyKind.SmokeDetector,        new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeDetector,        FamilyFileName = "MepAutoBim_Smoke_Detector_SD",  SymbolCode = "SD",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 120,  DepthMm = 120, HeightMm = 55,   IsCylinder = true,  R = 215, G = 45,  B = 45  } },
                { StandardMepFamilyKind.HeatDetector,         new StandardFamilySpec { Kind = StandardMepFamilyKind.HeatDetector,         FamilyFileName = "MepAutoBim_Heat_Detector_HD",   SymbolCode = "HD",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 120,  DepthMm = 120, HeightMm = 55,   IsCylinder = true,  R = 235, G = 115, B = 20  } },
                { StandardMepFamilyKind.CoSensor,             new StandardFamilySpec { Kind = StandardMepFamilyKind.CoSensor,             FamilyFileName = "MepAutoBim_CO_Sensor",          SymbolCode = "CO",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 140,  DepthMm = 90,  HeightMm = 55,   IsCylinder = false, R = 15,  G = 180, B = 195 } },
                { StandardMepFamilyKind.ManualCallPoint,      new StandardFamilySpec { Kind = StandardMepFamilyKind.ManualCallPoint,      FamilyFileName = "MepAutoBim_MCP_BreakGlass",     SymbolCode = "MCP",  TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 110,  DepthMm = 60,  HeightMm = 110,  IsCylinder = false, R = 225, G = 25,  B = 25  } },
                { StandardMepFamilyKind.HornStrobeSiren,      new StandardFamilySpec { Kind = StandardMepFamilyKind.HornStrobeSiren,      FamilyFileName = "MepAutoBim_Horn_Strobe_Siren",  SymbolCode = "H/S",  TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 130,  DepthMm = 70,  HeightMm = 130,  IsCylinder = false, R = 195, G = 45,  B = 165 } },
                { StandardMepFamilyKind.EmergencyLight,       new StandardFamilySpec { Kind = StandardMepFamilyKind.EmergencyLight,       FamilyFileName = "MepAutoBim_Emergency_Light",    SymbolCode = "EM",   TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 320,  DepthMm = 110, HeightMm = 65,   IsCylinder = false, R = 230, G = 160, B = 15  } },
                { StandardMepFamilyKind.ExitSign,             new StandardFamilySpec { Kind = StandardMepFamilyKind.ExitSign,             FamilyFileName = "MepAutoBim_EXIT_Sign",          SymbolCode = "EXIT", TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 360,  DepthMm = 55,  HeightMm = 180,  IsCylinder = false, R = 16,  G = 175, B = 85  } },
                { StandardMepFamilyKind.EscapeDirectionSign,  new StandardFamilySpec { Kind = StandardMepFamilyKind.EscapeDirectionSign,  FamilyFileName = "MepAutoBim_Escape_Dir_Sign",    SymbolCode = "ESC",  TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 360,  DepthMm = 55,  HeightMm = 180,  IsCylinder = false, R = 16,  G = 175, B = 85  } },
                { StandardMepFamilyKind.StandingPerson,       new StandardFamilySpec { Kind = StandardMepFamilyKind.StandingPerson,       FamilyFileName = "MepAutoBim_Standing_Person",    SymbolCode = "MAN",  TargetCategory = BuiltInCategory.OST_Entourage,           WidthMm = 440,  DepthMm = 280, HeightMm = 1720, IsCylinder = true,  R = 30,  G = 144, B = 255 } }
            };

        public static StandardFamilySpec GetSpec(StandardMepFamilyKind kind) => Specs[kind];

        public static bool IsBuiltInSelection(string mappedValue)
        {
            return string.IsNullOrWhiteSpace(mappedValue) ||
                   mappedValue.StartsWith("[Built-in", StringComparison.OrdinalIgnoreCase) ||
                   mappedValue.StartsWith("(", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// يبني ملفات الـ .rfa القياسية تلقائياً على القرص (مرة واحدة فقط خارج أي Transaction) باستخدام قوالب Revit (.rft)
        /// </summary>
        public static int PrebuildStandardRfaLibrary(RevitAppServices app, params StandardMepFamilyKind[] kinds)
        {
            if (app == null) return 0;
            Directory.CreateDirectory(FamiliesCacheFolder);

            string baseRft = LocateBestFamilyTemplate(app);
            if (string.IsNullOrEmpty(baseRft)) return 0;

            var targetList = (kinds != null && kinds.Length > 0)
                ? kinds
                : (StandardMepFamilyKind[])Enum.GetValues(typeof(StandardMepFamilyKind));

            int builtOrCached = 0;
            foreach (var k in targetList)
            {
                var spec = Specs[k];
                string rfaPath = Path.Combine(FamiliesCacheFolder, spec.FamilyFileName + ".rfa");
                if (File.Exists(rfaPath) && new FileInfo(rfaPath).Length > 10000)
                {
                    builtOrCached++;
                    continue;
                }

                if (TryBuildNativeRfaFile(app, baseRft, spec, rfaPath))
                    builtOrCached++;
            }
            return builtOrCached;
        }

        /// <summary>
        /// يحمّل جميع الفاميليز القياسية المدمجة إلى المشروع النشط دفعة واحدة (يُستدعى داخل Transaction)
        /// </summary>
        public static int LoadAllBuiltInFamiliesIntoDocument(Document doc, params StandardMepFamilyKind[] kinds)
        {
            if (doc == null) return 0;
            var targetList = (kinds != null && kinds.Length > 0)
                ? kinds
                : (StandardMepFamilyKind[])Enum.GetValues(typeof(StandardMepFamilyKind));

            int loaded = 0;
            foreach (var k in targetList)
            {
                if (ResolveOrLoadStandardSymbol(doc, k, BuiltInOptionLabel) != null)
                    loaded++;
            }
            return loaded;
        }

        /// <summary>
        /// يبحث عن الفاميلي المختارة أو يحمّل الفاميلي القياسية المدمجة .rfa (ولا يعيد أبداً فاميلي غير متعلقة كـ GFCI أو Brick!)
        /// </summary>
        public static FamilySymbol ResolveOrLoadStandardSymbol(Document doc, StandardMepFamilyKind kind, string mappedName)
        {
            if (doc == null) return null;
            var spec = Specs[kind];

            // 1. إذا اختار المهندس فاميلي حقيقية من المشروع يدوياً
            if (!IsBuiltInSelection(mappedName))
            {
                var exact = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => string.Equals($"{fs.FamilyName} : {fs.Name}", mappedName, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    if (!exact.IsActive) exact.Activate();
                    return exact;
                }
            }

            // 2. هل الفاميلي القياسية المدمجة محمّلة بالفعل في المشروع؟
            var existingStd = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs => string.Equals(fs.FamilyName, spec.FamilyFileName, StringComparison.OrdinalIgnoreCase));
            if (existingStd != null)
            {
                if (!existingStd.IsActive) existingStd.Activate();
                return existingStd;
            }

            // 3. تحميل ملف .rfa القياسي من الكاش مباشرةً إلى المشروع
            string rfaPath = Path.Combine(FamiliesCacheFolder, spec.FamilyFileName + ".rfa");
            if (File.Exists(rfaPath))
            {
                try
                {
                    if (doc.LoadFamily(rfaPath, out Family loadedFam) && loadedFam != null)
                    {
                        ElementId firstSymId = loadedFam.GetFamilySymbolIds().FirstOrDefault();
                        if (firstSymId != null && doc.GetElement(firstSymId) is FamilySymbol fs)
                        {
                            if (!fs.IsActive) fs.Activate();
                            return fs;
                        }
                    }
                }
                catch { }
            }

            return null;
        }

        /// <summary>
        /// أداة الوضع الموحدة (Hybrid Native Family + DirectShape 3D Solid + 2D Plan Symbol):
        /// تضع FamilyInstance حقيقياً إن توفرت الـ .rfa، وإلا تنشئ مجسم 3D DirectShape في نفس الكاتيجوري
        /// مع الرمز الهندسي القياسي على المسقط المستقل — لا تفشل أبداً في أي مشروع Revit!
        /// </summary>
        public static Element PlaceStandardMepElement(
            Document doc,
            ViewPlan targetPlanView,
            StandardMepFamilyKind kind,
            string mappedName,
            XYZ locationFeet,
            Level lvl,
            double rotRad,
            string mark,
            string comments,
            string runTag,
            double? flowCfm = null,
            double? overrideWidthMm = null,
            double? overrideDepthMm = null)
        {
            if (doc == null || lvl == null) return null;
            var spec = Specs[kind];

            Element placed = null;
            FamilySymbol sym = ResolveOrLoadStandardSymbol(doc, kind, mappedName);

            if (sym != null)
            {
                try
                {
                    if (!sym.IsActive) sym.Activate();
                    FamilyInstance fi = doc.Create.NewFamilyInstance(locationFeet, sym, lvl, StructuralType.NonStructural);
                    if (fi != null)
                    {
                        if (Math.Abs(rotRad) > 1e-4)
                        {
                            Line axis = Line.CreateBound(locationFeet, locationFeet + XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, fi.Id, axis, rotRad);
                        }

                        if (flowCfm.HasValue && flowCfm.Value > 0.0)
                        {
                            double internalFlow = RevitUnitHelper.CfmToInternalFlow(flowCfm.Value);
                            Parameter fp = fi.get_Parameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM)
                                ?? fi.LookupParameter("Flow")
                                ?? fi.LookupParameter("Airflow");
                            if (fp != null && !fp.IsReadOnly) fp.Set(internalFlow);
                        }

                        if (overrideWidthMm.HasValue && overrideDepthMm.HasValue)
                        {
                            Parameter pw = fi.LookupParameter("Duct Width") ?? fi.LookupParameter("Width");
                            Parameter ph = fi.LookupParameter("Duct Height") ?? fi.LookupParameter("Height");
                            if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(overrideWidthMm.Value));
                            if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(overrideDepthMm.Value));
                        }

                        placed = fi;
                    }
                }
                catch { }
            }

            // البديل القياسي ثلاثي الأبعاد (DirectShape في نفس الكاتيجوري الهندسي) لو لم تتوفر قوالب .rft على الجهاز
            if (placed == null)
            {
                placed = CreateStandard3DDirectShape(
                    doc, spec, locationFeet, rotRad,
                    overrideWidthMm ?? spec.WidthMm,
                    overrideDepthMm ?? spec.DepthMm,
                    spec.HeightMm);
            }

            if (placed != null)
            {
                try
                {
                    Parameter pm = placed.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                    if (pm != null && !pm.IsReadOnly) pm.Set(mark ?? spec.SymbolCode);
                }
                catch { }

                AutoSheetAndViewManager.StampElementRunTag(placed, runTag, comments);

                // رسم الرمز القياسي الواضح (2D Standard Symbol) على الشيت المستقل باللون المعياري للنظام
                if (targetPlanView != null)
                    DrawStandard2DPlanSymbol(doc, targetPlanView, spec, locationFeet, rotRad, lvl.Elevation);
            }

            return placed;
        }

        private static DirectShape CreateStandard3DDirectShape(
            Document doc, StandardFamilySpec spec, XYZ origin, double rotRad,
            double wMm, double dMm, double hMm)
        {
            try
            {
                double hw = RevitUnitHelper.MmToFeet(Math.Max(40.0, wMm) * 0.5);
                double hd = RevitUnitHelper.MmToFeet(Math.Max(40.0, dMm) * 0.5);
                double hh = RevitUnitHelper.MmToFeet(Math.Max(30.0, hMm));

                var loop = new CurveLoop();
                if (spec.IsCylinder)
                {
                    double r = Math.Max(hw, hd);
                    XYZ pRight = origin + new XYZ(r, 0, 0);
                    XYZ pLeft = origin + new XYZ(-r, 0, 0);
                    XYZ pTop = origin + new XYZ(0, r, 0);
                    XYZ pBot = origin + new XYZ(0, -r, 0);
                    loop.Append(Arc.Create(pRight, pLeft, pTop));
                    loop.Append(Arc.Create(pLeft, pRight, pBot));
                }
                else
                {
                    double c = Math.Cos(rotRad), s = Math.Sin(rotRad);
                    XYZ Rot(double lx, double ly) => origin + new XYZ(lx * c - ly * s, lx * s + ly * c, 0);
                    XYZ p1 = Rot(-hw, -hd);
                    XYZ p2 = Rot(hw, -hd);
                    XYZ p3 = Rot(hw, hd);
                    XYZ p4 = Rot(-hw, hd);
                    loop.Append(Line.CreateBound(p1, p2));
                    loop.Append(Line.CreateBound(p2, p3));
                    loop.Append(Line.CreateBound(p3, p4));
                    loop.Append(Line.CreateBound(p4, p1));
                }

                Solid solid = GeometryCreationUtilities.CreateExtrusionGeometry(
                    new List<CurveLoop> { loop }, XYZ.BasisZ, hh);

                ElementId catId = new ElementId(spec.TargetCategory);
                if (!DirectShape.IsValidCategoryId(catId, doc))
                    catId = new ElementId(BuiltInCategory.OST_GenericModel);

                DirectShape ds = DirectShape.CreateElement(doc, catId);
                ds.ApplicationId = "MEP_AUTO_BIM";
                ds.ApplicationDataId = $"{spec.FamilyFileName}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
                ds.SetName($"{spec.FamilyFileName} ({spec.SymbolCode})");
                ds.SetShape(new GeometryObject[] { solid });
                return ds;
            }
            catch
            {
                return null;
            }
        }

        private static void DrawStandard2DPlanSymbol(
            Document doc, ViewPlan view, StandardFamilySpec spec, XYZ locFt, double rotRad, double lvlElevFt)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(spec.R, spec.G, spec.B));
                ogs.SetProjectionLineWeight(5);

                XYZ p = new XYZ(locFt.X, locFt.Y, lvlElevFt);
                double r = RevitUnitHelper.MmToFeet(Math.Max(140.0, Math.Min(320.0, spec.WidthMm * 0.45)));
                var curves = new List<Curve>();

                if (spec.IsCylinder)
                {
                    curves.Add(Arc.Create(p, r, 0.0, 2.0 * Math.PI, XYZ.BasisX, XYZ.BasisY));
                    curves.Add(Line.CreateBound(p - new XYZ(r, 0, 0), p + new XYZ(r, 0, 0)));
                    curves.Add(Line.CreateBound(p - new XYZ(0, r, 0), p + new XYZ(0, r, 0)));
                }
                else
                {
                    double c = Math.Cos(rotRad), s = Math.Sin(rotRad);
                    double hx = RevitUnitHelper.MmToFeet(Math.Max(140.0, Math.Min(450.0, spec.WidthMm * 0.5)));
                    double hy = RevitUnitHelper.MmToFeet(Math.Max(90.0, Math.Min(350.0, spec.DepthMm * 0.5)));
                    XYZ R(double lx, double ly) => p + new XYZ(lx * c - ly * s, lx * s + ly * c, 0);
                    XYZ a = R(-hx, -hy), b = R(hx, -hy), d = R(hx, hy), e = R(-hx, hy);
                    curves.Add(Line.CreateBound(a, b));
                    curves.Add(Line.CreateBound(b, d));
                    curves.Add(Line.CreateBound(d, e));
                    curves.Add(Line.CreateBound(e, a));
                    curves.Add(Line.CreateBound(a, d)); // خط مائل قياسي يميز FHC / Diffuser / Damper / EXIT
                }

                foreach (Curve crv in curves)
                {
                    DetailCurve dc = doc.Create.NewDetailCurve(view, crv);
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        private static bool TryBuildNativeRfaFile(RevitAppServices app, string rftPath, StandardFamilySpec spec, string outRfaPath)
        {
            Document famDoc = null;
            try
            {
                famDoc = app.NewFamilyDocument(rftPath);
                if (famDoc == null) return false;

                using (var tx = new Transaction(famDoc, $"Build {spec.FamilyFileName}"))
                {
                    tx.Start();

                    // محاولة تعيين الفئة الهندسية القياسية للفاميلي
                    try
                    {
                        Category cat = famDoc.Settings.Categories.get_Item(spec.TargetCategory);
                        if (cat != null) famDoc.OwnerFamily.FamilyCategory = cat;
                    }
                    catch { }

                    SketchPlane sp = new FilteredElementCollector(famDoc)
                        .OfClass(typeof(SketchPlane))
                        .Cast<SketchPlane>()
                        .FirstOrDefault();

                    if (sp == null)
                    {
                        Plane pl = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero);
                        sp = SketchPlane.Create(famDoc, pl);
                    }

                    var arr = new CurveArray();
                    double hw = RevitUnitHelper.MmToFeet(Math.Max(40.0, spec.WidthMm) * 0.5);
                    double hd = RevitUnitHelper.MmToFeet(Math.Max(40.0, spec.DepthMm) * 0.5);
                    double hh = RevitUnitHelper.MmToFeet(Math.Max(30.0, spec.HeightMm));

                    if (spec.IsCylinder)
                    {
                        double r = Math.Max(hw, hd);
                        arr.Append(Arc.Create(new XYZ(r, 0, 0), new XYZ(-r, 0, 0), new XYZ(0, r, 0)));
                        arr.Append(Arc.Create(new XYZ(-r, 0, 0), new XYZ(r, 0, 0), new XYZ(0, -r, 0)));
                    }
                    else
                    {
                        XYZ p1 = new XYZ(-hw, -hd, 0), p2 = new XYZ(hw, -hd, 0);
                        XYZ p3 = new XYZ(hw, hd, 0), p4 = new XYZ(-hw, hd, 0);
                        arr.Append(Line.CreateBound(p1, p2));
                        arr.Append(Line.CreateBound(p2, p3));
                        arr.Append(Line.CreateBound(p3, p4));
                        arr.Append(Line.CreateBound(p4, p1));
                    }

                    var arrArr = new CurveArrArray();
                    arrArr.Append(arr);
                    famDoc.FamilyCreate.NewExtrusion(true, arrArr, sp, hh);

                    tx.Commit();
                }

                var saveOpts = new SaveAsOptions { OverwriteExistingFile = true };
                famDoc.SaveAs(outRfaPath, saveOpts);
                famDoc.Close(false);
                famDoc = null;
                return File.Exists(outRfaPath);
            }
            catch
            {
                try { famDoc?.Close(false); } catch { }
                return false;
            }
        }

        private static string LocateBestFamilyTemplate(RevitAppServices app)
        {
            var roots = new List<string>();
            try
            {
                if (!string.IsNullOrWhiteSpace(app.FamilyTemplatePath) && Directory.Exists(app.FamilyTemplatePath))
                    roots.Add(app.FamilyTemplatePath);
            }
            catch { }

            string ver = app.VersionNumber ?? "";
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            roots.Add(Path.Combine(progData, "Autodesk", $"RVT {ver}", "Family Templates"));
            roots.Add(Path.Combine(progData, "Autodesk", "RVT " + ver, "Family Templates", "English"));
            roots.Add(Path.Combine(progData, "Autodesk", "RVT " + ver, "Family Templates", "English-Imperial"));

            string[] preferredNames =
            {
                "Metric Generic Model.rft",
                "Generic Model.rft",
                "Metric Furniture.rft"
            };

            foreach (string r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(r)) continue;
                try
                {
                    foreach (string pref in preferredNames)
                    {
                        var hits = Directory.GetFiles(r, pref, SearchOption.AllDirectories);
                        if (hits.Length > 0) return hits[0];
                    }
                    var anyGeneric = Directory.GetFiles(r, "*Generic*Model*.rft", SearchOption.AllDirectories);
                    if (anyGeneric.Length > 0) return anyGeneric[0];
                }
                catch { }
            }
            return "";
        }
    }
}
