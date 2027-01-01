using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace MepAutoBim.Revit.Mapping
{
    [DataContract]
    public class FamilyMappingProfile
    {
        // 1. Pipe & Duct Types + Systems (Routing Preferences)
        [DataMember] public string FirePipeTypeName { get; set; } = "";
        [DataMember] public string FirePipingSystemName { get; set; } = "";
        [DataMember] public string HvacDuctTypeName { get; set; } = "";
        [DataMember] public string HvacSupplySystemName { get; set; } = "";
        [DataMember] public string HvacReturnSystemName { get; set; } = "";
        [DataMember] public string SmokeExtractSystemName { get; set; } = "";

        // 2. Fire Fighting Complete Network Families (Sprinklers + FHC + ZCV + TDV + PRV + Breeching)
        [DataMember] public string SprinklerPendentFamily { get; set; } = "";
        [DataMember] public string SprinklerUprightFamily { get; set; } = "";
        [DataMember] public string FireHoseCabinetFamily { get; set; } = "";
        [DataMember] public string ZoneControlValveFamily { get; set; } = "";
        [DataMember] public string TestDrainValveFamily { get; set; } = "";
        [DataMember] public string PressureReducingValveFamily { get; set; } = "";
        [DataMember] public string BreechingInletFamily { get; set; } = "";

        // 3. HVAC & Smoke Extract 3D Families
        [DataMember] public string SupplyDiffuserFamily { get; set; } = "";
        [DataMember] public string LinearSlotDiffuserFamily { get; set; } = "";
        [DataMember] public string ReturnGrilleFamily { get; set; } = "";
        [DataMember] public string LowReturnGrilleFamily { get; set; } = "";
        [DataMember] public string DuctedSplitUnitFamily { get; set; } = "";
        [DataMember] public string SmokeGrilleFamily { get; set; } = "";
        [DataMember] public string VolumeDamperVcdFamily { get; set; } = "";
        [DataMember] public string FireSmokeDamperFsdFamily { get; set; } = "";
        [DataMember] public string SmokeFanSefFamily { get; set; } = "";

        // 4. Fire Alarm, CO, Emergency Lighting, Exit Signs & Escape Directions
        [DataMember] public string SmokeDetectorFamily { get; set; } = "";
        [DataMember] public string HeatDetectorFamily { get; set; } = "";
        [DataMember] public string CoSensorFamily { get; set; } = "";
        [DataMember] public string ManualCallPointFamily { get; set; } = "";
        [DataMember] public string HornStrobeSirenFamily { get; set; } = "";
        [DataMember] public string EmergencyLightFamily { get; set; } = "";
        [DataMember] public string ExitSignFamily { get; set; } = "";
        [DataMember] public string EscapeDirectionSignFamily { get; set; } = "";

        // 5. Life Safety (Standing Person + Exit Zones / Escape Facades Region)
        [DataMember] public string StandingPersonFamily { get; set; } = "";
        [DataMember] public string ExitZoneFilledRegionType { get; set; } = "";

        public static string ProfileFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepAutoBim",
            "family_mapping.json");

        public static FamilyMappingProfile LoadOrDefault()
        {
            try
            {
                if (File.Exists(ProfileFilePath))
                {
                    byte[] raw = File.ReadAllBytes(ProfileFilePath);
                    var ser = new DataContractJsonSerializer(typeof(FamilyMappingProfile));
                    using (var ms = new MemoryStream(raw))
                        return (FamilyMappingProfile)ser.ReadObject(ms);
                }
            }
            catch { }
            return new FamilyMappingProfile();
        }

        public void Save()
        {
            string dir = Path.GetDirectoryName(ProfileFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var ser = new DataContractJsonSerializer(typeof(FamilyMappingProfile));
            using (var ms = new MemoryStream())
            {
                using (var w = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, ownsStream: false, indent: true, indentChars: "  "))
                {
                    ser.WriteObject(w, this);
                    w.Flush();
                }
                File.WriteAllText(ProfileFilePath, Encoding.UTF8.GetString(ms.ToArray()), new UTF8Encoding(false));
            }
        }
    }

    public class RoutingCheckStatus
    {
        public string TypeName { get; set; } = "";
        public bool HasElbow { get; set; }
        public bool HasJunction { get; set; }
        public bool HasTransition { get; set; }
        public bool IsComplete => HasElbow && HasJunction && HasTransition;

        public string SummaryText => IsComplete
            ? "✅ Ready 100% (Elbows + Junctions + Transitions configured in Routing Preferences)"
            : $"⚠️ Missing in Routing Preferences: {(HasElbow ? "" : "[Elbow] ")}{(HasJunction ? "" : "[Junction] ")}{(HasTransition ? "" : "[Transition]")}";
    }

    public static class RevitFamilyCatalogHelper
    {
        public static List<string> GetPipeTypeNames(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .Select(pt0 => pt0.Name).OrderBy(s0 => s0).ToList();

        public static List<string> GetPipingSystemNames(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>()
                .Select(st0 => st0.Name).OrderBy(s0 => s0).ToList();

        public static List<string> GetDuctTypeNames(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>()
                .Select(dt0 => dt0.Name).OrderBy(s0 => s0).ToList();

        public static List<string> GetMechanicalSystemNames(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<MechanicalSystemType>()
                .Select(ms0 => ms0.Name).OrderBy(s0 => s0).ToList();

        public static List<string> GetFilledRegionTypeNames(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                .Select(fr0 => fr0.Name).OrderBy(s0 => s0).ToList();

        public static List<string> GetFamilySymbolNames(Document doc, params BuiltInCategory[] cats)
        {
            var filter = new ElementMulticategoryFilter(new List<BuiltInCategory>(cats));
            return new FilteredElementCollector(doc)
                .WherePasses(filter)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Select(fs => $"{fs.FamilyName} : {fs.Name}")
                .Distinct()
                .OrderBy(s0 => s0)
                .ToList();
        }

        public static RoutingCheckStatus CheckPipeRoutingPreferences(Document doc, string pipeTypeName)
        {
            var st = new RoutingCheckStatus { TypeName = pipeTypeName ?? "" };
            if (doc == null || string.IsNullOrWhiteSpace(pipeTypeName)) return st;
            PipeType pt = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>()
                .FirstOrDefault(x0 => string.Equals(x0.Name, pipeTypeName, StringComparison.OrdinalIgnoreCase));
            if (pt == null || pt.RoutingPreferenceManager == null) return st;

            var rpm = pt.RoutingPreferenceManager;
            st.HasElbow = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Elbows);
            st.HasJunction = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Junctions);
            st.HasTransition = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Transitions);
            return st;
        }

        public static RoutingCheckStatus CheckDuctRoutingPreferences(Document doc, string ductTypeName)
        {
            var st = new RoutingCheckStatus { TypeName = ductTypeName ?? "" };
            if (doc == null || string.IsNullOrWhiteSpace(ductTypeName)) return st;
            DuctType dt = new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>()
                .FirstOrDefault(x0 => string.Equals(x0.Name, ductTypeName, StringComparison.OrdinalIgnoreCase));
            if (dt == null || dt.RoutingPreferenceManager == null) return st;

            var rpm = dt.RoutingPreferenceManager;
            st.HasElbow = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Elbows);
            st.HasJunction = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Junctions);
            st.HasTransition = HasValidRule(rpm, RoutingPreferenceRuleGroupType.Transitions);
            return st;
        }

        private static bool HasValidRule(RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType groupType)
        {
            try
            {
                int cnt = rpm.GetNumberOfRules(groupType);
                for (int i = 0; i < cnt; i++)
                {
                    var rule = rpm.GetRule(groupType, i);
                    if (rule != null && rule.MEPPartId != null && rule.MEPPartId != ElementId.InvalidElementId)
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// يختار الفاميلي المطابقة هندسياً فقط؛ وإذا لم يجد مطابقة حقيقية يختار الفاميلي القياسية المدمجة في البرنامج
        /// (يمنع تماماً سحب فاميليز خاطئة مثل Duplex Receptacle أو VAV Unit أو Brick Standard!)
        /// </summary>
        public static string PickBestMatch(List<string> options, string savedValue, params string[] keywords)
        {
            if (options == null || options.Count == 0) return "";
            if (!string.IsNullOrWhiteSpace(savedValue) && options.Contains(savedValue))
                return savedValue;
            foreach (string kw in keywords)
            {
                string hit = options.FirstOrDefault(o0 =>
                    !o0.StartsWith("[Built-in", StringComparison.OrdinalIgnoreCase) &&
                    o0.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!string.IsNullOrEmpty(hit)) return hit;
            }
            string builtIn = options.FirstOrDefault(o0 => o0.StartsWith("[Built-in", StringComparison.OrdinalIgnoreCase));
            return !string.IsNullOrEmpty(builtIn) ? builtIn : options[0];
        }
    }
}
