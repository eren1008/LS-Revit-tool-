using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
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
        StandingPerson = 20,
        ReturnGrille = 21,
        LowReturnGrille = 22,
        DuctedSplitUnit = 23,
        FireExtinguisher = 24,
        GasCylinderBank = 25,
        GasDischargeNozzle = 26,
        GasReleasingPanel = 27,
        ManualReleaseAbort = 28,
        WallSplitIndoorUnit = 29,
        WallSplitOutdoorUnit = 30,
        LinearSlotDiffuserPlenum = 31,
        RoofChillerUnit = 32,
        ChilledWaterPump = 33,
        RoofAirHandlingUnit = 34,
        ChilledWaterFcu = 35,
        ElevatorCab = 36,
        CarEntryGate = 37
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
        public bool CenterVertically { get; set; }
        public string[] OfficialLibraryGlobs { get; set; } = new string[0];
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }
    }

    /// <summary>
    /// محرك الفاميليز القياسية المدمج (v1.5.0):
    /// 1) يبحث أولاً عن فاميليز Autodesk الأصلية المثبّتة على الجهاز (Sprinkler Pendent, Volume Damper, Diffuser...) ويحمّلها تلقائياً
    /// 2) وإذا لم تتوفر مكتبة Autodesk: يولّد فاميليز .rfa قياسية حقيقية ثلاثية الأبعاد بمجسمات هندسية واقعية
    ///    ومزودة بـ MEP Connectors حقيقية (PipeConnector للرشاش، و2 DuctConnector للـ VCD في منتصف الصاج، وDuctConnector للديفيوزر)
    ///    حتى يرتبط كل شيء فعلياً بالشبكة وتعمل ميزة TAB على كامل الرسمة!
    /// </summary>
    public static class BuiltInStandardFamilyEngine
    {
        public const string BuiltInOptionLabel = "[Built-in Standard — MEP AUTO BIM]";

        public static string FamiliesCacheFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepAutoBim",
            "StandardFamilies_v3");

        private static readonly Dictionary<StandardMepFamilyKind, StandardFamilySpec> Specs =
            new Dictionary<StandardMepFamilyKind, StandardFamilySpec>
            {
                { StandardMepFamilyKind.PendentSprinkler,     new StandardFamilySpec { Kind = StandardMepFamilyKind.PendentSprinkler,     FamilyFileName = "MepAutoBim_Sprinkler_Pendent_v3",  SymbolCode = "SPK",  TargetCategory = BuiltInCategory.OST_Sprinklers,          WidthMm = 64,   DepthMm = 64,  HeightMm = 95,   IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new[] { "*Sprinkler*Pendent*.rfa", "*Pendent*Sprinkler*.rfa", "*Sprinkler*.rfa" }, R = 220, G = 38,  B = 38  } },
                { StandardMepFamilyKind.UprightSprinkler,     new StandardFamilySpec { Kind = StandardMepFamilyKind.UprightSprinkler,     FamilyFileName = "MepAutoBim_Sprinkler_Upright_v3",  SymbolCode = "SPKU", TargetCategory = BuiltInCategory.OST_Sprinklers,          WidthMm = 64,   DepthMm = 64,  HeightMm = 95,   IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new[] { "*Sprinkler*Upright*.rfa", "*Upright*Sprinkler*.rfa" }, R = 200, G = 30,  B = 30  } },
                { StandardMepFamilyKind.FireHoseCabinet,      new StandardFamilySpec { Kind = StandardMepFamilyKind.FireHoseCabinet,      FamilyFileName = "MepAutoBim_FHC_Cabinet_v6",        SymbolCode = "FHC",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 800,  DepthMm = 260, HeightMm = 800,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 220, G = 20,  B = 20  } },
                { StandardMepFamilyKind.ZoneControlValve,     new StandardFamilySpec { Kind = StandardMepFamilyKind.ZoneControlValve,     FamilyFileName = "MepAutoBim_ZCV_Assembly_v3",       SymbolCode = "ZCV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 260,  DepthMm = 180, HeightMm = 200,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Gate*Valve*.rfa", "*Butterfly*Valve*.rfa" }, R = 220, G = 55,  B = 20  } },
                { StandardMepFamilyKind.TestDrainValve,       new StandardFamilySpec { Kind = StandardMepFamilyKind.TestDrainValve,       FamilyFileName = "MepAutoBim_TDV_Valve_v3",          SymbolCode = "TDV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 160,  DepthMm = 120, HeightMm = 140,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Ball*Valve*.rfa", "*Drain*Valve*.rfa" }, R = 200, G = 80,  B = 20  } },
                { StandardMepFamilyKind.PressureReducingValve,new StandardFamilySpec { Kind = StandardMepFamilyKind.PressureReducingValve,FamilyFileName = "MepAutoBim_PRV_Valve_v3",          SymbolCode = "PRV",  TargetCategory = BuiltInCategory.OST_PipeAccessory,       WidthMm = 220,  DepthMm = 160, HeightMm = 180,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Pressure*Reducing*.rfa", "*PRV*.rfa" }, R = 190, G = 45,  B = 90  } },
                { StandardMepFamilyKind.BreechingInlet,       new StandardFamilySpec { Kind = StandardMepFamilyKind.BreechingInlet,       FamilyFileName = "MepAutoBim_Breeching_Inlet_v3",    SymbolCode = "FDC",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 450,  DepthMm = 250, HeightMm = 400,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new[] { "*Siamese*.rfa", "*Fire*Department*Connection*.rfa" }, R = 220, G = 20,  B = 20  } },
                { StandardMepFamilyKind.SupplyDiffuser,       new StandardFamilySpec { Kind = StandardMepFamilyKind.SupplyDiffuser,       FamilyFileName = "MepAutoBim_Supply_Diffuser_v3",    SymbolCode = "SCD",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 600,  DepthMm = 600, HeightMm = 140,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new[] { "*Supply*Diffuser*Round*.rfa", "*Supply*Diffuser*.rfa" }, R = 25,  G = 140, B = 220 } },
                { StandardMepFamilyKind.SmokeGrille,          new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeGrille,          FamilyFileName = "MepAutoBim_Smoke_Grille_v3",       SymbolCode = "SMG",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 600,  DepthMm = 300, HeightMm = 140,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new[] { "*Exhaust*Grill*.rfa", "*Return*Diffuser*.rfa" }, R = 35,  G = 165, B = 155 } },
                { StandardMepFamilyKind.VolumeDamperVcd,      new StandardFamilySpec { Kind = StandardMepFamilyKind.VolumeDamperVcd,      FamilyFileName = "MepAutoBim_Damper_VCD_v3",         SymbolCode = "VCD",  TargetCategory = BuiltInCategory.OST_DuctAccessory,       WidthMm = 140,  DepthMm = 300, HeightMm = 250,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Balancing*Damper*Rect*.rfa", "*Volume*Damper*Rect*.rfa", "*Damper*Rect*.rfa" }, R = 40,  G = 125, B = 205 } },
                { StandardMepFamilyKind.FireSmokeDamperFsd,   new StandardFamilySpec { Kind = StandardMepFamilyKind.FireSmokeDamperFsd,   FamilyFileName = "MepAutoBim_Damper_FSD_v3",         SymbolCode = "FSD",  TargetCategory = BuiltInCategory.OST_DuctAccessory,       WidthMm = 180,  DepthMm = 350, HeightMm = 300,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Fire*Damper*Rect*.rfa", "*Fire*Smoke*Damper*.rfa" }, R = 225, G = 70,  B = 20  } },
                { StandardMepFamilyKind.SmokeFanSef,          new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeFanSef,          FamilyFileName = "MepAutoBim_Smoke_Fan_SEF_v3",      SymbolCode = "SEF",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 1000, DepthMm = 800, HeightMm = 700,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new[] { "*Inline*Fan*.rfa", "*Exhaust*Fan*.rfa" }, R = 20,  G = 135, B = 135 } },
                { StandardMepFamilyKind.SmokeDetector,        new StandardFamilySpec { Kind = StandardMepFamilyKind.SmokeDetector,        FamilyFileName = "MepAutoBim_Smoke_Detector_SD_v3",  SymbolCode = "SD",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 110,  DepthMm = 110, HeightMm = 50,   IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new[] { "*Smoke*Detector*.rfa" }, R = 215, G = 45,  B = 45  } },
                { StandardMepFamilyKind.HeatDetector,         new StandardFamilySpec { Kind = StandardMepFamilyKind.HeatDetector,         FamilyFileName = "MepAutoBim_Heat_Detector_HD_v3",   SymbolCode = "HD",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 110,  DepthMm = 110, HeightMm = 50,   IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new[] { "*Heat*Detector*.rfa" }, R = 235, G = 115, B = 20  } },
                { StandardMepFamilyKind.CoSensor,             new StandardFamilySpec { Kind = StandardMepFamilyKind.CoSensor,             FamilyFileName = "MepAutoBim_CO_Sensor_v3",          SymbolCode = "CO",   TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 130,  DepthMm = 85,  HeightMm = 50,   IsCylinder = false, CenterVertically = false, R = 15,  G = 180, B = 195 } },
                { StandardMepFamilyKind.ManualCallPoint,      new StandardFamilySpec { Kind = StandardMepFamilyKind.ManualCallPoint,      FamilyFileName = "MepAutoBim_MCP_BreakGlass_v3",     SymbolCode = "MCP",  TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 100,  DepthMm = 55,  HeightMm = 100,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 225, G = 25,  B = 25  } },
                { StandardMepFamilyKind.HornStrobeSiren,      new StandardFamilySpec { Kind = StandardMepFamilyKind.HornStrobeSiren,      FamilyFileName = "MepAutoBim_Horn_Strobe_Siren_v3",  SymbolCode = "H/S",  TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 125,  DepthMm = 65,  HeightMm = 125,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 195, G = 45,  B = 165 } },
                { StandardMepFamilyKind.EmergencyLight,       new StandardFamilySpec { Kind = StandardMepFamilyKind.EmergencyLight,       FamilyFileName = "MepAutoBim_Emergency_Light_v3",    SymbolCode = "EM",   TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 320,  DepthMm = 110, HeightMm = 60,   IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 230, G = 160, B = 15  } },
                { StandardMepFamilyKind.ExitSign,             new StandardFamilySpec { Kind = StandardMepFamilyKind.ExitSign,             FamilyFileName = "MepAutoBim_EXIT_Sign_v3",          SymbolCode = "EXIT", TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 360,  DepthMm = 50,  HeightMm = 180,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 16,  G = 175, B = 85  } },
                { StandardMepFamilyKind.EscapeDirectionSign,  new StandardFamilySpec { Kind = StandardMepFamilyKind.EscapeDirectionSign,  FamilyFileName = "MepAutoBim_Escape_Dir_Sign_v3",    SymbolCode = "ESC",  TargetCategory = BuiltInCategory.OST_LightingFixtures,    WidthMm = 360,  DepthMm = 50,  HeightMm = 180,  IsCylinder = false, CenterVertically = false, R = 16,  G = 175, B = 85  } },
                { StandardMepFamilyKind.StandingPerson,       new StandardFamilySpec { Kind = StandardMepFamilyKind.StandingPerson,       FamilyFileName = "MepAutoBim_Standing_Person_v3",    SymbolCode = "MAN",  TargetCategory = BuiltInCategory.OST_Entourage,           WidthMm = 440,  DepthMm = 280, HeightMm = 1720, IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new[] { "*RPC*Male*.rfa", "*RPC*Female*.rfa", "*Person*.rfa" }, R = 30,  G = 144, B = 255 } },
                { StandardMepFamilyKind.ReturnGrille,         new StandardFamilySpec { Kind = StandardMepFamilyKind.ReturnGrille,         FamilyFileName = "MepAutoBim_Return_Grille_v4",      SymbolCode = "RCD",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 600,  DepthMm = 600, HeightMm = 140,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new[] { "*Return*Diffuser*Round*.rfa", "*Return*Diffuser*.rfa" }, R = 16,  G = 175, B = 115 } },
                { StandardMepFamilyKind.LowReturnGrille,      new StandardFamilySpec { Kind = StandardMepFamilyKind.LowReturnGrille,      FamilyFileName = "MepAutoBim_Low_Return_Grille_v4",  SymbolCode = "LRG",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 140,  DepthMm = 600, HeightMm = 300,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new string[0], R = 14,  G = 155, B = 125 } },
                { StandardMepFamilyKind.DuctedSplitUnit,      new StandardFamilySpec { Kind = StandardMepFamilyKind.DuctedSplitUnit,      FamilyFileName = "MepAutoBim_Ducted_Split_FCU_v4",   SymbolCode = "DS",   TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 950,  DepthMm = 550, HeightMm = 280,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new string[0], R = 25,  G = 110, B = 215 } },
                { StandardMepFamilyKind.FireExtinguisher,     new StandardFamilySpec { Kind = StandardMepFamilyKind.FireExtinguisher,     FamilyFileName = "MepAutoBim_Fire_Extinguisher_v5",  SymbolCode = "FE",   TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 170,  DepthMm = 170, HeightMm = 560,  IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 225, G = 28,  B = 28  } },
                { StandardMepFamilyKind.GasCylinderBank,      new StandardFamilySpec { Kind = StandardMepFamilyKind.GasCylinderBank,      FamilyFileName = "MepAutoBim_Gas_Cylinder_v4",       SymbolCode = "CYL",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 280,  DepthMm = 280, HeightMm = 1480, IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 195, G = 35,  B = 45  } },
                { StandardMepFamilyKind.GasDischargeNozzle,   new StandardFamilySpec { Kind = StandardMepFamilyKind.GasDischargeNozzle,   FamilyFileName = "MepAutoBim_Gas_Nozzle_v4",         SymbolCode = "NZL",  TargetCategory = BuiltInCategory.OST_Sprinklers,          WidthMm = 90,   DepthMm = 90,  HeightMm = 110,  IsCylinder = true,  CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 185, G = 45,  B = 195 } },
                { StandardMepFamilyKind.GasReleasingPanel,    new StandardFamilySpec { Kind = StandardMepFamilyKind.GasReleasingPanel,    FamilyFileName = "MepAutoBim_Gas_Panel_v4",          SymbolCode = "GRCP", TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 450,  DepthMm = 140, HeightMm = 550,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 215, G = 35,  B = 45  } },
                { StandardMepFamilyKind.ManualReleaseAbort,   new StandardFamilySpec { Kind = StandardMepFamilyKind.ManualReleaseAbort,   FamilyFileName = "MepAutoBim_Manual_Release_v4",     SymbolCode = "MRS",  TargetCategory = BuiltInCategory.OST_FireAlarmDevices,    WidthMm = 180,  DepthMm = 65,  HeightMm = 120,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 235, G = 165, B = 20  } },
                { StandardMepFamilyKind.WallSplitIndoorUnit,  new StandardFamilySpec { Kind = StandardMepFamilyKind.WallSplitIndoorUnit,  FamilyFileName = "MepAutoBim_Wall_Split_IDU_v4",     SymbolCode = "IDU",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 1050, DepthMm = 240, HeightMm = 310,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new string[0], R = 30,  G = 140, B = 225 } },
                { StandardMepFamilyKind.WallSplitOutdoorUnit, new StandardFamilySpec { Kind = StandardMepFamilyKind.WallSplitOutdoorUnit, FamilyFileName = "MepAutoBim_Split_ODU_v4",          SymbolCode = "ODU",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 850,  DepthMm = 340, HeightMm = 680,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 60,  G = 110, B = 165 } },
                { StandardMepFamilyKind.LinearSlotDiffuserPlenum, new StandardFamilySpec { Kind = StandardMepFamilyKind.LinearSlotDiffuserPlenum, FamilyFileName = "MepAutoBim_Linear_Slot_Plenum_v5", SymbolCode = "LSD",  TargetCategory = BuiltInCategory.OST_DuctTerminal,        WidthMm = 1200, DepthMm = 160, HeightMm = 250,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 14,  G = 165, B = 233 } },
                { StandardMepFamilyKind.RoofChillerUnit,          new StandardFamilySpec { Kind = StandardMepFamilyKind.RoofChillerUnit,          FamilyFileName = "MepAutoBim_Roof_Chiller_v7",       SymbolCode = "CH",   TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 4200, DepthMm = 2100, HeightMm = 2200, IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 20,  G = 95,  B = 185 } },
                { StandardMepFamilyKind.ChilledWaterPump,         new StandardFamilySpec { Kind = StandardMepFamilyKind.ChilledWaterPump,         FamilyFileName = "MepAutoBim_CHW_Pump_v7",           SymbolCode = "CHWP", TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 1100, DepthMm = 650,  HeightMm = 750,  IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 15,  G = 135, B = 180 } },
                { StandardMepFamilyKind.RoofAirHandlingUnit,      new StandardFamilySpec { Kind = StandardMepFamilyKind.RoofAirHandlingUnit,      FamilyFileName = "MepAutoBim_Roof_AHU_v7",           SymbolCode = "AHU",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 3600, DepthMm = 1850, HeightMm = 1650, IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 32,  G = 148, B = 195 } },
                { StandardMepFamilyKind.ChilledWaterFcu,          new StandardFamilySpec { Kind = StandardMepFamilyKind.ChilledWaterFcu,          FamilyFileName = "MepAutoBim_CHW_FCU_v7",            SymbolCode = "FCU",  TargetCategory = BuiltInCategory.OST_MechanicalEquipment, WidthMm = 1050, DepthMm = 560,  HeightMm = 280,  IsCylinder = false, CenterVertically = true,  OfficialLibraryGlobs = new string[0], R = 16,  G = 142, B = 200 } },
                { StandardMepFamilyKind.ElevatorCab,              new StandardFamilySpec { Kind = StandardMepFamilyKind.ElevatorCab,              FamilyFileName = "MepAutoBim_Elevator_Cab_v8",       SymbolCode = "ELEV", TargetCategory = BuiltInCategory.OST_GenericModel,        WidthMm = 1550, DepthMm = 1550, HeightMm = 2350, IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 70,  G = 115, B = 155 } },
                { StandardMepFamilyKind.CarEntryGate,             new StandardFamilySpec { Kind = StandardMepFamilyKind.CarEntryGate,             FamilyFileName = "MepAutoBim_Car_Entry_Gate_v8",     SymbolCode = "GATE", TargetCategory = BuiltInCategory.OST_GenericModel,        WidthMm = 3600, DepthMm = 320,  HeightMm = 2750, IsCylinder = false, CenterVertically = false, OfficialLibraryGlobs = new string[0], R = 215, G = 145, B = 25  } }
            };

        public static StandardFamilySpec GetSpec(StandardMepFamilyKind kind) => Specs[kind];

        public static bool IsBuiltInSelection(string mappedValue)
        {
            return string.IsNullOrWhiteSpace(mappedValue) ||
                   mappedValue.StartsWith("[Built-in", StringComparison.OrdinalIgnoreCase) ||
                   mappedValue.StartsWith("(", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// حارس أمان صارم يمنع تماماً وضع معدات تكييف (مثل VAV Unit - Parallel Fan أو AHU أو FCU)
        /// داخل شبكة مكافحة الحريق (مثل Breeching Inlet أو FHC) حتى لو كانت محفوظة مسبقاً في ملف الإعدادات!
        /// </summary>
        public static bool IsForbiddenFamilyForKind(StandardMepFamilyKind kind, string familyOrTypeName)
        {
            if (string.IsNullOrWhiteSpace(familyOrTypeName)) return false;
            string n = familyOrTypeName.ToLowerInvariant();

            bool isFireKind =
                kind == StandardMepFamilyKind.PendentSprinkler ||
                kind == StandardMepFamilyKind.UprightSprinkler ||
                kind == StandardMepFamilyKind.FireHoseCabinet ||
                kind == StandardMepFamilyKind.ZoneControlValve ||
                kind == StandardMepFamilyKind.TestDrainValve ||
                kind == StandardMepFamilyKind.PressureReducingValve ||
                kind == StandardMepFamilyKind.BreechingInlet ||
                kind == StandardMepFamilyKind.FireExtinguisher ||
                kind == StandardMepFamilyKind.GasCylinderBank ||
                kind == StandardMepFamilyKind.GasDischargeNozzle;

            if (isFireKind)
            {
                string[] blockedInFire =
                {
                    "vav", "variable air", "parallel fan", "fan powered", "ahu", "air handling",
                    "fcu", "fan coil", "ducted split", "diffuser", "grille", "chiller", "boiler",
                    "receptacle", "duplex", "gfci", "brick", "lighting"
                };
                foreach (string b in blockedInFire)
                    if (n.Contains(b)) return true;
            }
            return false;
        }

        /// <summary>
        /// يجهّز المكتبة القياسية .rfa خارج أي Transaction (ينسخ الفاميليز الرسمية من مكتبة Autodesk إن وُجدت، وإلا يبني فاميليز واقعية مع MEP Connectors!)
        /// </summary>
        public static int PrebuildStandardRfaLibrary(RevitAppServices app, params StandardMepFamilyKind[] kinds)
        {
            if (app == null) return 0;
            Directory.CreateDirectory(FamiliesCacheFolder);

            string baseRft = LocateBestFamilyTemplate(app);
            var targetList = (kinds != null && kinds.Length > 0)
                ? kinds
                : (StandardMepFamilyKind[])Enum.GetValues(typeof(StandardMepFamilyKind));

            int ready = 0;
            foreach (var k in targetList)
            {
                var spec = Specs[k];
                string rfaPath = Path.Combine(FamiliesCacheFolder, spec.FamilyFileName + ".rfa");
                if (File.Exists(rfaPath) && new FileInfo(rfaPath).Length > 10000)
                {
                    ready++;
                    continue;
                }

                // 1) أولاً: البحث عن الفاميلي الرسمية من مكتبة Autodesk Revit المثبّتة على الجهاز
                string officialHit = FindOfficialAutodeskLibraryRfa(app, spec.OfficialLibraryGlobs);
                if (!string.IsNullOrEmpty(officialHit))
                {
                    try
                    {
                        File.Copy(officialHit, rfaPath, overwrite: true);
                        ready++;
                        continue;
                    }
                    catch { }
                }

                // 2) ثانياً: بناء فاميلي .rfa واقعية ثلاثية الأبعاد مع MEP Connectors حقيقية!
                if (!string.IsNullOrEmpty(baseRft) && TryBuildRealisticMepRfaFile(app, baseRft, spec, rfaPath))
                    ready++;
            }
            return ready;
        }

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

        public static FamilySymbol ResolveOrLoadStandardSymbol(Document doc, StandardMepFamilyKind kind, string mappedName)
        {
            if (doc == null) return null;
            var spec = Specs[kind];

            // 1. إذا اختار المهندس فاميلي محددة من المشروع يدوياً (مع حارس يمنع VAV/Fan داخل الحريق!)
            if (!IsBuiltInSelection(mappedName) && !IsForbiddenFamilyForKind(kind, mappedName))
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

            // 2. هل الفاميلي القياسية v2 محمّلة بالفعل في المشروع؟
            var existingStd = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs => string.Equals(fs.FamilyName, spec.FamilyFileName, StringComparison.OrdinalIgnoreCase));
            if (existingStd != null)
            {
                if (!existingStd.IsActive) existingStd.Activate();
                return existingStd;
            }

            // 3. تحميل ملف .rfa من الكاش (الذي يضم إما الفاميلي الرسمية من Autodesk أو الفاميلي الواقعية v2 بكونكتورات حقيقية)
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
            double? overrideDepthMm = null,
            bool draw2DSymbol = true)
        {
            if (doc == null || lvl == null) return null;
            var spec = Specs[kind];

            Element placed = null;
            FamilySymbol sym = ResolveOrLoadStandardSymbol(doc, kind, mappedName);

            // حماية صارمة: رفض أي فاميلي Wall-Hosted أو Ceiling-Hosted (التي تختفي أو تفشل عند وضعها بدون Host) واستبدالها فوراً بمجسمنا القياسي!
            if (sym != null)
            {
                try
                {
                    var ptType = sym.Family != null ? sym.Family.FamilyPlacementType : FamilyPlacementType.OneLevelBased;
                    if (ptType == FamilyPlacementType.OneLevelBasedHosted || ptType == FamilyPlacementType.TwoLevelsBased)
                        sym = null;
                }
                catch { }
            }

            if (sym != null)
            {
                try
                {
                    if (!sym.IsActive) sym.Activate();
                    FamilyInstance fi = doc.Create.NewFamilyInstance(locationFeet, sym, lvl, StructuralType.NonStructural);
                    if (fi != null)
                    {
                        // ضبط المنسوب بدقة لأن بعض الفاميليز تستند إلى Level Elevation
                        try
                        {
                            Parameter pOff = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                                ?? fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                            if (pOff != null && !pOff.IsReadOnly)
                                pOff.Set(locationFeet.Z - lvl.Elevation);
                        }
                        catch { }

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

            if (placed == null)
            {
                placed = CreateRealistic3DDirectShape(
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

                if (draw2DSymbol && targetPlanView != null)
                    DrawStandard2DPlanSymbol(doc, targetPlanView, spec, locationFeet, rotRad, lvl.Elevation);
            }

            return placed;
        }

        /// <summary>
        /// يولّد مسبقاً ملفات VCD مطابقة تماماً لأبعاد الصاج القياسية (مثلاً 200x200، 250x200، 300x200...)
        /// حتى يركب الدامبر بداخل الصاج بنفس مقاسه بالضبط بدون أي Transitions منتفخة قبله أو بعده!
        /// </summary>
        public static void PrebuildExactSizedVcdVariants(RevitAppServices app)
        {
            if (app == null) return;
            Directory.CreateDirectory(FamiliesCacheFolder);
            string baseRft = LocateBestFamilyTemplate(app);
            if (string.IsNullOrEmpty(baseRft)) return;

            int[,] commonSizes =
            {
                { 200, 200 }, { 250, 200 }, { 300, 200 }, { 350, 200 }, { 400, 200 }, { 450, 200 }, { 500, 200 },
                { 250, 250 }, { 300, 250 }, { 350, 250 }, { 400, 250 }, { 450, 250 }, { 500, 250 },
                { 300, 300 }, { 350, 300 }, { 400, 300 }, { 450, 300 }, { 500, 300 },
                { 400, 350 }, { 400, 400 }, { 500, 350 }, { 500, 400 }
            };

            for (int i = 0; i < commonSizes.GetLength(0); i++)
            {
                int w = commonSizes[i, 0];
                int h = commonSizes[i, 1];
                string famName = $"MepAutoBim_VCD_{w}x{h}_v4";
                string rfaPath = Path.Combine(FamiliesCacheFolder, famName + ".rfa");
                if (File.Exists(rfaPath) && new FileInfo(rfaPath).Length > 10000) continue;

                var spec = new StandardFamilySpec
                {
                    Kind = StandardMepFamilyKind.VolumeDamperVcd,
                    FamilyFileName = famName,
                    SymbolCode = "VCD",
                    TargetCategory = BuiltInCategory.OST_DuctAccessory,
                    WidthMm = 120.0,   // طول الدامبر على محور الصاج X
                    DepthMm = w,       // عرض الصاج Y بالضبط
                    HeightMm = h,      // ارتفاع الصاج Z بالضبط
                    IsCylinder = false,
                    CenterVertically = true,
                    R = 40, G = 125, B = 205
                };
                TryBuildRealisticMepRfaFile(app, baseRft, spec, rfaPath);
            }
        }

        /// <summary>
        /// يضع Volume Control Damper (VCD) بمقاس مطابق تماماً لمقاس الصاج (bW × bH) بدون أي فرق مقاس أو مساليب زائدة!
        /// </summary>
        public static Element PlaceExactSizedInlineVcd(
            Document doc,
            string mappedVcdName,
            XYZ locationFeet,
            Level lvl,
            double rotRad,
            double ductWidthMm,
            double ductHeightMm,
            string mark,
            string comments,
            string runTag)
        {
            if (doc == null || lvl == null) return null;

            int snapW = Math.Max(200, Math.Min(500, (int)(Math.Round(ductWidthMm / 50.0) * 50.0)));
            int snapH = Math.Max(200, Math.Min(400, (int)(Math.Round(ductHeightMm / 50.0) * 50.0)));
            if (snapW < snapH) { int tmp = snapW; snapW = snapH; snapH = tmp; }

            FamilySymbol chosenSym = null;

            // 1. إذا اختار المستخدم فاميلي VCD مخصصة (بارامترية) من المشروع
            if (!IsBuiltInSelection(mappedVcdName))
            {
                chosenSym = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => string.Equals($"{fs.FamilyName} : {fs.Name}", mappedVcdName, StringComparison.OrdinalIgnoreCase));
            }

            // 2. وإلا نحمّل نسخة الـ VCD المطابقة تماماً للمقاس (MepAutoBim_VCD_{W}x{H}_v4)
            if (chosenSym == null)
            {
                string exactFamName = $"MepAutoBim_VCD_{snapW}x{snapH}_v4";
                chosenSym = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => string.Equals(fs.FamilyName, exactFamName, StringComparison.OrdinalIgnoreCase));

                if (chosenSym == null)
                {
                    string rfaPath = Path.Combine(FamiliesCacheFolder, exactFamName + ".rfa");
                    if (File.Exists(rfaPath))
                    {
                        try
                        {
                            if (doc.LoadFamily(rfaPath, out Family fam) && fam != null)
                            {
                                ElementId sid = fam.GetFamilySymbolIds().FirstOrDefault();
                                if (sid != null) chosenSym = doc.GetElement(sid) as FamilySymbol;
                            }
                        }
                        catch { }
                    }
                }
            }

            if (chosenSym != null)
            {
                try
                {
                    if (!chosenSym.IsActive) chosenSym.Activate();
                    FamilyInstance fi = doc.Create.NewFamilyInstance(locationFeet, chosenSym, lvl, StructuralType.NonStructural);
                    if (fi != null)
                    {
                        try
                        {
                            Parameter pOff = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                                ?? fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                            if (pOff != null && !pOff.IsReadOnly) pOff.Set(locationFeet.Z - lvl.Elevation);
                        }
                        catch { }

                        if (Math.Abs(rotRad) > 1e-4)
                        {
                            Line axis = Line.CreateBound(locationFeet, locationFeet + XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, fi.Id, axis, rotRad);
                        }

                        // ضبط البارامترات أيضاً لو كانت الفاميلي بارامترية من المشروع
                        try
                        {
                            Parameter pw = fi.LookupParameter("Duct Width") ?? fi.LookupParameter("Width");
                            Parameter ph = fi.LookupParameter("Duct Height") ?? fi.LookupParameter("Height");
                            if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(ductWidthMm));
                            if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(ductHeightMm));
                        }
                        catch { }

                        try
                        {
                            Parameter pm = fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                            if (pm != null && !pm.IsReadOnly) pm.Set(mark ?? "VCD");
                        }
                        catch { }

                        AutoSheetAndViewManager.StampElementRunTag(fi, runTag, comments);
                        return fi;
                    }
                }
                catch { }
            }

            return PlaceStandardMepElement(
                doc, null, StandardMepFamilyKind.VolumeDamperVcd, mappedVcdName,
                locationFeet, lvl, rotRad, mark, comments, runTag,
                overrideWidthMm: ductWidthMm, overrideDepthMm: ductHeightMm, draw2DSymbol: false);
        }

        /// <summary>
        /// Prebuilds multi-size Linear Slot Diffuser + Side Plenum Box families (1200 / 1500 / 1800 / 2400 mm)
        /// for BOTH SupplyAir and ReturnAir so dimensions are always visible in Revit Properties and Return matches Supply!
        /// </summary>
        public static void PrebuildLinearSlotDiffuserVariants(RevitAppServices app)
        {
            if (app == null) return;
            Directory.CreateDirectory(FamiliesCacheFolder);
            string baseRft = LocateBestFamilyTemplate(app);
            if (string.IsNullOrEmpty(baseRft)) return;

            var variants = new[]
            {
                (LenMm: 1200, Slots: 2, CollarDiaMm: 200.0),
                (LenMm: 1500, Slots: 2, CollarDiaMm: 200.0),
                (LenMm: 1800, Slots: 3, CollarDiaMm: 250.0),
                (LenMm: 2400, Slots: 3, CollarDiaMm: 250.0)
            };

            foreach (var v in variants)
            {
                foreach (bool isRet in new[] { false, true })
                {
                    string famName = GetLinearSlotVariantFamilyName(v.LenMm, v.Slots, isRet);
                    string rfaPath = Path.Combine(FamiliesCacheFolder, famName + ".rfa");
                    if (File.Exists(rfaPath) && new FileInfo(rfaPath).Length > 10000) continue;

                    TryBuildLinearSlotVariantRfa(app, baseRft, famName, v.LenMm, v.Slots, v.CollarDiaMm, isRet, rfaPath);
                }
            }
        }

        public static string GetLinearSlotVariantFamilyName(int lenMm, int slotCount, bool isReturn)
        {
            string sysTag = isReturn ? "Return" : "Supply";
            int widthMm = slotCount >= 3 ? 160 : 120;
            return $"MepAutoBim_LSD_{lenMm}x{widthMm}_{slotCount}Slot_{sysTag}_v6";
        }

        public static Element PlaceMultiSizeLinearSlotDiffuser(
            Document doc,
            ViewPlan targetPlanView,
            string mappedOverrideName,
            XYZ locationFeet,
            Level lvl,
            double rotRad,
            int lenMm,
            int slotCount,
            bool isReturn,
            string mark,
            string comments,
            string runTag,
            double flowCfm)
        {
            if (doc == null || lvl == null) return null;

            // Snap to closest standard Linear Slot variant (1200 / 1500 / 1800 / 2400 mm)
            int snapLen = lenMm <= 1350 ? 1200 : (lenMm <= 1650 ? 1500 : (lenMm <= 2100 ? 1800 : 2400));
            int snapSlots = snapLen >= 1800 ? 3 : Math.Max(2, Math.Min(3, slotCount));
            string famName = GetLinearSlotVariantFamilyName(snapLen, snapSlots, isReturn);
            double ftLen = snapLen / 304.8;
            int faceW = snapSlots >= 3 ? 160 : 120;
            string sizeLabel = $"{snapLen}x{faceW}mm ({ftLen:0.#}ft, {snapSlots}-Slot {(isReturn ? "Return" : "Supply")})";

            FamilySymbol chosenSym = null;
            if (!IsBuiltInSelection(mappedOverrideName))
            {
                chosenSym = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => string.Equals($"{fs.FamilyName} : {fs.Name}", mappedOverrideName, StringComparison.OrdinalIgnoreCase));
            }

            if (chosenSym == null)
            {
                chosenSym = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => string.Equals(fs.FamilyName, famName, StringComparison.OrdinalIgnoreCase));

                if (chosenSym == null)
                {
                    string rfaPath = Path.Combine(FamiliesCacheFolder, famName + ".rfa");
                    if (File.Exists(rfaPath))
                    {
                        try
                        {
                            if (doc.LoadFamily(rfaPath, out Family fam) && fam != null)
                            {
                                ElementId sid = fam.GetFamilySymbolIds().FirstOrDefault();
                                if (sid != null) chosenSym = doc.GetElement(sid) as FamilySymbol;
                            }
                        }
                        catch { }
                    }
                }
            }

            if (chosenSym != null)
            {
                try
                {
                    if (!chosenSym.IsActive) chosenSym.Activate();
                    FamilyInstance fi = doc.Create.NewFamilyInstance(locationFeet, chosenSym, lvl, StructuralType.NonStructural);
                    if (fi != null)
                    {
                        try
                        {
                            Parameter pOff = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                                ?? fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                            if (pOff != null && !pOff.IsReadOnly) pOff.Set(locationFeet.Z - lvl.Elevation);
                        }
                        catch { }

                        if (Math.Abs(rotRad) > 1e-4)
                        {
                            Line axis = Line.CreateBound(locationFeet, locationFeet + XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, fi.Id, axis, rotRad);
                        }

                        if (flowCfm > 0.0)
                        {
                            double internalFlow = RevitUnitHelper.CfmToInternalFlow(flowCfm);
                            Parameter fp = fi.get_Parameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM)
                                ?? fi.LookupParameter("Flow")
                                ?? fi.LookupParameter("Airflow");
                            if (fp != null && !fp.IsReadOnly) fp.Set(internalFlow);
                        }

                        try
                        {
                            Parameter pm = fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                            if (pm != null && !pm.IsReadOnly) pm.Set(mark ?? (isReturn ? "LRD" : "LSD"));
                        }
                        catch { }

                        AutoSheetAndViewManager.StampElementRunTag(fi, runTag, $"{sizeLabel} | {comments}");
                        return fi;
                    }
                }
                catch { }
            }

            return PlaceStandardMepElement(
                doc, targetPlanView, StandardMepFamilyKind.LinearSlotDiffuserPlenum, mappedOverrideName,
                locationFeet, lvl, rotRad, mark, $"{sizeLabel} | {comments}", runTag, flowCfm: flowCfm);
        }

        private static bool TryBuildLinearSlotVariantRfa(
            RevitAppServices app, string rftPath, string famName, int lenMm, int slotCount, double collarDiaMm, bool isReturn, string outRfaPath)
        {
            Document famDoc = null;
            try
            {
                famDoc = app.NewFamilyDocument(rftPath);
                if (famDoc == null) return false;

                using (var tx = new Transaction(famDoc, $"Build {famName}"))
                {
                    tx.Start();
                    try
                    {
                        Category cat = famDoc.Settings.Categories.get_Item(BuiltInCategory.OST_DuctTerminal);
                        if (cat != null) famDoc.OwnerFamily.FamilyCategory = cat;
                    }
                    catch { }

                    double faceW = slotCount >= 3 ? 160.0 : 120.0;
                    double boxDepth = faceW + 40.0;
                    double boxH = 240.0;

                    // 1) Ceiling linear slot flange (Z = 0..24mm)
                    CreateBoxExtrusion(famDoc, 0.0, 0.0, 0.0, lenMm, faceW, 24.0);
                    // 2) Insulated Plenum Box directly above slot (Z = 24..264mm)
                    CreateBoxExtrusion(famDoc, 0.0, 0.0, 24.0, lenMm - 40.0, boxDepth, boxH);

                    // 3) Side Round Spigot Collar on +Y face of Plenum Box (Ø 200mm or Ø 250mm)
                    double collarRadFt = RevitUnitHelper.MmToFeet(collarDiaMm * 0.5);
                    double collarCenterZFt = RevitUnitHelper.MmToFeet(24.0 + boxH * 0.5);
                    double boxSideYFt = RevitUnitHelper.MmToFeet(boxDepth * 0.5);
                    double collarLenFt = RevitUnitHelper.MmToFeet(85.0);

                    try
                    {
                        Plane sidePlane = Plane.CreateByNormalAndOrigin(XYZ.BasisY, new XYZ(0.0, boxSideYFt, collarCenterZFt));
                        SketchPlane sp = SketchPlane.Create(famDoc, sidePlane);
                        var arr = new CurveArray();
                        arr.Append(Arc.Create(new XYZ(collarRadFt, boxSideYFt, collarCenterZFt), new XYZ(-collarRadFt, boxSideYFt, collarCenterZFt), new XYZ(0.0, boxSideYFt, collarCenterZFt + collarRadFt)));
                        arr.Append(Arc.Create(new XYZ(-collarRadFt, boxSideYFt, collarCenterZFt), new XYZ(collarRadFt, boxSideYFt, collarCenterZFt), new XYZ(0.0, boxSideYFt, collarCenterZFt - collarRadFt)));
                        var loops = new CurveArrArray();
                        loops.Append(arr);

                        Extrusion sideCollar = famDoc.FamilyCreate.NewExtrusion(true, loops, sp, collarLenFt);
                        famDoc.Regenerate();

                        Reference sideFaceRef = FindPlanarFaceRef(sideCollar, XYZ.BasisY);
                        if (sideFaceRef != null)
                        {
                            DuctSystemType sys = isReturn ? DuctSystemType.ReturnAir : DuctSystemType.SupplyAir;
                            ConnectorElement c = ConnectorElement.CreateDuctConnector(famDoc, sys, ConnectorProfileType.Round, sideFaceRef);
                            if (c != null)
                            {
                                Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                                if (pRad != null && !pRad.IsReadOnly) pRad.Set(collarRadFt);
                            }
                        }
                    }
                    catch { }

                    tx.Commit();
                }

                famDoc.SaveAs(outRfaPath, new SaveAsOptions { OverwriteExistingFile = true });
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

        /// <summary>
        /// Prebuilds mirror-symmetric exact-sized 45° Beveled Shoe Take-Offs (LH & RH, v7):
        /// • LH: 45° bevel flares toward +Y (upstream when local +Y points upstream)
        /// • RH: 45° bevel flares toward -Y (upstream when local -Y points upstream)
        /// • X spans -95mm (flush against main duct wall, zero gap) to +85mm (flush into branch duct)!
        /// </summary>
        public static void PrebuildBeveled45TakeoffVariants(RevitAppServices app)
        {
            if (app == null) return;
            Directory.CreateDirectory(FamiliesCacheFolder);
            string baseRft = LocateBestFamilyTemplate(app);
            if (string.IsNullOrEmpty(baseRft)) return;

            int[,] sizes =
            {
                { 150, 150 }, { 200, 150 }, { 250, 150 }, { 300, 150 }, { 350, 150 }, { 400, 150 },
                { 200, 200 }, { 250, 200 }, { 300, 200 }, { 350, 200 }, { 400, 200 }, { 450, 200 }, { 500, 200 },
                { 250, 250 }, { 300, 250 }, { 350, 250 }, { 400, 250 }, { 450, 250 }, { 500, 250 },
                { 300, 300 }, { 350, 300 }, { 400, 300 }, { 450, 300 }, { 500, 300 }, { 400, 350 }, { 500, 350 }
            };

            for (int i = 0; i < sizes.GetLength(0); i++)
            {
                int w = sizes[i, 0];
                int h = sizes[i, 1];
                foreach (bool bevelOnPosY in new[] { true, false })
                {
                    string hand = bevelOnPosY ? "LH" : "RH";
                    string famName = $"MepAutoBim_Takeoff45_{w}x{h}_{hand}_v7";
                    string rfaPath = Path.Combine(FamiliesCacheFolder, famName + ".rfa");
                    if (File.Exists(rfaPath) && new FileInfo(rfaPath).Length > 10000) continue;

                    TryBuildBeveled45TakeoffRfa(app, baseRft, famName, w, h, bevelOnPosY, rfaPath);
                }
            }
        }

        private static bool TryBuildBeveled45TakeoffRfa(
            RevitAppServices app, string rftPath, string famName, double branchWMm, double branchHMm, bool bevelOnPosY, string outRfaPath)
        {
            Document famDoc = null;
            try
            {
                famDoc = app.NewFamilyDocument(rftPath);
                if (famDoc == null) return false;

                using (var tx = new Transaction(famDoc, $"Build {famName}"))
                {
                    tx.Start();
                    try
                    {
                        Category cat = famDoc.Settings.Categories.get_Item(BuiltInCategory.OST_DuctAccessory);
                        if (cat != null) famDoc.OwnerFamily.FamilyCategory = cat;
                    }
                    catch { }

                    // Flush 45° Beveled Shoe Take-Off along +X (X = -95mm flush at main duct wall to X = +85mm at branch):
                    // Upstream side flares out by 110mm at exact 45° (tan 45° = 1.0)!
                    double xInFt = RevitUnitHelper.MmToFeet(-95.0);
                    double xOutFt = RevitUnitHelper.MmToFeet(85.0);
                    double halfWFt = RevitUnitHelper.MmToFeet(branchWMm * 0.5);
                    double bevelFlareFt = RevitUnitHelper.MmToFeet(110.0);
                    double bevelRunFt = RevitUnitHelper.MmToFeet(110.0);
                    double zBotFt = RevitUnitHelper.MmToFeet(-branchHMm * 0.5);
                    double hFt = RevitUnitHelper.MmToFeet(branchHMm);

                    var arr = new CurveArray();
                    if (bevelOnPosY)
                    {
                        // LH: 45° upstream flare on +Y side
                        XYZ pt1 = new XYZ(xInFt, -halfWFt, zBotFt);
                        XYZ pt2 = new XYZ(xOutFt, -halfWFt, zBotFt);
                        XYZ pt3 = new XYZ(xOutFt, halfWFt, zBotFt);
                        XYZ pt4 = new XYZ(xInFt + bevelRunFt, halfWFt, zBotFt);
                        XYZ pt5 = new XYZ(xInFt, halfWFt + bevelFlareFt, zBotFt);
                        arr.Append(Line.CreateBound(pt1, pt2));
                        arr.Append(Line.CreateBound(pt2, pt3));
                        arr.Append(Line.CreateBound(pt3, pt4));
                        arr.Append(Line.CreateBound(pt4, pt5));
                        arr.Append(Line.CreateBound(pt5, pt1));
                    }
                    else
                    {
                        // RH: 45° upstream flare on -Y side (exact mirror!)
                        XYZ pt1 = new XYZ(xInFt, -halfWFt - bevelFlareFt, zBotFt);
                        XYZ pt2 = new XYZ(xInFt + bevelRunFt, -halfWFt, zBotFt);
                        XYZ pt3 = new XYZ(xOutFt, -halfWFt, zBotFt);
                        XYZ pt4 = new XYZ(xOutFt, halfWFt, zBotFt);
                        XYZ pt5 = new XYZ(xInFt, halfWFt, zBotFt);
                        arr.Append(Line.CreateBound(pt1, pt2));
                        arr.Append(Line.CreateBound(pt2, pt3));
                        arr.Append(Line.CreateBound(pt3, pt4));
                        arr.Append(Line.CreateBound(pt4, pt5));
                        arr.Append(Line.CreateBound(pt5, pt1));
                    }

                    SketchPlane sp = SketchPlane.Create(famDoc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, zBotFt)));
                    var loops = new CurveArrArray();
                    loops.Append(arr);
                    famDoc.FamilyCreate.NewExtrusion(true, loops, sp, Math.Max(0.01, hFt));

                    tx.Commit();
                }

                famDoc.SaveAs(outRfaPath, new SaveAsOptions { OverwriteExistingFile = true });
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

        public static Element PlaceBeveled45TakeoffShoe(
            Document doc, XYZ centerPtFt, Level lvl, double branchRotRad, double branchWMm, double branchHMm, bool bevelOnPosY, string runTag)
        {
            if (doc == null || lvl == null) return null;
            int snapW = Math.Max(150, Math.Min(500, (int)(Math.Round(branchWMm / 50.0) * 50.0)));
            int snapH = Math.Max(150, Math.Min(350, (int)(Math.Round(branchHMm / 50.0) * 50.0)));
            if (snapW < snapH) { int tmp = snapW; snapW = snapH; snapH = tmp; }

            string hand = bevelOnPosY ? "LH" : "RH";
            string famName = $"MepAutoBim_Takeoff45_{snapW}x{snapH}_{hand}_v7";
            FamilySymbol sym = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs => string.Equals(fs.FamilyName, famName, StringComparison.OrdinalIgnoreCase));

            if (sym == null)
            {
                string rfaPath = Path.Combine(FamiliesCacheFolder, famName + ".rfa");
                if (File.Exists(rfaPath))
                {
                    try
                    {
                        if (doc.LoadFamily(rfaPath, out Family fam) && fam != null)
                        {
                            ElementId sid = fam.GetFamilySymbolIds().FirstOrDefault();
                            if (sid != null) sym = doc.GetElement(sid) as FamilySymbol;
                        }
                    }
                    catch { }
                }
            }

            if (sym == null) return null;

            try
            {
                if (!sym.IsActive) sym.Activate();
                FamilyInstance fi = doc.Create.NewFamilyInstance(centerPtFt, sym, lvl, StructuralType.NonStructural);
                if (fi != null)
                {
                    try
                    {
                        Parameter pOff = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                            ?? fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                        if (pOff != null && !pOff.IsReadOnly) pOff.Set(centerPtFt.Z - lvl.Elevation);
                    }
                    catch { }

                    if (Math.Abs(branchRotRad) > 1e-4)
                    {
                        Line axis = Line.CreateBound(centerPtFt, centerPtFt + XYZ.BasisZ);
                        ElementTransformUtils.RotateElement(doc, fi.Id, axis, branchRotRad);
                    }

                    AutoSheetAndViewManager.StampElementRunTag(fi, runTag, $"45° Beveled Shoe Take-Off ({hand}) {snapW}x{snapH}");
                    return fi;
                }
            }
            catch { }
            return null;
        }

        // =====================================================================
        // بناء فاميليز .rfa قياسية ثلاثية الأبعاد واقعية + MEP Connectors حقيقية!
        // =====================================================================
        private static bool TryBuildRealisticMepRfaFile(RevitAppServices app, string rftPath, StandardFamilySpec spec, string outRfaPath)
        {
            Document famDoc = null;
            try
            {
                famDoc = app.NewFamilyDocument(rftPath);
                if (famDoc == null) return false;

                using (var tx = new Transaction(famDoc, $"Build {spec.FamilyFileName}"))
                {
                    tx.Start();

                    try
                    {
                        Category cat = famDoc.Settings.Categories.get_Item(spec.TargetCategory);
                        if (cat != null) famDoc.OwnerFamily.FamilyCategory = cat;
                    }
                    catch { }

                    if (spec.Kind == StandardMepFamilyKind.PendentSprinkler || spec.Kind == StandardMepFamilyKind.UprightSprinkler)
                    {
                        BuildSprinklerGeometryAndPipeConnector(famDoc, isUpright: spec.Kind == StandardMepFamilyKind.UprightSprinkler);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.VolumeDamperVcd || spec.Kind == StandardMepFamilyKind.FireSmokeDamperFsd)
                    {
                        BuildInlineDamperGeometryAndDualConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.SupplyDiffuser || spec.Kind == StandardMepFamilyKind.SmokeGrille || spec.Kind == StandardMepFamilyKind.ReturnGrille)
                    {
                        DuctSystemType dSys = spec.Kind == StandardMepFamilyKind.SmokeGrille
                            ? DuctSystemType.ExhaustAir
                            : (spec.Kind == StandardMepFamilyKind.ReturnGrille ? DuctSystemType.ReturnAir : DuctSystemType.SupplyAir);
                        BuildDiffuserGeometryAndTopConnector(famDoc, spec.WidthMm, spec.DepthMm, dSys);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.LowReturnGrille)
                    {
                        BuildLowReturnWallGrilleAndRearConnector(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.DuctedSplitUnit)
                    {
                        BuildDuctedSplitUnitGeometryAndConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.FireHoseCabinet)
                    {
                        BuildFireHoseCabinetGeometryAndConnector(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.FireExtinguisher)
                    {
                        BuildFireExtinguisherGeometry(famDoc);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.GasCylinderBank)
                    {
                        BuildGasCylinderGeometryAndConnector(famDoc);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.GasDischargeNozzle)
                    {
                        BuildGasNozzleGeometryAndConnector(famDoc);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.WallSplitIndoorUnit)
                    {
                        BuildWallSplitIduGeometry(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.WallSplitOutdoorUnit)
                    {
                        BuildWallSplitOduGeometry(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.LinearSlotDiffuserPlenum)
                    {
                        BuildLinearSlotDiffuserWithSidePlenumBox(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.RoofChillerUnit)
                    {
                        BuildRoofChillerGeometryAndChwConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.ChilledWaterPump)
                    {
                        BuildChilledWaterPumpGeometryAndConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.RoofAirHandlingUnit)
                    {
                        BuildRoofAhuGeometryAndConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.ChilledWaterFcu)
                    {
                        BuildChilledWaterFcuGeometryAndConnectors(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.ElevatorCab)
                    {
                        BuildElevatorCabGeometry(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else if (spec.Kind == StandardMepFamilyKind.CarEntryGate)
                    {
                        BuildCarEntryGateGeometry(famDoc, spec.WidthMm, spec.DepthMm, spec.HeightMm);
                    }
                    else
                    {
                        BuildSimpleExtrusion(famDoc, spec);
                    }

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

        private static void BuildSprinklerGeometryAndPipeConnector(Document famDoc, bool isUpright)
        {
            double s = isUpright ? -1.0 : 1.0;

            // 1. لوحة السقف النحيفة (Escutcheon Plate: Ø 68mm × 4mm)
            CreateCylExtrusion(famDoc, 0.0, 0.0, 0.0, 34.0, 4.0 * s);

            // 2. عنق التوصيل الملولب العلوي (Threaded Inlet Shank: Ø 24mm × 42mm)
            Extrusion neck = CreateCylExtrusion(famDoc, 0.0, 0.0, 4.0 * s, 12.0, 42.0 * s);

            // 3. صامولة الربط السداسية أسفل اللوحة (Wrench Boss: Ø 24mm × 10mm)
            CreateCylExtrusion(famDoc, 0.0, 0.0, -10.0 * s, 12.0, 10.0 * s);

            // 4. ذراعا إطار الرشاش اليمين واليسار + القاعدة السفلية (Frame Arms + Yoke)
            CreateBoxExtrusion(famDoc, -13.0, 0.0, -52.0 * s, 4.5, 5.5, 42.0 * s);
            CreateBoxExtrusion(famDoc, 13.0, 0.0, -52.0 * s, 4.5, 5.5, 42.0 * s);
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -54.0 * s, 30.0, 6.0, 5.0 * s);

            // 5. الأمبولة الزجاجية الحرارية بالمنتصف (Thermal Glass Bulb)
            CreateCylExtrusion(famDoc, 0.0, 0.0, -44.0 * s, 3.5, 32.0 * s);

            // 6. قرص التشتيت السفلي العريض (Deflector Splash Disc: Ø 34mm × 3.5mm)
            CreateCylExtrusion(famDoc, 0.0, 0.0, -58.0 * s, 17.0, 3.5 * s);

            // 7. Pipe Connector حقيقي على الوجه العلوي للعنق للربط الفعلي بالـ Drop وعمل TAB!
            try
            {
                famDoc.Regenerate();
                Reference topFaceRef = FindPlanarFaceRef(neck, isUpright ? -XYZ.BasisZ : XYZ.BasisZ);
                if (topFaceRef != null)
                {
                    ConnectorElement conn = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.FireProtectWet, topFaceRef);
                    if (conn != null)
                    {
                        Parameter pRad = conn.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(RevitUnitHelper.MmToFeet(12.5));
                    }
                }
            }
            catch { }
        }

        private static void BuildInlineDamperGeometryAndDualConnectors(Document famDoc, double lenXMm, double wYMm, double hZMm)
        {
            // جسم الدامبر متمركز بالضبط حول محور الصاج (Z = -H/2 .. +H/2) حتى لا يبرز فوق الصاج!
            double halfH = hZMm * 0.5;
            Extrusion body = CreateBoxExtrusion(famDoc, 0.0, 0.0, -halfH, lenXMm, wYMm, hZMm);

            // شفّة التثبيت الوسطى + ذراع التحكم الجانبي (Manual Quadrant Handle)
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -(halfH + 10.0), 18.0, wYMm + 20.0, hZMm + 20.0);
            CreateBoxExtrusion(famDoc, 0.0, (wYMm * 0.5) + 32.0, -18.0, 90.0, 26.0, 36.0);

            // إضافة 2 Rectangular Duct Connectors حقيقيين على -X و +X وربطهما معاً (Linked) لتمرير التدفق و TAB!
            try
            {
                famDoc.Regenerate();
                Reference faceNegX = FindPlanarFaceRef(body, -XYZ.BasisX);
                Reference facePosX = FindPlanarFaceRef(body, XYZ.BasisX);
                if (faceNegX != null && facePosX != null)
                {
                    ConnectorElement c1 = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.Global, ConnectorProfileType.Rectangular, faceNegX);
                    ConnectorElement c2 = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.Global, ConnectorProfileType.Rectangular, facePosX);
                    if (c1 != null && c2 != null)
                    {
                        SetRectConnectorSize(c1, wYMm, hZMm);
                        SetRectConnectorSize(c2, wYMm, hZMm);
                        try { c1.SetLinkedConnectorElement(c2); } catch { }
                    }
                }
            }
            catch { }
        }

        private static void BuildDiffuserGeometryAndTopConnector(Document famDoc, double wMm, double dMm, DuctSystemType sysType)
        {
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 0.0, wMm, dMm, 35.0);
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 35.0, wMm * 0.72, dMm * 0.72, 45.0);
            Extrusion collar = CreateCylExtrusion(famDoc, 0.0, 0.0, 80.0, 100.0, 70.0); // Ø 200mm (8")

            try
            {
                famDoc.Regenerate();
                Reference topFace = FindPlanarFaceRef(collar, XYZ.BasisZ);
                if (topFace != null)
                {
                    ConnectorElement c = ConnectorElement.CreateDuctConnector(famDoc, sysType, ConnectorProfileType.Round, topFace);
                    if (c != null)
                    {
                        Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(RevitUnitHelper.MmToFeet(100.0));
                    }
                }
            }
            catch { }
        }

        private static void BuildLowReturnWallGrilleAndRearConnector(Document famDoc, double depthXMm, double widthYMm, double heightZMm)
        {
            // جريلة لو ريتيرن جانبية قريبة من الأرض (600×300mm) + عنق ربط خلفي مستطيل يتصل بصاج الـ Drop النازل من السقف
            double halfH = heightZMm * 0.5;
            CreateBoxExtrusion(famDoc, depthXMm * 0.35, 0.0, -(halfH + 18.0), 30.0, widthYMm + 36.0, heightZMm + 36.0);
            Extrusion neck = CreateBoxExtrusion(famDoc, -depthXMm * 0.25, 0.0, -halfH, depthXMm * 0.8, widthYMm * 0.75, heightZMm * 0.75);

            try
            {
                famDoc.Regenerate();
                Reference rearFace = FindPlanarFaceRef(neck, -XYZ.BasisX);
                if (rearFace != null)
                {
                    ConnectorElement c = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.ReturnAir, ConnectorProfileType.Rectangular, rearFace);
                    if (c != null) SetRectConnectorSize(c, widthYMm * 0.75, heightZMm * 0.75);
                }
            }
            catch { }
        }

        private static void BuildDuctedSplitUnitGeometryAndConnectors(Document famDoc, double lenXMm, double widthYMm, double heightZMm)
        {
            // ماكينة اسبليت دكتد مخفية فوق السقف (950×550×280mm) ببق سبلاي أمامي (+X) وبق ريتيرن خلفي (-X) وعلبة كهرباء جانبية
            double halfH = heightZMm * 0.5;
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -halfH, lenXMm * 0.76, widthYMm, heightZMm);
            // علبة الكنترول والكهرباء الجانبية
            CreateBoxExtrusion(famDoc, 0.0, (widthYMm * 0.5) + 45.0, -(halfH * 0.7), 280.0, 90.0, heightZMm * 0.7);
            // عنق السبلاي الأمامي (+X)
            Extrusion supCollar = CreateBoxExtrusion(famDoc, (lenXMm * 0.38) + 60.0, 0.0, -100.0, 120.0, 350.0, 200.0);
            // عنق الريتيرن الخلفي (-X)
            Extrusion retCollar = CreateBoxExtrusion(famDoc, -((lenXMm * 0.38) + 60.0), 0.0, -100.0, 120.0, 400.0, 200.0);

            try
            {
                famDoc.Regenerate();
                Reference supFace = FindPlanarFaceRef(supCollar, XYZ.BasisX);
                Reference retFace = FindPlanarFaceRef(retCollar, -XYZ.BasisX);
                if (supFace != null)
                {
                    ConnectorElement cs = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.SupplyAir, ConnectorProfileType.Rectangular, supFace);
                    if (cs != null) SetRectConnectorSize(cs, 350.0, 200.0);
                }
                if (retFace != null)
                {
                    ConnectorElement cr = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.ReturnAir, ConnectorProfileType.Rectangular, retFace);
                    if (cr != null) SetRectConnectorSize(cr, 400.0, 200.0);
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds a detailed architectural semi-recessed Fire Hose Cabinet (v6):
        /// • Recessed back steel box (Y = -200..0 mm inside wall)
        /// • Protruding outer bezel & door frame (Y = 0..+50 mm proud into corridor — 5 cm visible!)
        /// • 4-rail perimeter door frame with recessed viewing window + vertical handle + lock
        /// • Visible 3D Hose Reel Drum + Valve Wheel inside the recessed window
        /// • Top DN50 Pipe Connector for direct branch drop connection!
        /// </summary>
        private static void BuildFireHoseCabinetGeometryAndConnector(Document famDoc, double wMm, double dMm, double hMm)
        {
            // 1) Recessed rear box inside wall (Y = -200..0 mm)
            CreateBoxExtrusion(famDoc, 0.0, -100.0, 0.0, wMm, 200.0, hMm);

            // 2) Protruding outer trim bezel (50 mm proud into corridor: Y = 0..+50 mm, 860×860 mm)
            double bezelW = wMm + 60.0;
            double bezelH = hMm + 60.0;
            double rail = 55.0;
            // Top & Bottom protruding frame rails (Y = 0..+50 mm)
            CreateBoxExtrusion(famDoc, 0.0, 25.0, bezelH - 30.0 - rail, bezelW, 50.0, rail);
            CreateBoxExtrusion(famDoc, 0.0, 25.0, -30.0, bezelW, 50.0, rail);
            // Left & Right protruding frame stiles (Y = 0..+50 mm)
            CreateBoxExtrusion(famDoc, -(bezelW * 0.5) + (rail * 0.5), 25.0, -30.0 + rail, rail, 50.0, bezelH - rail * 2.0);
            CreateBoxExtrusion(famDoc, (bezelW * 0.5) - (rail * 0.5), 25.0, -30.0 + rail, rail, 50.0, bezelH - rail * 2.0);

            // 3) Inner recessed door border (Y = 0..+36 mm) framing the central hose-reel viewing window
            double winRim = 55.0;
            CreateBoxExtrusion(famDoc, 0.0, 18.0, hMm - 30.0 - winRim, wMm - 50.0, 36.0, winRim);
            CreateBoxExtrusion(famDoc, 0.0, 18.0, 30.0, wMm - 50.0, 36.0, winRim);
            CreateBoxExtrusion(famDoc, -(wMm * 0.5) + 52.0, 18.0, 30.0 + winRim, winRim, 36.0, hMm - 60.0 - winRim * 2.0);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) - 52.0, 18.0, 30.0 + winRim, winRim, 36.0, hMm - 60.0 - winRim * 2.0);

            // 4) Visible 3D Hose Reel Drum + Central Hub protruding slightly inside window (Y = +4..+32 mm)
            try
            {
                double drumRadFt = RevitUnitHelper.MmToFeet(215.0);
                double drumCenterZFt = RevitUnitHelper.MmToFeet(hMm * 0.54);
                double drumStartYFt = RevitUnitHelper.MmToFeet(4.0);
                Plane frontPlane = Plane.CreateByNormalAndOrigin(XYZ.BasisY, new XYZ(0.0, drumStartYFt, drumCenterZFt));
                SketchPlane spDrum = SketchPlane.Create(famDoc, frontPlane);
                var arrD = new CurveArray();
                arrD.Append(Arc.Create(new XYZ(drumRadFt, drumStartYFt, drumCenterZFt), new XYZ(-drumRadFt, drumStartYFt, drumCenterZFt), new XYZ(0.0, drumStartYFt, drumCenterZFt + drumRadFt)));
                arrD.Append(Arc.Create(new XYZ(-drumRadFt, drumStartYFt, drumCenterZFt), new XYZ(drumRadFt, drumStartYFt, drumCenterZFt), new XYZ(0.0, drumStartYFt, drumCenterZFt - drumRadFt)));
                var loopsD = new CurveArrArray();
                loopsD.Append(arrD);
                famDoc.FamilyCreate.NewExtrusion(true, loopsD, spDrum, RevitUnitHelper.MmToFeet(26.0));
            }
            catch { }

            // 5) Lower horizontal hose-rack bar + protruding vertical chrome door handle & key lock (Y = +50..+74 mm)
            CreateBoxExtrusion(famDoc, 0.0, 20.0, 150.0, wMm - 180.0, 24.0, 28.0);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) - 48.0, 62.0, (hMm * 0.44), 22.0, 24.0, 150.0);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) - 48.0, 56.0, (hMm * 0.44) - 45.0, 26.0, 12.0, 26.0);

            // 6) Top DN50 Inlet Neck + real PipeConnector (Z = hMm .. hMm+65mm, Y = -60mm inside top)
            Extrusion inletNeck = CreateCylExtrusion(famDoc, -wMm * 0.25, -60.0, hMm, 28.0, 65.0);
            try
            {
                famDoc.Regenerate();
                Reference topFace = FindPlanarFaceRef(inletNeck, XYZ.BasisZ);
                if (topFace != null)
                {
                    ConnectorElement conn = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.FireProtectWet, topFace);
                    if (conn != null)
                    {
                        Parameter pRad = conn.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(RevitUnitHelper.MmToFeet(25.0)); // DN50 (2")
                    }
                }
            }
            catch { }
        }

        private static void BuildFireExtinguisherGeometry(Document famDoc)
        {
            // أسطوانة طفاية الحريق (Ø 160mm × 440mm) + عنق علوي + مقبض تشغيل + خرطوم جانبي
            CreateCylExtrusion(famDoc, 0.0, 0.0, 0.0, 80.0, 440.0);
            CreateCylExtrusion(famDoc, 0.0, 0.0, 440.0, 28.0, 55.0);
            CreateBoxExtrusion(famDoc, 48.0, 0.0, 475.0, 110.0, 24.0, 40.0);
            CreateCylExtrusion(famDoc, -88.0, 0.0, 160.0, 11.0, 310.0);
        }

        private static void BuildGasCylinderGeometryAndConnector(Document famDoc)
        {
            // أسطوانة غاز CO2 / FM-200 / Novec 1230 (Ø 267mm × 1320mm) + عنق وصمام علوي + PipeConnector
            CreateCylExtrusion(famDoc, 0.0, 0.0, 0.0, 134.0, 1320.0);
            CreateCylExtrusion(famDoc, 0.0, 0.0, 1320.0, 55.0, 85.0);
            Extrusion outlet = CreateCylExtrusion(famDoc, 0.0, 0.0, 1405.0, 22.0, 75.0);
            try
            {
                famDoc.Regenerate();
                Reference topFace = FindPlanarFaceRef(outlet, XYZ.BasisZ);
                if (topFace != null)
                {
                    ConnectorElement c = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.FireProtectOther, topFace);
                    if (c != null)
                    {
                        Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(RevitUnitHelper.MmToFeet(20.0));
                    }
                }
            }
            catch { }
        }

        private static void BuildGasNozzleGeometryAndConnector(Document famDoc)
        {
            // نوزل تفريغ غاز 360° (لوحة سقف + عنق توصيل علوي بكونكتور DN25 + رأس تفريغ نحاسي مثقوب)
            CreateCylExtrusion(famDoc, 0.0, 0.0, 0.0, 45.0, 6.0);
            Extrusion inlet = CreateCylExtrusion(famDoc, 0.0, 0.0, 6.0, 16.0, 55.0);
            CreateCylExtrusion(famDoc, 0.0, 0.0, -48.0, 26.0, 48.0);
            CreateCylExtrusion(famDoc, 0.0, 0.0, -56.0, 32.0, 8.0);
            try
            {
                famDoc.Regenerate();
                Reference topFace = FindPlanarFaceRef(inlet, XYZ.BasisZ);
                if (topFace != null)
                {
                    ConnectorElement c = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.FireProtectOther, topFace);
                    if (c != null)
                    {
                        Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(RevitUnitHelper.MmToFeet(12.5));
                    }
                }
            }
            catch { }
        }

        private static void BuildWallSplitIduGeometry(Document famDoc, double wMm, double dMm, double hMm)
        {
            // وحدة اسبليت جدارية داخلية أنيقة (جسم رئيسي + شفة مخرج الهواء السفلي)
            double halfH = hMm * 0.5;
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -halfH, wMm, dMm, hMm);
            CreateBoxExtrusion(famDoc, 0.0, (dMm * 0.5) + 12.0, -halfH + 18.0, wMm - 70.0, 24.0, 48.0);
        }

        private static void BuildWallSplitOduGeometry(Document famDoc, double wMm, double dMm, double hMm)
        {
            // وحدة تكثيف خارجية (جسم المكثف + إطار مروحة أمامي + قواعد تثبيت سفلية)
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 40.0, wMm, dMm, hMm - 40.0);
            CreateBoxExtrusion(famDoc, -wMm * 0.36, 0.0, 0.0, 120.0, dMm + 60.0, 40.0);
            CreateBoxExtrusion(famDoc, wMm * 0.36, 0.0, 0.0, 120.0, dMm + 60.0, 40.0);
            CreateBoxExtrusion(famDoc, -wMm * 0.14, (dMm * 0.5) + 15.0, 140.0, 420.0, 30.0, 420.0);
        }

        /// <summary>
        /// يبني فاميلي سلوت ديفيوزر خطي (1200×120 مم) مع بلينام بوكس علوي (Plenum Box 1160×160×220 مم)
        /// وعنق ربط دائري جانبي (Side Spigot Ø 200mm) على جنب البلينام بوكس للربط بالفليكسيبل من الجنب!
        /// </summary>
        private static void BuildLinearSlotDiffuserWithSidePlenumBox(Document famDoc, double lenXMm, double boxDepthYMm, double totalHMm)
        {
            // 1) إطار وجه السلوت ديفيوزر عند منسوب السقف (Z = 0..24mm)
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 0.0, lenXMm, 120.0, 24.0);
            // 2) البلينام بوكس المعزول فوق السلوت مباشرةً (Plenum Box: Z = 24..244mm)
            double boxH = Math.Max(200.0, totalHMm - 24.0);
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 24.0, lenXMm - 40.0, boxDepthYMm, boxH);

            // 3) عنق التوصيل الجانبي الدائري (Side Collar Spigot Ø 200mm) بارز من جنب البلينام بوكس (+Y) للربط بالفليكسيبل!
            double collarRadFt = RevitUnitHelper.MmToFeet(100.0); // 8" (Ø 200mm)
            double collarCenterZFt = RevitUnitHelper.MmToFeet(24.0 + boxH * 0.5);
            double boxSideYFt = RevitUnitHelper.MmToFeet(boxDepthYMm * 0.5);
            double collarLenFt = RevitUnitHelper.MmToFeet(80.0);

            try
            {
                Plane sidePlane = Plane.CreateByNormalAndOrigin(XYZ.BasisY, new XYZ(0.0, boxSideYFt, collarCenterZFt));
                SketchPlane sp = SketchPlane.Create(famDoc, sidePlane);
                var arr = new CurveArray();
                XYZ p0 = new XYZ(collarRadFt, boxSideYFt, collarCenterZFt);
                XYZ p1 = new XYZ(-collarRadFt, boxSideYFt, collarCenterZFt);
                XYZ pTop = new XYZ(0.0, boxSideYFt, collarCenterZFt + collarRadFt);
                XYZ pBot = new XYZ(0.0, boxSideYFt, collarCenterZFt - collarRadFt);
                arr.Append(Arc.Create(p0, p1, pTop));
                arr.Append(Arc.Create(p1, p0, pBot));
                var loops = new CurveArrArray();
                loops.Append(arr);

                Extrusion sideCollar = famDoc.FamilyCreate.NewExtrusion(true, loops, sp, collarLenFt);
                famDoc.Regenerate();

                Reference sideFaceRef = FindPlanarFaceRef(sideCollar, XYZ.BasisY);
                if (sideFaceRef != null)
                {
                    ConnectorElement c = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.SupplyAir, ConnectorProfileType.Round, sideFaceRef);
                    if (c != null)
                    {
                        Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pRad != null && !pRad.IsReadOnly) pRad.Set(collarRadFt);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds realistic 3D Air-Cooled Screw Chiller (4200x2100x2200 mm):
        /// Steel base skids + insulated evaporator/compressor deck + V-bank condenser coils + 4 top fan shrouds
        /// + electrical control cabinet + CHWS & CHWR Hydronic Pipe Connectors!
        /// </summary>
        private static void BuildRoofChillerGeometryAndChwConnectors(Document famDoc, double lenXMm, double widYMm, double hMm)
        {
            // Base skids & structural chassis
            CreateBoxExtrusion(famDoc, 0.0, -(widYMm * 0.42), 0.0, lenXMm, 180.0, 160.0);
            CreateBoxExtrusion(famDoc, 0.0, (widYMm * 0.42), 0.0, lenXMm, 180.0, 160.0);
            // Lower evaporator / compressor compartment
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 160.0, lenXMm - 120.0, widYMm - 120.0, 760.0);
            // Upper condenser coil housing
            CreateBoxExtrusion(famDoc, -120.0, 0.0, 920.0, lenXMm - 420.0, widYMm, 1020.0);
            // Front electrical control panel cabinet (+X end)
            CreateBoxExtrusion(famDoc, (lenXMm * 0.5) - 180.0, 0.0, 920.0, 320.0, widYMm * 0.78, 920.0);
            // 4 Top Condenser Fan Shrouds
            double[] fanXs = { -1350.0, -520.0, 310.0, 1140.0 };
            foreach (double fx in fanXs)
            {
                CreateCylExtrusion(famDoc, fx, -460.0, 1940.0, 340.0, 260.0);
                CreateCylExtrusion(famDoc, fx, 460.0, 1940.0, 340.0, 260.0);
            }

            // Front Chilled Water Supply (CHWS) & Return (CHWR) Pipe Nozzles at +X end
            Extrusion chwsStub = CreateBoxExtrusion(famDoc, (lenXMm * 0.5) + 80.0, -420.0, 420.0, 180.0, 160.0, 160.0);
            Extrusion chwrStub = CreateBoxExtrusion(famDoc, (lenXMm * 0.5) + 80.0, 420.0, 620.0, 180.0, 160.0, 160.0);
            try
            {
                famDoc.Regenerate();
                Reference rSup = FindPlanarFaceRef(chwsStub, XYZ.BasisX);
                Reference rRet = FindPlanarFaceRef(chwrStub, XYZ.BasisX);
                if (rSup != null)
                {
                    ConnectorElement cs = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.SupplyHydronic, rSup);
                    if (cs != null)
                    {
                        Parameter pr = cs.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(75.0)); // DN150
                    }
                }
                if (rRet != null)
                {
                    ConnectorElement cr = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.ReturnHydronic, rRet);
                    if (cr != null)
                    {
                        Parameter pr = cr.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(75.0)); // DN150
                    }
                }
            }
            catch { }
        }

        private static void BuildChilledWaterPumpGeometryAndConnectors(Document famDoc, double lenXMm, double widYMm, double hMm)
        {
            // Inertia concrete/steel base pad
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 0.0, lenXMm, widYMm, 140.0);
            // Electric motor body (-X side)
            CreateBoxExtrusion(famDoc, -220.0, 0.0, 140.0, 520.0, 380.0, 380.0);
            // Pump volute & discharge riser (+X side)
            CreateCylExtrusion(famDoc, 260.0, 0.0, 160.0, 190.0, 360.0);
            Extrusion disch = CreateCylExtrusion(famDoc, 260.0, 0.0, 520.0, 65.0, 220.0);
            Extrusion suct = CreateBoxExtrusion(famDoc, 460.0, 0.0, 260.0, 140.0, 130.0, 130.0);
            try
            {
                famDoc.Regenerate();
                Reference rOut = FindPlanarFaceRef(disch, XYZ.BasisZ);
                Reference rIn = FindPlanarFaceRef(suct, XYZ.BasisX);
                if (rOut != null)
                {
                    ConnectorElement cOut = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.SupplyHydronic, rOut);
                    if (cOut != null)
                    {
                        Parameter pr = cOut.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(50.0));
                    }
                }
                if (rIn != null)
                {
                    ConnectorElement cIn = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.SupplyHydronic, rIn);
                    if (cIn != null)
                    {
                        Parameter pr = cIn.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(50.0));
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds realistic 3D Roof Air Handling Unit (3600x1850x1650 mm):
        /// Steel base rails + insulated modular casing + access doors + Supply (+X) & Return (-X) Duct Connectors
        /// + CHWS & CHWR Cooling Coil Pipe Connectors on +Y side!
        /// </summary>
        private static void BuildRoofAhuGeometryAndConnectors(Document famDoc, double lenXMm, double widYMm, double hMm)
        {
            // Base rails
            CreateBoxExtrusion(famDoc, 0.0, -(widYMm * 0.44), 0.0, lenXMm, 140.0, 150.0);
            CreateBoxExtrusion(famDoc, 0.0, (widYMm * 0.44), 0.0, lenXMm, 140.0, 150.0);
            // Main double-skin insulated AHU casing
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 150.0, lenXMm - 180.0, widYMm, hMm - 150.0);
            // Access door panels along -Y face
            CreateBoxExtrusion(famDoc, -900.0, -(widYMm * 0.5) - 18.0, 260.0, 720.0, 36.0, hMm - 420.0);
            CreateBoxExtrusion(famDoc, 0.0, -(widYMm * 0.5) - 18.0, 260.0, 720.0, 36.0, hMm - 420.0);
            CreateBoxExtrusion(famDoc, 900.0, -(widYMm * 0.5) - 18.0, 260.0, 720.0, 36.0, hMm - 420.0);

            // Supply Air Collar (+X end) & Return Air Collar (-X end)
            Extrusion supCollar = CreateBoxExtrusion(famDoc, (lenXMm * 0.5) + 40.0, 0.0, 520.0, 260.0, 1000.0, 650.0);
            Extrusion retCollar = CreateBoxExtrusion(famDoc, -(lenXMm * 0.5) - 40.0, 0.0, 520.0, 260.0, 1000.0, 650.0);

            // Cooling Coil CHWS & CHWR Pipe Stubs on +Y side
            Extrusion coilSup = CreateBoxExtrusion(famDoc, 220.0, (widYMm * 0.5) + 90.0, 520.0, 110.0, 180.0, 110.0);
            Extrusion coilRet = CreateBoxExtrusion(famDoc, -220.0, (widYMm * 0.5) + 90.0, 760.0, 110.0, 180.0, 110.0);

            try
            {
                famDoc.Regenerate();
                Reference rSupD = FindPlanarFaceRef(supCollar, XYZ.BasisX);
                Reference rRetD = FindPlanarFaceRef(retCollar, -XYZ.BasisX);
                if (rSupD != null)
                {
                    ConnectorElement cs = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.SupplyAir, ConnectorProfileType.Rectangular, rSupD);
                    if (cs != null) SetRectConnectorSize(cs, 1000.0, 650.0);
                }
                if (rRetD != null)
                {
                    ConnectorElement cr = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.ReturnAir, ConnectorProfileType.Rectangular, rRetD);
                    if (cr != null) SetRectConnectorSize(cr, 1000.0, 650.0);
                }

                Reference rChws = FindPlanarFaceRef(coilSup, XYZ.BasisY);
                Reference rChwr = FindPlanarFaceRef(coilRet, XYZ.BasisY);
                if (rChws != null)
                {
                    ConnectorElement cws = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.SupplyHydronic, rChws);
                    if (cws != null)
                    {
                        Parameter pr = cws.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(40.0)); // DN80
                    }
                }
                if (rChwr != null)
                {
                    ConnectorElement cwr = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.ReturnHydronic, rChwr);
                    if (cwr != null)
                    {
                        Parameter pr = cwr.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(40.0)); // DN80
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds a realistic 3D Ceiling-Concealed Chilled Water Fan Coil Unit (1050x560x280 mm):
        /// Insulated casing + condensate drip tray + valve package + Supply (+X) & Return (-X) Duct Connectors
        /// + CHWS & CHWR Hydronic Pipe Connectors (DN25) on +Y side!
        /// </summary>
        private static void BuildChilledWaterFcuGeometryAndConnectors(Document famDoc, double lenXMm, double widYMm, double hMm)
        {
            double halfH = hMm * 0.5;
            // Main FCU casing & bottom condensate drip tray
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -halfH, lenXMm * 0.76, widYMm, hMm);
            CreateBoxExtrusion(famDoc, 0.0, 0.0, -halfH - 28.0, lenXMm * 0.80, widYMm + 36.0, 28.0);
            // Valve package & control box on +Y side
            CreateBoxExtrusion(famDoc, 0.0, (widYMm * 0.5) + 55.0, -halfH + 20.0, 340.0, 110.0, hMm - 40.0);

            // Supply (+X) & Return (-X) Duct Collars
            Extrusion supCollar = CreateBoxExtrusion(famDoc, (lenXMm * 0.38) + 60.0, 0.0, -100.0, 120.0, 350.0, 200.0);
            Extrusion retCollar = CreateBoxExtrusion(famDoc, -((lenXMm * 0.38) + 60.0), 0.0, -100.0, 120.0, 400.0, 200.0);

            // CHWS & CHWR Coil Pipe Stubs on +Y side
            Extrusion chwsStub = CreateBoxExtrusion(famDoc, 95.0, (widYMm * 0.5) + 140.0, -45.0, 50.0, 70.0, 50.0);
            Extrusion chwrStub = CreateBoxExtrusion(famDoc, -95.0, (widYMm * 0.5) + 140.0, 25.0, 50.0, 70.0, 50.0);

            try
            {
                famDoc.Regenerate();
                Reference rSup = FindPlanarFaceRef(supCollar, XYZ.BasisX);
                Reference rRet = FindPlanarFaceRef(retCollar, -XYZ.BasisX);
                if (rSup != null)
                {
                    ConnectorElement cs = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.SupplyAir, ConnectorProfileType.Rectangular, rSup);
                    if (cs != null) SetRectConnectorSize(cs, 350.0, 200.0);
                }
                if (rRet != null)
                {
                    ConnectorElement cr = ConnectorElement.CreateDuctConnector(famDoc, DuctSystemType.ReturnAir, ConnectorProfileType.Rectangular, rRet);
                    if (cr != null) SetRectConnectorSize(cr, 400.0, 200.0);
                }

                Reference rChws = FindPlanarFaceRef(chwsStub, XYZ.BasisY);
                Reference rChwr = FindPlanarFaceRef(chwrStub, XYZ.BasisY);
                if (rChws != null)
                {
                    ConnectorElement cws = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.SupplyHydronic, rChws);
                    if (cws != null)
                    {
                        Parameter pr = cws.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(12.5)); // DN25
                    }
                }
                if (rChwr != null)
                {
                    ConnectorElement cwr = ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.ReturnHydronic, rChwr);
                    if (cwr != null)
                    {
                        Parameter pr = cwr.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        if (pr != null && !pr.IsReadOnly) pr.Set(RevitUnitHelper.MmToFeet(12.5)); // DN25
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds a realistic 3D Elevator Car (Cab + Steel Sling Frame + Sliding Door Panels + Counterweight Guide Rails).
        /// </summary>
        private static void BuildElevatorCabGeometry(Document famDoc, double wMm, double dMm, double hMm)
        {
            // Platform floor & ceiling slab
            CreateBoxExtrusion(famDoc, 0.0, 0.0, 0.0, wMm, dMm, 120.0);
            CreateBoxExtrusion(famDoc, 0.0, 0.0, hMm - 140.0, wMm, dMm, 140.0);
            // Back & Side cab enclosure panels
            CreateBoxExtrusion(famDoc, 0.0, -(dMm * 0.5) + 45.0, 120.0, wMm, 90.0, hMm - 260.0);
            CreateBoxExtrusion(famDoc, -(wMm * 0.5) + 45.0, 0.0, 120.0, 90.0, dMm, hMm - 260.0);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) - 45.0, 0.0, 120.0, 90.0, dMm, hMm - 260.0);
            // Front double-leaf sliding doors (+Y face) with center seam & top operator header
            double doorW = (wMm - 320.0) * 0.5;
            CreateBoxExtrusion(famDoc, -(doorW * 0.5) - 8.0, (dMm * 0.5) - 40.0, 120.0, doorW, 50.0, hMm - 380.0);
            CreateBoxExtrusion(famDoc, (doorW * 0.5) + 8.0, (dMm * 0.5) - 40.0, 120.0, doorW, 50.0, hMm - 380.0);
            CreateBoxExtrusion(famDoc, 0.0, (dMm * 0.5) - 45.0, hMm - 260.0, wMm, 110.0, 180.0);
            // Top traction crosshead beam & side guide shoes
            CreateBoxExtrusion(famDoc, 0.0, 0.0, hMm, wMm + 120.0, 200.0, 160.0);
            CreateBoxExtrusion(famDoc, -(wMm * 0.5) - 55.0, 0.0, 0.0, 90.0, 140.0, hMm + 160.0);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) + 55.0, 0.0, 0.0, 90.0, 140.0, hMm + 160.0);
        }

        /// <summary>
        /// Builds a realistic 3D Vehicle Entry / Garage Gate Portal Frame (Side Jambs + Overhead Roller Drum Box + Clearance Beam).
        /// </summary>
        private static void BuildCarEntryGateGeometry(Document famDoc, double wMm, double dMm, double hMm)
        {
            double jambW = 180.0;
            double headH = 320.0;
            // Left & Right structural jamb columns
            CreateBoxExtrusion(famDoc, -(wMm * 0.5) + (jambW * 0.5), 0.0, 0.0, jambW, dMm, hMm);
            CreateBoxExtrusion(famDoc, (wMm * 0.5) - (jambW * 0.5), 0.0, 0.0, jambW, dMm, hMm);
            // Top clearance header beam + overhead roller shutter hood box
            CreateBoxExtrusion(famDoc, 0.0, 0.0, hMm - headH, wMm, dMm + 60.0, headH);
            CreateBoxExtrusion(famDoc, 0.0, 40.0, hMm - headH - 90.0, wMm - jambW * 2.0, 140.0, 90.0);
            // Side protective bollards at base
            CreateCylExtrusion(famDoc, -(wMm * 0.5) + 90.0, (dMm * 0.5) + 120.0, 0.0, 75.0, 950.0);
            CreateCylExtrusion(famDoc, (wMm * 0.5) - 90.0, (dMm * 0.5) + 120.0, 0.0, 75.0, 950.0);
        }

        private static void BuildSimpleExtrusion(Document famDoc, StandardFamilySpec spec)
        {
            double zStart = spec.CenterVertically ? (-spec.HeightMm * 0.5) : 0.0;
            if (spec.IsCylinder)
                CreateCylExtrusion(famDoc, 0.0, 0.0, zStart, Math.Max(spec.WidthMm, spec.DepthMm) * 0.5, spec.HeightMm);
            else
                CreateBoxExtrusion(famDoc, 0.0, 0.0, zStart, spec.WidthMm, spec.DepthMm, spec.HeightMm);
        }

        private static Extrusion CreateCylExtrusion(Document famDoc, double cxMm, double cyMm, double zStartMm, double radMm, double heightMm)
        {
            double z0 = RevitUnitHelper.MmToFeet(zStartMm);
            double h = RevitUnitHelper.MmToFeet(heightMm);
            if (h < 0.0) { z0 += h; h = -h; }
            double cx = RevitUnitHelper.MmToFeet(cxMm);
            double cy = RevitUnitHelper.MmToFeet(cyMm);
            double r = RevitUnitHelper.MmToFeet(Math.Max(2.0, radMm));

            SketchPlane sp = SketchPlane.Create(famDoc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z0)));
            var arr = new CurveArray();
            arr.Append(Arc.Create(new XYZ(cx + r, cy, z0), new XYZ(cx - r, cy, z0), new XYZ(cx, cy + r, z0)));
            arr.Append(Arc.Create(new XYZ(cx - r, cy, z0), new XYZ(cx + r, cy, z0), new XYZ(cx, cy - r, z0)));
            var loops = new CurveArrArray();
            loops.Append(arr);
            return famDoc.FamilyCreate.NewExtrusion(true, loops, sp, Math.Max(0.005, h));
        }

        private static Extrusion CreateBoxExtrusion(Document famDoc, double cxMm, double cyMm, double zStartMm, double sxMm, double syMm, double heightMm)
        {
            double z0 = RevitUnitHelper.MmToFeet(zStartMm);
            double h = RevitUnitHelper.MmToFeet(heightMm);
            if (h < 0.0) { z0 += h; h = -h; }
            double cx = RevitUnitHelper.MmToFeet(cxMm);
            double cy = RevitUnitHelper.MmToFeet(cyMm);
            double hx = RevitUnitHelper.MmToFeet(Math.Max(2.0, sxMm) * 0.5);
            double hy = RevitUnitHelper.MmToFeet(Math.Max(2.0, syMm) * 0.5);

            SketchPlane sp = SketchPlane.Create(famDoc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z0)));
            var arr = new CurveArray();
            XYZ p1 = new XYZ(cx - hx, cy - hy, z0), p2 = new XYZ(cx + hx, cy - hy, z0);
            XYZ p3 = new XYZ(cx + hx, cy + hy, z0), p4 = new XYZ(cx - hx, cy + hy, z0);
            arr.Append(Line.CreateBound(p1, p2));
            arr.Append(Line.CreateBound(p2, p3));
            arr.Append(Line.CreateBound(p3, p4));
            arr.Append(Line.CreateBound(p4, p1));
            var loops = new CurveArrArray();
            loops.Append(arr);
            return famDoc.FamilyCreate.NewExtrusion(true, loops, sp, Math.Max(0.005, h));
        }

        private static Reference FindPlanarFaceRef(Extrusion ext, XYZ desiredNormal)
        {
            if (ext == null) return null;
            GeometryElement geom = ext.get_Geometry(new Options { ComputeReferences = true, IncludeNonVisibleObjects = true });
            if (geom == null) return null;
            foreach (GeometryObject obj in geom)
            {
                if (obj is Solid solid && solid.Faces.Size > 0)
                {
                    foreach (Face f in solid.Faces)
                    {
                        if (f is PlanarFace pf && pf.FaceNormal.Normalize().IsAlmostEqualTo(desiredNormal.Normalize(), 0.05))
                            return pf.Reference;
                    }
                }
            }
            return null;
        }

        private static void SetRectConnectorSize(ConnectorElement conn, double wMm, double hMm)
        {
            try
            {
                Parameter pw = conn.get_Parameter(BuiltInParameter.CONNECTOR_WIDTH);
                Parameter ph = conn.get_Parameter(BuiltInParameter.CONNECTOR_HEIGHT);
                if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(wMm));
                if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(hMm));
            }
            catch { }
        }

        private static DirectShape CreateRealistic3DDirectShape(
            Document doc, StandardFamilySpec spec, XYZ origin, double rotRad,
            double wMm, double dMm, double hMm)
        {
            try
            {
                var solids = new List<GeometryObject>();
                if (spec.Kind == StandardMepFamilyKind.PendentSprinkler || spec.Kind == StandardMepFamilyKind.UprightSprinkler)
                {
                    // مجسم رشاش واقعي كامل الأجزاء (لوحة سقف + عنق + ذراعي الإطار + أمبولة + قرص التشتيت)
                    solids.Add(MakeCylSolid(origin, 34.0, 4.0));
                    solids.Add(MakeCylSolid(origin + new XYZ(0, 0, RevitUnitHelper.MmToFeet(4.0)), 12.0, 42.0));
                    solids.Add(MakeCylSolid(origin - new XYZ(0, 0, RevitUnitHelper.MmToFeet(10.0)), 12.0, 10.0));
                    solids.Add(MakeBoxSolid(origin + new XYZ(RevitUnitHelper.MmToFeet(-13.0), 0, RevitUnitHelper.MmToFeet(-52.0)), 0.0, 4.5, 5.5, 42.0));
                    solids.Add(MakeBoxSolid(origin + new XYZ(RevitUnitHelper.MmToFeet(13.0), 0, RevitUnitHelper.MmToFeet(-52.0)), 0.0, 4.5, 5.5, 42.0));
                    solids.Add(MakeCylSolid(origin - new XYZ(0, 0, RevitUnitHelper.MmToFeet(44.0)), 3.5, 32.0));
                    solids.Add(MakeCylSolid(origin - new XYZ(0, 0, RevitUnitHelper.MmToFeet(58.0)), 17.0, 3.5));
                }
                else
                {
                    XYZ baseOrigin = spec.CenterVertically
                        ? origin - new XYZ(0, 0, RevitUnitHelper.MmToFeet(hMm * 0.5))
                        : origin;
                    solids.Add(spec.IsCylinder
                        ? MakeCylSolid(baseOrigin, Math.Max(wMm, dMm) * 0.5, hMm)
                        : MakeBoxSolid(baseOrigin, rotRad, wMm, dMm, hMm));
                }

                ElementId catId = new ElementId(spec.TargetCategory);
                if (!DirectShape.IsValidCategoryId(catId, doc))
                    catId = new ElementId(BuiltInCategory.OST_GenericModel);

                DirectShape ds = DirectShape.CreateElement(doc, catId);
                ds.ApplicationId = "MEP_AUTO_BIM";
                ds.ApplicationDataId = $"{spec.FamilyFileName}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
                ds.SetName($"{spec.FamilyFileName} ({spec.SymbolCode})");
                ds.SetShape(solids);
                return ds;
            }
            catch { return null; }
        }

        private static Solid MakeCylSolid(XYZ baseCenter, double radMm, double hMm)
        {
            double r = RevitUnitHelper.MmToFeet(Math.Max(2.0, radMm));
            double h = RevitUnitHelper.MmToFeet(Math.Max(2.0, hMm));
            var loop = new CurveLoop();
            loop.Append(Arc.Create(baseCenter + new XYZ(r, 0, 0), baseCenter + new XYZ(-r, 0, 0), baseCenter + new XYZ(0, r, 0)));
            loop.Append(Arc.Create(baseCenter + new XYZ(-r, 0, 0), baseCenter + new XYZ(r, 0, 0), baseCenter + new XYZ(0, -r, 0)));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, h);
        }

        private static Solid MakeBoxSolid(XYZ baseCenter, double rotRad, double wMm, double dMm, double hMm)
        {
            double hw = RevitUnitHelper.MmToFeet(Math.Max(10.0, wMm) * 0.5);
            double hd = RevitUnitHelper.MmToFeet(Math.Max(10.0, dMm) * 0.5);
            double hh = RevitUnitHelper.MmToFeet(Math.Max(10.0, hMm));
            double c = Math.Cos(rotRad), s = Math.Sin(rotRad);
            XYZ Rot(double lx, double ly) => baseCenter + new XYZ(lx * c - ly * s, lx * s + ly * c, 0);
            XYZ p1 = Rot(-hw, -hd), p2 = Rot(hw, -hd), p3 = Rot(hw, hd), p4 = Rot(-hw, hd);
            var loop = new CurveLoop();
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p4));
            loop.Append(Line.CreateBound(p4, p1));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, hh);
        }

        private static void DrawStandard2DPlanSymbol(
            Document doc, ViewPlan view, StandardFamilySpec spec, XYZ locFt, double rotRad, double lvlElevFt)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(spec.R, spec.G, spec.B));
                ogs.SetProjectionLineWeight(4);

                XYZ p = new XYZ(locFt.X, locFt.Y, lvlElevFt);
                double r = RevitUnitHelper.MmToFeet(Math.Max(110.0, Math.Min(250.0, spec.WidthMm * 0.45)));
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
                    double hx = RevitUnitHelper.MmToFeet(Math.Max(120.0, Math.Min(350.0, spec.WidthMm * 0.5)));
                    double hy = RevitUnitHelper.MmToFeet(Math.Max(80.0, Math.Min(300.0, spec.DepthMm * 0.5)));
                    XYZ R(double lx, double ly) => p + new XYZ(lx * c - ly * s, lx * s + ly * c, 0);
                    XYZ a = R(-hx, -hy), b = R(hx, -hy), d = R(hx, hy), e = R(-hx, hy);
                    curves.Add(Line.CreateBound(a, b));
                    curves.Add(Line.CreateBound(b, d));
                    curves.Add(Line.CreateBound(d, e));
                    curves.Add(Line.CreateBound(e, a));
                    curves.Add(Line.CreateBound(a, d));
                }

                foreach (Curve crv in curves)
                {
                    DetailCurve dc = doc.Create.NewDetailCurve(view, crv);
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        public const string BuiltInPipeCrossFamilyName = "MepAutoBim_Pipe_Cross_v8";

        public static string GetBuiltInPipeCrossRfaPath() =>
            Path.Combine(FamiliesCacheFolder, BuiltInPipeCrossFamilyName + ".rfa");

        /// <summary>
        /// Prebuilds a native Revit Pipe Fitting 4-Way Cross family (MepAutoBim_Pipe_Cross_v8.rfa)
        /// with BuiltInCategory.OST_PipeFitting, PartType.Cross, and 4 real Pipe Connectors (+Y, -Y, +X, -X)
        /// so 4-Way Cross fittings work 100% reliably even on Revit templates without a Cross family!
        /// </summary>
        public static void PrebuildPipeCrossFittingRfa(RevitAppServices app)
        {
            if (app == null) return;
            try
            {
                Directory.CreateDirectory(FamiliesCacheFolder);
                string outPath = GetBuiltInPipeCrossRfaPath();
                if (File.Exists(outPath) && new FileInfo(outPath).Length > 10000) return;

                string baseRft = LocateBestFamilyTemplate(app);
                if (string.IsNullOrEmpty(baseRft)) return;

                Document famDoc = null;
                try
                {
                    famDoc = app.NewFamilyDocument(baseRft);
                    if (famDoc == null) return;

                    using (var tx = new Transaction(famDoc, "Build Native 4-Way Pipe Cross Fitting"))
                    {
                        tx.Start();
                        try
                        {
                            Category cat = famDoc.Settings.Categories.get_Item(BuiltInCategory.OST_PipeFitting);
                            if (cat != null) famDoc.OwnerFamily.FamilyCategory = cat;
                        }
                        catch { }

                        try
                        {
                            Parameter ptParam = famDoc.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                            if (ptParam != null && !ptParam.IsReadOnly)
                                ptParam.Set((int)PartType.Cross);
                        }
                        catch { }

                        // Build symmetric 4-way cross body: Main barrel along Y (-65..+65mm), Branch barrel along X (-65..+65mm)
                        double halfLenFt = RevitUnitHelper.MmToFeet(65.0);
                        double mainRadFt = RevitUnitHelper.MmToFeet(32.0);
                        double brRadFt = RevitUnitHelper.MmToFeet(20.0);

                        // Main cylinder along Y (-halfLenFt .. +halfLenFt)
                        Extrusion mainCyl = CreateAxisCylinder(famDoc, XYZ.BasisY, new XYZ(0, -halfLenFt, 0), mainRadFt, halfLenFt * 2.0);
                        // Branch cylinder along X (-halfLenFt .. +halfLenFt)
                        Extrusion brCyl = CreateAxisCylinder(famDoc, XYZ.BasisX, new XYZ(-halfLenFt, 0, 0), brRadFt, halfLenFt * 2.0);

                        try
                        {
                            famDoc.Regenerate();
                            Reference rMainNegY = FindPlanarFaceRef(mainCyl, -XYZ.BasisY);
                            Reference rMainPosY = FindPlanarFaceRef(mainCyl, XYZ.BasisY);
                            Reference rBrPosX = FindPlanarFaceRef(brCyl, XYZ.BasisX);
                            Reference rBrNegX = FindPlanarFaceRef(brCyl, -XYZ.BasisX);

                            ConnectorElement c1 = rMainNegY != null ? ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.Fitting, rMainNegY) : null;
                            ConnectorElement c2 = rMainPosY != null ? ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.Fitting, rMainPosY) : null;
                            ConnectorElement c3 = rBrPosX != null ? ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.Fitting, rBrPosX) : null;
                            ConnectorElement c4 = rBrNegX != null ? ConnectorElement.CreatePipeConnector(famDoc, PipeSystemType.Fitting, rBrNegX) : null;

                            // Bind parametric Nominal Radius parameters across Revit 2020-2027 via reflection-safe FamilyManager
                            FamilyParameter fpMainR = TryAddLengthFamilyParam(famDoc, "Nominal Radius Main", mainRadFt);
                            FamilyParameter fpBrR = TryAddLengthFamilyParam(famDoc, "Nominal Radius Branch", brRadFt);

                            if (c1 != null)
                            {
                                c1.AssignAsPrimary();
                                SetAndAssociateRadius(famDoc, c1, mainRadFt, fpMainR);
                            }
                            if (c2 != null) SetAndAssociateRadius(famDoc, c2, mainRadFt, fpMainR);
                            if (c3 != null) SetAndAssociateRadius(famDoc, c3, brRadFt, fpBrR);
                            if (c4 != null) SetAndAssociateRadius(famDoc, c4, brRadFt, fpBrR);

                            try { if (c1 != null && c2 != null) c1.SetLinkedConnectorElement(c2); } catch { }
                            try { if (c3 != null && c4 != null) c3.SetLinkedConnectorElement(c4); } catch { }
                        }
                        catch { }

                        tx.Commit();
                    }

                    famDoc.SaveAs(outPath, new SaveAsOptions { OverwriteExistingFile = true });
                    famDoc.Close(false);
                    famDoc = null;
                }
                catch
                {
                    try { famDoc?.Close(false); } catch { }
                }
            }
            catch { }
        }

        private static Extrusion CreateAxisCylinder(Document famDoc, XYZ axisNormal, XYZ originPt, double radFt, double lenFt)
        {
            Plane pl = Plane.CreateByNormalAndOrigin(axisNormal, originPt);
            SketchPlane sp = SketchPlane.Create(famDoc, pl);
            XYZ u = pl.XVec.Normalize();
            XYZ v = pl.YVec.Normalize();
            XYZ p0 = originPt + u * radFt;
            XYZ p1 = originPt - u * radFt;
            XYZ pTop = originPt + v * radFt;
            XYZ pBot = originPt - v * radFt;
            var arr = new CurveArray();
            arr.Append(Arc.Create(p0, p1, pTop));
            arr.Append(Arc.Create(p1, p0, pBot));
            var loops = new CurveArrArray();
            loops.Append(arr);
            return famDoc.FamilyCreate.NewExtrusion(true, loops, sp, Math.Max(0.01, lenFt));
        }

        private static FamilyParameter TryAddLengthFamilyParam(Document famDoc, string name, double defaultValFt)
        {
            try
            {
                FamilyManager fm = famDoc.FamilyManager;
                FamilyParameter fp = null;
#if REVIT2022_OR_GREATER
                fp = fm.AddParameter(name, GroupTypeId.Geometry, SpecTypeId.Length, true);
#else
                fp = fm.AddParameter(name, BuiltInParameterGroup.PG_GEOMETRY, ParameterType.Length, true);
#endif
                if (fp != null) fm.Set(fp, defaultValFt);
                return fp;
            }
            catch { return null; }
        }

        private static void SetAndAssociateRadius(Document famDoc, ConnectorElement c, double valFt, FamilyParameter fp)
        {
            try
            {
                Parameter pRad = c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                if (pRad != null && !pRad.IsReadOnly) pRad.Set(valFt);
                if (pRad != null && fp != null && famDoc.FamilyManager.CanElementParameterBeAssociated(pRad))
                    famDoc.FamilyManager.AssociateElementParameterToFamilyParameter(pRad, fp);
            }
            catch { }
        }

        private static string FindOfficialAutodeskLibraryRfa(RevitAppServices app, string[] globs)
        {
            if (globs == null || globs.Length == 0) return "";
            string ver = app.VersionNumber ?? "";
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string[] roots =
            {
                Path.Combine(progData, "Autodesk", $"RVT {ver}", "Libraries"),
                Path.Combine(progData, "Autodesk", "RVT " + ver, "Libraries", "English"),
                Path.Combine(progData, "Autodesk", "RVT " + ver, "Libraries", "US Imperial"),
                Path.Combine(progData, "Autodesk", "RVT " + ver, "Libraries", "US Metric")
            };

            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                foreach (string pattern in globs)
                {
                    try
                    {
                        var hits = Directory.GetFiles(root, pattern, SearchOption.AllDirectories);
                        if (hits.Length > 0) return hits[0];
                    }
                    catch { }
                }
            }
            return "";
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

            string[] preferredNames = { "Metric Generic Model.rft", "Generic Model.rft", "Metric Furniture.rft" };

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
