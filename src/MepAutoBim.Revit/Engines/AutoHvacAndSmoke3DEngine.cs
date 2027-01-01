using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public enum TerminalConnectionMode
    {
        FlexDuctSide = 0,   // فليكسيبل من الجنب (Side Take-Off — افتراضي SMACNA بدون تطبيب الوش)
        FlexDuctBottom = 1, // فليكسيبل من البطن (Bottom Take-Off)
        RigidDuct = 2       // صاج صلب مباشر (Rigid Drop + Elbow/Tee)
    }

    public enum HvacSystemArchitecture
    {
        CentralAhuDucted = 0,   // نظام مركزي (Air Handling Unit — صاج سبلاي + ريتيرن مركزي)
        DuctedSplitPerRoom = 1, // نظام اسبليت دكتد (ماكينة مستقلة لكل غرفة بالـ TR أو ACH)
        WallMountedSplitAc = 2  // نظام الاسبليت الجداري العادي (وحدة داخلية IDU + وحدة خارجية ODU | حد أقصى 3 طن للوحدة)
    }

    public enum HvacReturnMode
    {
        CeilingReturnDucted = 0,     // سيلينج ريتيرن متصل بشبكة صاج ريتيرن
        LowReturnDucted = 1,         // لو ريتيرن (نازل للأرض 350 مم مع جريلة جانبية + صاج متصل)
        FreeCeilingReturnNoDuct = 2, // جريلات ريتيرن في السقف بدون صاج (للـ Ducted Split / Plenum)
        NoReturn = 3                 // سبلاي فقط بدون ريتيرن
    }

    public enum HvacLoadSizingMode
    {
        AutoTrByOccupancyPlus25Pct = 0, // تلقائي بالطن التبريدي حسب النشاط + 25% أمان (400 CFM/TR)
        ManualTrFromTable = 1,          // يدوي بالطن التبريدي من عمود TR في الجدول (× 400 CFM)
        ManualAchFromTable = 2          // بعدد مرات تغيير الهواء من عمود ACH في الجدول
    }

    public enum SupplyDiffuserKind
    {
        Square60x60 = 0,           // 600x600 mm Square Ceiling Diffuser
        LinearSlotWithPlenum = 1   // Linear Slot Diffuser + Side Plenum Box
    }

    public enum LinearSlotSizeOption
    {
        AutoByCfm = 0,    // Auto-select 1200 / 1500 / 1800 / 2400 mm by diffuser CFM
        Slot1200mm = 1,   // 1200 mm (4 ft, 2-Slot)
        Slot1500mm = 2,   // 1500 mm (5 ft, 2-Slot)
        Slot1800mm = 3,   // 1800 mm (6 ft, 3-Slot)
        Slot2400mm = 4    // 2400 mm (8 ft, 3-Slot)
    }

    public class Hvac3DOptions
    {
        public HvacSystemArchitecture SystemArchitecture { get; set; } = HvacSystemArchitecture.CentralAhuDucted;
        public HvacReturnMode ReturnMode { get; set; } = HvacReturnMode.CeilingReturnDucted;
        public HvacLoadSizingMode LoadSizingMode { get; set; } = HvacLoadSizingMode.AutoTrByOccupancyPlus25Pct;
        public double CoolingSafetyPercent { get; set; } = 25.0; // معامل أمان التبريد 25% للـ Ducted Split
        public double CfmPerTon { get; set; } = 400.0;           // 400 CFM لكل 1 طن تبريد
        public double LowReturnMountingHeightMm { get; set; } = 350.0; // ارتفاع جريلة اللو ريتيرن فوق الأرض
        public SupplyDiffuserKind DiffuserKind { get; set; } = SupplyDiffuserKind.LinearSlotWithPlenum;
        public LinearSlotSizeOption SlotSizeOption { get; set; } = LinearSlotSizeOption.AutoByCfm;
        public double MaxTrPerDuctedSplitUnit { get; set; } = 10.0;   // أقصى طن لماكينة الدكتد الواحدة (للغرف الكبيرة يقسمها تلقائياً!)
        public double MaxTrPerWallSplitUnit { get; set; } = 3.0;      // أقصى طن لوحدة الاسبليت الجداري العادي (3 طن قياسي)
        public double MaxFlexLengthM { get; set; } = 1.5;             // أقصى طول فليكسيبل مسموح (1.5 م قياسي — ماكس 1.8 م)

        public bool UseThreeLevelTreeDistribution { get; set; } = true;
        public double SubMainSpacingM { get; set; } = 14.0;
        public double MaxMainVelocityMs { get; set; } = 6.5;
        public double MaxSmokeVelocityMs { get; set; } = 10.0;
        public double MaxDuctWidthMm { get; set; } = 1400.0;
        public double MaxDuctHeightMm { get; set; } = 400.0;
        public double MaxAspectRatio { get; set; } = 4.0;
        public double DuctClearanceAboveCeilingMm { get; set; } = 680.0;
        public double TargetCfmPerDiffuser { get; set; } = 450.0;
        public double TargetCfmPerSmokeGrille { get; set; } = 1000.0;
        public bool AutoInsertFsdAtFireWalls { get; set; } = true;

        public TerminalConnectionMode TerminalConnection { get; set; } = TerminalConnectionMode.FlexDuctSide;
        public bool PlaceVolumeControlDamper { get; set; } = true;
        public double EspSafetyPercent { get; set; } = 15.0;
    }

    public class Hvac3DReport
    {
        public string ModeLabel { get; set; } = "HVAC 3D";
        public string RunTag { get; set; } = "";
        public int LevelsProcessed { get; set; }
        public int SubMainsCreated { get; set; }
        public int RoomsServed { get; set; }
        public int DuctedSplitUnitsPlaced { get; set; }
        public int WallSplitIndoorUnitsPlaced { get; set; }
        public int WallSplitOutdoorUnitsPlaced { get; set; }
        public double TotalCoolingTons { get; set; }
        public int TerminalsPlaced { get; set; }
        public int ReturnGrillesPlaced { get; set; }
        public int TerminalsConnected { get; set; }
        public int FlexDuctsCreated { get; set; }
        public double TotalCfm { get; set; }
        public int DuctsCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int TransitionsCreated { get; set; }
        public int TeesOrTakeoffsCreated { get; set; }
        public int VcdPlaced { get; set; }
        public int FsdPlaced { get; set; }
        public int FansPlaced { get; set; }
        public double EstimatedEspPa { get; set; }
        public double EstimatedEspInWg => EstimatedEspPa / 249.0889;
        public List<string> CreatedSheets { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public string ToSummaryString()
        {
            string unitLine = "";
            if (DuctedSplitUnitsPlaced > 0)
                unitLine += $"• Ducted Split Units: {DuctedSplitUnitsPlaced} unit(s)  |  Total Cooling: {TotalCoolingTons:0.0} TR\n";
            if (WallSplitIndoorUnitsPlaced > 0)
                unitLine += $"• Wall-Mounted Split AC (Max 3.0 TR/Unit): {WallSplitIndoorUnitsPlaced} IDU + {WallSplitOutdoorUnitsPlaced} ODU  |  Total: {TotalCoolingTons:0.0} TR\n";

            string msg =
                $"System: {ModeLabel}  |  Run: {RunTag}\n" +
                $"• Levels: {LevelsProcessed}  |  Rooms Served: {RoomsServed}  |  Sub-Mains: {SubMainsCreated}\n" +
                unitLine +
                $"• Supply Terminals: {TerminalsPlaced}  |  Return Grilles: {ReturnGrillesPlaced}  |  Connected: {TerminalsConnected} (Flex: {FlexDuctsCreated})\n" +
                $"• Total Airflow: {TotalCfm:0} CFM  |  Duct Segments: {DuctsCreated}\n" +
                $"• Fittings: Elbows={ElbowsCreated} | Reducers={TransitionsCreated} | 45° Take-Offs/Tees={TeesOrTakeoffsCreated}\n" +
                $"• Dampers & Equipment: VCD={VcdPlaced} | FSD={FsdPlaced} | SEF Fans={FansPlaced}\n" +
                $"• Estimated ESP: {EstimatedEspPa:0} Pa ({EstimatedEspInWg:0.00} in.wg)";
            if (CreatedSheets.Count > 0)
                msg += "\n• Dedicated Sheets:\n  - " + string.Join("\n  - ", CreatedSheets);
            if (Notes.Count > 0)
                msg += "\n\nNotes:\n- " + string.Join("\n- ", Notes.Take(6));
            return msg;
        }
    }

    internal class PlacedAirTerminalNode
    {
        public MepPt2D PtMm { get; set; }
        public double CeilZMm { get; set; }
        public double Cfm { get; set; }
        public string RoomTag { get; set; }
        public Element Element { get; set; }
        public Connector DuctConnector { get; set; }
        public XYZ TopConnectXyz { get; set; }
    }

    /// <summary>
    /// محرك التكييف والتهوية وسحب الدخان ثلاثي الأبعاد (v1.5.0 — مترابط 100%):
    /// • ربط الجريلات تلقائياً عبر فليكسيبل (FlexDuct.Create — افتراضي) أو صاج صلب (Rigid Drop) حسب اختيار المستخدم
    /// • Tee / Take-Off نظيفة خارج جدار الصاج الرئيسي (بدون تداخل على المحور!)
    /// • Reducers (Transitions) صحيحة بفجوة 180 مم بعد كل تفريعة
    /// • Volume Control Damper (VCD) مدمج داخل مسار الصاج (Inline) بنفس منسوب المحور وبخيار مستقل (مفعّل افتراضياً)!
    /// </summary>
    public static class AutoHvacAndSmoke3DEngine
    {
        public static Hvac3DReport BuildHvac3DNetwork(
            Document doc,
            XYZ ahuOrRiserPtFeet,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsFromGrid,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            if (opts.SystemArchitecture == HvacSystemArchitecture.DuctedSplitPerRoom)
                return BuildDuctedSplitPerRoomNetwork(doc, selectedFloors, editedRoomsFromGrid, scan, opts, runSession);
            if (opts.SystemArchitecture == HvacSystemArchitecture.WallMountedSplitAc)
                return BuildWallMountedSplitAcNetwork(doc, selectedFloors, editedRoomsFromGrid, scan, opts, runSession);

            string connLbl = opts.TerminalConnection == TerminalConnectionMode.RigidDuct
                ? "Rigid"
                : (opts.TerminalConnection == TerminalConnectionMode.FlexDuctBottom ? "Flex Bottom" : "Flex Side");
            string retLbl = opts.ReturnMode == HvacReturnMode.LowReturnDucted
                ? "Low Return"
                : (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted
                    ? "Ceiling Return"
                    : (opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct ? "Free Ceiling Return" : "Supply Only"));

            var report = new Hvac3DReport
            {
                ModeLabel = $"Central AHU 3D ({connLbl} | {retLbl} | VCD={(opts.PlaceVolumeControlDamper ? "ON" : "OFF")})",
                RunTag = runSession != null ? runSession.RunTag : "HV-DIRECT"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType supSysType = ResolveMechSystemType(doc, profile.HvacSupplySystemName, MEPSystemClassification.SupplyAir, "supply", "fresh");
            MechanicalSystemType retSysType = ResolveMechSystemType(doc, profile.HvacReturnSystemName, MEPSystemClassification.ReturnAir, "return", "exhaust") ?? supSysType;
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

            if (ductType == null || supSysType == null)
            {
                report.Notes.Add("No Rectangular DuctType or Supply MechanicalSystemType found in project.");
                return report;
            }

            EnsureHvacSystemTypeGraphics(doc, supSysType, retSysType, null);
            var roomOverrides = BuildRoomOverrideLookup(editedRoomsFromGrid);
            double worstFloorEspPa = 0.0;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int ahuFlIdx = 0;

            foreach (var fp in orderedFloors)
            {
                ahuFlIdx++;
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;
                MepStatusStrip.ReportRange($"HVAC AHU 3D: Floor {fp.LevelName} ({ahuFlIdx}/{orderedFloors.Count})...", ahuFlIdx - 1, orderedFloors.Count, 15, 90);

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = levelWalls.Where(w0 => w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();

                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                double ductZMm = floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm;
                double ductZFt = RevitUnitHelper.MmToFeet(ductZMm);

                var floorSupplyTerminals = new List<PlacedAirTerminalNode>();
                var floorCeilingReturnTerminals = new List<PlacedAirTerminalNode>();
                var floorLowReturnNodes = new List<(MepPt2D WallPtMm, MepPt2D InwardDir, double Cfm, double LowZMm, string RoomName, Element GrilleEl)>();

                foreach (var rm in levelRooms)
                {
                    ApplyRoomOverrides(rm, roomOverrides);
                    if (rm.Activity == RoomActivityKind.StairEnclosure) continue;

                    double roomCfm = ComputeRoomDesignCfm(rm, opts, out double roomTr);
                    if (roomCfm < 35.0) continue;

                    int targetCount = Math.Max(1, (int)Math.Ceiling(roomCfm / Math.Max(100.0, opts.TargetCfmPerDiffuser)));
                    var grid = ComputeRoomOrCorridorSupplyGrid(rm, targetCount, levelCols);
                    int placedInRoom = Math.Max(1, grid.Points.Count);
                    double cfmEach = roomCfm / placedInRoom;
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                    report.RoomsServed++;
                    report.TotalCfm += roomCfm;
                    report.TotalCoolingTons += roomTr;

                    string supPrefix = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? "LSD" : "SCD";
                    string retPrefix = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? "LRD" : "RCD";

                    // 1) Supply Terminals (Multi-Size Linear Slot + Plenum OR 600x600 Square)
                    foreach (var pt in grid.Points)
                    {
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element termEl = PlaceMatchedSupplyOrReturnTerminal(
                            doc, floorView, lvl, tPt, grid.DominantAngleRad, isReturn: false, cfmEach,
                            $"{supPrefix}-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"Supply | {rm.RoomName} | {roomTr:0.#}TR | {cfmEach:0} CFM",
                            report.RunTag, profile, opts);
                        if (termEl != null)
                        {
                            report.TerminalsPlaced++;
                            Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(termEl, Domain.DomainHvac);
                            floorSupplyTerminals.Add(new PlacedAirTerminalNode
                            {
                                PtMm = pt,
                                CeilZMm = ceilZMm,
                                Cfm = cfmEach,
                                RoomTag = rm.RoomName,
                                Element = termEl,
                                DuctConnector = dConn,
                                TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                            });
                        }
                    }

                    // 2) توزيع مخارج الريتيرن للغرفة بنفس كمية الـ CFM (سيلينج ريتيرن أو لو ريتيرن نازل للأرض!)
                    if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted || opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct)
                    {
                        int retCnt = Math.Max(1, (int)Math.Ceiling(roomCfm / Math.Max(200.0, opts.TargetCfmPerDiffuser * 1.25)));
                        double retCfmEach = roomCfm / retCnt;
                        var retPts = ComputeStaggeredCeilingReturnPoints(rm, grid.Points, retCnt, levelCols);

                        foreach (var rpt in retPts)
                        {
                            XYZ rXyz = new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            Element rEl = PlaceMatchedSupplyOrReturnTerminal(
                                doc, floorView, lvl, rXyz, grid.DominantAngleRad, isReturn: true, retCfmEach,
                                $"{retPrefix}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                $"Return | {rm.RoomName} | {retCfmEach:0} CFM",
                                report.RunTag, profile, opts);
                            if (rEl != null)
                            {
                                report.ReturnGrillesPlaced++;
                                Connector rConn = MepNetworkConnectivityHelper.GetPrimaryConnector(rEl, Domain.DomainHvac);
                                floorCeilingReturnTerminals.Add(new PlacedAirTerminalNode
                                {
                                    PtMm = rpt,
                                    CeilZMm = ceilZMm,
                                    Cfm = retCfmEach,
                                    RoomTag = rm.RoomName,
                                    Element = rEl,
                                    DuctConnector = rConn,
                                    TopConnectXyz = rConn != null ? rConn.Origin : (rXyz + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                                });
                            }
                        }
                    }
                    else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted)
                    {
                        // لو ريتيرن: وضع جريلة ريتيرن جانبية قريبة من الأرض (350 مم) على جدار الغرفة مع تجنّب الأبواب!
                        if (TryPickLowReturnWallPoint(rm, levelWalls, levelDoors, out MepPt2D wallPtMm, out MepPt2D inwardDir, out double grilleRotRad))
                        {
                            double lowZMm = floorZMm + opts.LowReturnMountingHeightMm;
                            XYZ lowXyz = new XYZ(RevitUnitHelper.MmToFeet(wallPtMm.X), RevitUnitHelper.MmToFeet(wallPtMm.Y), RevitUnitHelper.MmToFeet(lowZMm));
                            Element lrgEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.LowReturnGrille, profile.LowReturnGrilleFamily,
                                lowXyz, lvl, grilleRotRad, $"LRG-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                $"Low Return @ {opts.LowReturnMountingHeightMm:0}mm | {rm.RoomName} | {roomCfm:0} CFM",
                                report.RunTag, flowCfm: roomCfm);
                            if (lrgEl != null)
                            {
                                report.ReturnGrillesPlaced++;
                                floorLowReturnNodes.Add((wallPtMm, inwardDir, roomCfm, lowZMm, rm.RoomName, lrgEl));
                            }
                        }
                    }
                }

                // A) بناء شبكة صاج السبلاي المركزية
                if (floorSupplyTerminals.Count > 0)
                {
                    double floorEsp = BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, supSysType.Id, flexType,
                        ahuOrRiserPtFeet, ductZFt, floorSupplyTerminals, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: false, fp.LevelName, report);
                    if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
                }

                // B) شبكة صاج الريتيرن المركزية بإزاحة ثلاثية الأبعاد كاملة عن السبلاي (Y+1100mm, X+950mm, Z+Max(420, MaxH+80)mm) لمنع أي تعارض!
                XYZ retAnchorPtFt = ahuOrRiserPtFeet + new XYZ(0.0, RevitUnitHelper.MmToFeet(1100.0), 0.0);
                double retZClearMm = Math.Max(420.0, opts.MaxDuctHeightMm + 80.0);
                double retDuctZFt = ductZFt + RevitUnitHelper.MmToFeet(retZClearMm);

                if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted && floorCeilingReturnTerminals.Count > 0 && retSysType != null)
                {
                    BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, retSysType.Id, flexType,
                        retAnchorPtFt, retDuctZFt, floorCeilingReturnTerminals, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: false, fp.LevelName + "-RET", report, subMainXOffsetMm: 950.0);
                }
                else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted && floorLowReturnNodes.Count > 0 && retSysType != null)
                {
                    // لكل غرفة لو ريتيرن: بناء Drop صاج رأسي ينزل من منسوب سقف الريتيرن حتى جريلة اللو ريتيرن عند الأرض (350 مم)
                    // ثم ربط أعلى كل Drop بشبكة الريتيرن العلوية الراجعة للـ AHU!
                    var lowRetTopNodes = new List<PlacedAirTerminalNode>();
                    foreach (var lr in floorLowReturnNodes)
                    {
                        EngineeringCodeCore.SizeRectangularDuct(
                            Math.Max(100.0, lr.Cfm), opts.MaxMainVelocityMs * 0.65, 500.0, 250.0, 3.0,
                            out double dW, out double dH, out _, out _);
                        double dropW = Math.Min(450.0, Math.Max(200.0, dW));
                        double dropH = Math.Min(250.0, Math.Max(150.0, dH));

                        // إزاحة الدروب الرأسي 160 مم داخل الغرفة محاذياً للجدار
                        double dropXMm = lr.WallPtMm.X + lr.InwardDir.X * 160.0;
                        double dropYMm = lr.WallPtMm.Y + lr.InwardDir.Y * 160.0;
                        XYZ dropTop = new XYZ(RevitUnitHelper.MmToFeet(dropXMm), RevitUnitHelper.MmToFeet(dropYMm), retDuctZFt - RevitUnitHelper.MmToFeet(140.0));
                        XYZ dropBot = new XYZ(RevitUnitHelper.MmToFeet(dropXMm), RevitUnitHelper.MmToFeet(dropYMm), RevitUnitHelper.MmToFeet(lr.LowZMm));

                        Duct vDrop = CreateRectDuctSafe(doc, retSysType.Id, ductType.Id, lvl.Id, dropTop, dropBot, dropW, dropH, report.RunTag, $"Low Return Drop {dropW:0}x{dropH:0}");
                        if (vDrop != null)
                        {
                            report.DuctsCreated++;
                            Connector lrgConn = MepNetworkConnectivityHelper.GetPrimaryConnector(lr.GrilleEl, Domain.DomainHvac);
                            if (lrgConn != null)
                            {
                                doc.Regenerate();
                                if (MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, vDrop, lrgConn))
                                    report.TerminalsConnected++;
                            }

                            lowRetTopNodes.Add(new PlacedAirTerminalNode
                            {
                                PtMm = new MepPt2D(dropXMm, dropYMm),
                                CeilZMm = RevitUnitHelper.FeetToMm(retDuctZFt - RevitUnitHelper.MmToFeet(140.0)),
                                Cfm = lr.Cfm,
                                RoomTag = lr.RoomName,
                                Element = vDrop,
                                DuctConnector = MepNetworkConnectivityHelper.GetUnusedConnectorNearest(vDrop, dropTop),
                                TopConnectXyz = dropTop
                            });
                        }
                    }

                    if (lowRetTopNodes.Count > 0)
                    {
                        var lowRetOpts = new Hvac3DOptions
                        {
                            UseThreeLevelTreeDistribution = opts.UseThreeLevelTreeDistribution,
                            SubMainSpacingM = opts.SubMainSpacingM,
                            MaxMainVelocityMs = opts.MaxMainVelocityMs,
                            MaxDuctWidthMm = opts.MaxDuctWidthMm,
                            MaxDuctHeightMm = opts.MaxDuctHeightMm,
                            MaxAspectRatio = opts.MaxAspectRatio,
                            AutoInsertFsdAtFireWalls = opts.AutoInsertFsdAtFireWalls,
                            PlaceVolumeControlDamper = opts.PlaceVolumeControlDamper,
                            TerminalConnection = TerminalConnectionMode.RigidDuct
                        };
                        BuildConnectedThreeLevelDuctTree(
                            doc, floorView, lvl, ductType, retSysType.Id, flexType,
                            retAnchorPtFt, retDuctZFt, lowRetTopNodes, fireWalls, placedFsdPtsMm,
                            profile, lowRetOpts, isSmoke: false, fp.LevelName + "-LRET", report, subMainXOffsetMm: 950.0);
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        /// <summary>
        /// محرك نظام الاسبليت الدكتد المستقل لكل غرفة (Ducted Split Unit per Room — v2.3.0):
        /// • يحسب الطن التبريدي (TR) + 25% أمان حسب نشاط الغرفة (أو TR يدوي أو ACH) ← CFM (400 CFM/TR)
        /// • يضع ماكينة اسبليت دكتد (Ducted Split FCU) داخل سقف كل غرفة بالاسم والمقاس
        /// • يخرج صاج سبلاي مستقيم من بق الماكينة على طول الغرفة + VCD + مساليب + فليكسيبل من الجنب/البطن للديفيوزرات
        /// • يضع جريلات الريتيرن للغرفة: إما حرة في السقف بدون صاج (Free Return)، أو متصلة بصاج ريتيرن بظهر الماكينة، أو لو ريتيرن نازل للأرض!
        /// </summary>
        public static Hvac3DReport BuildDuctedSplitPerRoomNetwork(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsFromGrid,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            string retLbl = opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct
                ? "Free Ceiling Return"
                : (opts.ReturnMode == HvacReturnMode.LowReturnDucted
                    ? "Low Return"
                    : (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted ? "Ducted Return" : "Supply Only"));
            string diffLbl = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? "Linear Slot+Plenum" : "60x60 Diffuser";

            var report = new Hvac3DReport
            {
                ModeLabel = $"Ducted Split ({diffLbl} | {retLbl} | Flex<={opts.MaxFlexLengthM:0.0}m)",
                RunTag = runSession != null ? runSession.RunTag : "HV-DS"
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType supSysType = ResolveMechSystemType(doc, profile.HvacSupplySystemName, MEPSystemClassification.SupplyAir, "supply", "fresh");
            MechanicalSystemType retSysType = ResolveMechSystemType(doc, profile.HvacReturnSystemName, MEPSystemClassification.ReturnAir, "return", "exhaust") ?? supSysType;
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

            if (ductType == null || supSysType == null)
            {
                report.Notes.Add("No Rectangular DuctType or Supply MechanicalSystemType found in project.");
                return report;
            }

            EnsureHvacSystemTypeGraphics(doc, supSysType, retSysType, null);
            bool hasNativeBevel = MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, ductType);
            var roomOverrides = BuildRoomOverrideLookup(editedRoomsFromGrid);
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();

            StandardMepFamilyKind supKind = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum
                ? StandardMepFamilyKind.LinearSlotDiffuserPlenum
                : StandardMepFamilyKind.SupplyDiffuser;
            string supMapped = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum
                ? profile.LinearSlotDiffuserFamily
                : profile.SupplyDiffuserFamily;
            string supPrefix = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? "LSD" : "SCD";
            int dsTotalRooms = Math.Max(1, scan.Rooms.Count);
            int dsRoomDone = 0;

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                double floorZMm = fp.ElevationM * 1000.0;

                foreach (var rm in levelRooms)
                {
                    dsRoomDone++;
                    MepStatusStrip.ReportRange($"HVAC Ducted Split: {fp.LevelName} — {rm.RoomName} ({dsRoomDone}/{dsTotalRooms})", dsRoomDone, dsTotalRooms, 15, 92);
                    ApplyRoomOverrides(rm, roomOverrides);
                    if (rm.Activity == RoomActivityKind.StairEnclosure || rm.Activity == RoomActivityKind.Toilet || rm.Activity == RoomActivityKind.Parking)
                        continue;

                    double roomCfm = ComputeRoomDesignCfm(rm, opts, out double roomTr);
                    if (roomCfm < 120.0 || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;

                    rm.OuterBoundary.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
                    double lenX = Math.Max(1000.0, maxX - minX);
                    double lenY = Math.Max(1000.0, maxY - minY);
                    bool runAlongX = lenX >= lenY;

                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                    // منسوب الصاج 520 مم فوق السقف (يعطي فليكسيبل قصير جداً 40–55 سم فوق الجريلات!)
                    double unitZMm = ceilZMm + Math.Max(480.0, Math.Min(650.0, opts.DuctClearanceAboveCeilingMm));
                    double unitZFt = RevitUnitHelper.MmToFeet(unitZMm);

                    report.RoomsServed++;
                    report.TotalCfm += roomCfm;
                    report.TotalCoolingTons += roomTr;

                    // 1) تحديد عدد الماكينات للغرفة: يحترم العدد المعدّل يدوياً من المستخدم في الجدول (Units)، وإلا يقترح تلقائياً حسب MaxTrPerDuctedSplitUnit (مثلاً 35 TR -> 4 ماكينات)!
                    double capTr = Math.Max(2.5, opts.MaxTrPerDuctedSplitUnit);
                    int unitCount = rm.UserEditedUnitCount
                        ? Math.Max(1, rm.DuctedSplitUnitCount)
                        : Math.Max(1, (int)Math.Ceiling(Math.Max(0.5, roomTr) / capTr));
                    double trPerUnit = roomTr / unitCount;

                    // 2) توزيع مخارج السبلاي داخل الغرفة (سنتر الطرقة للطرقات، و60×60 أو سلوت ديفيوزر + بلينام بوكس!)
                    int targetDiffs = Math.Max(unitCount, (int)Math.Ceiling(roomCfm / Math.Max(150.0, opts.TargetCfmPerDiffuser)));
                    var supGrid = ComputeRoomOrCorridorSupplyGrid(rm, targetDiffs, levelCols);
                    int actualDiffs = Math.Max(1, supGrid.Points.Count);
                    double cfmEach = roomCfm / actualDiffs;
                    double supRot = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? supGrid.DominantAngleRad : 0.0;

                    var roomSupNodes = new List<PlacedAirTerminalNode>();
                    string dsRetPrefix = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum ? "LRD" : "RCD";
                    foreach (var pt in supGrid.Points)
                    {
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element termEl = PlaceMatchedSupplyOrReturnTerminal(
                            doc, floorView, lvl, tPt, supGrid.DominantAngleRad, isReturn: false, cfmEach,
                            $"{supPrefix}-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"DS Supply | {rm.RoomName} | {trPerUnit:0.#}TR/Unit | {cfmEach:0} CFM",
                            report.RunTag, profile, opts);
                        if (termEl != null)
                        {
                            report.TerminalsPlaced++;
                            Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(termEl, Domain.DomainHvac);
                            roomSupNodes.Add(new PlacedAirTerminalNode
                            {
                                PtMm = pt,
                                CeilZMm = ceilZMm,
                                Cfm = cfmEach,
                                RoomTag = rm.RoomName,
                                Element = termEl,
                                DuctConnector = dConn,
                                TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                            });
                        }
                    }

                    // 3) تقسيم الجريلات على unitCount نطاقاً متوازناً (مثلاً غرفة كبيرة بـ 3 ماكينات تُقسّم لـ 3 نطاقات مستقلة!)
                    var sortedAll = (runAlongX
                        ? roomSupNodes.OrderBy(n0 => n0.PtMm.X).ThenBy(n0 => n0.PtMm.Y)
                        : roomSupNodes.OrderBy(n0 => n0.PtMm.Y).ThenBy(n0 => n0.PtMm.X)).ToList();

                    int effUnits = Math.Min(unitCount, Math.Max(1, sortedAll.Count));
                    var unitGroups = PartitionDiffusersIntoUnitZones(sortedAll, effUnits);
                    var placedFcus = new List<(Element FcuEl, double UnitXMm, double UnitYMm, bool AlongX, List<PlacedAirTerminalNode> ZoneSupNodes)>();

                    for (int u = 0; u < unitGroups.Count; u++)
                    {
                        var zoneNodes = unitGroups[u];
                        if (zoneNodes.Count == 0) continue;

                        double zMinX = zoneNodes.Min(n0 => n0.PtMm.X);
                        double zMaxX = zoneNodes.Max(n0 => n0.PtMm.X);
                        double zMinY = zoneNodes.Min(n0 => n0.PtMm.Y);
                        double zMaxY = zoneNodes.Max(n0 => n0.PtMm.Y);
                        double zSpanX = zMaxX - zMinX;
                        double zSpanY = zMaxY - zMinY;
                        bool zoneAlongX = (unitGroups.Count == 1) ? runAlongX : (zSpanX >= zSpanY);

                        double zoneMidX = (zMinX + zMaxX) * 0.5;
                        double zoneMidY = (zMinY + zMaxY) * 0.5;
                        MepPt2D desiredUnitPt = zoneAlongX
                            ? new MepPt2D(Math.Max(minX + 750.0, zMinX - 850.0), zoneMidY)
                            : new MepPt2D(zoneMidX, Math.Max(minY + 750.0, zMinY - 850.0));

                        // ضمان 100% بقاء الماكينة داخل حيز الغرفة الحقيقي (تحترم الشطفة والجدران المائلة ولا تخرج أبداً خارج الغرفة!)
                        MepPt2D safeUnitPt = EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, desiredUnitPt, 680.0);
                        double unitRot = zoneAlongX ? 0.0 : (Math.PI * 0.5);

                        XYZ unitPtFt = new XYZ(RevitUnitHelper.MmToFeet(safeUnitPt.X), RevitUnitHelper.MmToFeet(safeUnitPt.Y), unitZFt);
                        Element fcuEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.DuctedSplitUnit, profile.DuctedSplitUnitFamily,
                            unitPtFt, lvl, unitRot, $"DS-{fp.LevelName}-{report.DuctedSplitUnitsPlaced + 1:00}",
                            $"Ducted Split ({u + 1}/{unitGroups.Count}) | {rm.RoomName} | {trPerUnit:0.#} TR | {zoneNodes.Sum(n0 => n0.Cfm):0} CFM",
                            report.RunTag, draw2DSymbol: false);
                        if (fcuEl != null) report.DuctedSplitUnitsPlaced++;
                        placedFcus.Add((fcuEl, safeUnitPt.X, safeUnitPt.Y, zoneAlongX, zoneNodes));

                        // بناء الصاج الرئيسي + البرانشات الفرعية العمودية 90° فوق الجريلات + فليكسيبل قصير (40–60 سم، <= 1.5م)!
                        BuildDuctedSplitSupplyTreeWithShortFlex(
                            doc, lvl, ductType.Id, supSysType.Id, flexType,
                            fcuEl, rm.OuterBoundary, safeUnitPt.X, safeUnitPt.Y, unitZFt, zoneAlongX,
                            zoneNodes, profile, opts, fp.LevelName, report.RunTag, report);
                    }

                    // 4) توزيع الريتيرن الصحيح لكل ماكينة دكتد داخل نطاقها (بدون خروج خارج الجدار وبدون تكديس عشوائي!)
                    if (opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct || opts.ReturnMode == HvacReturnMode.CeilingReturnDucted)
                    {
                        var allUsedReturnPts = new List<MepPt2D>();
                        foreach (var fcu in placedFcus)
                        {
                            double zoneCfm = Math.Max(150.0, fcu.ZoneSupNodes.Sum(n0 => n0.Cfm));
                            int zoneRetCnt = Math.Max(1, (int)Math.Ceiling(zoneCfm / Math.Max(300.0, opts.TargetCfmPerDiffuser * 1.45)));
                            double retCfmEach = zoneCfm / zoneRetCnt;

                            var zoneRetPts = ComputeDuctedSplitZoneReturnPoints(
                                rm, fcu.UnitXMm, fcu.UnitYMm, fcu.AlongX, fcu.ZoneSupNodes, supGrid.Points, allUsedReturnPts, zoneRetCnt, levelCols);
                            var fcuRetNodes = new List<PlacedAirTerminalNode>();

                            foreach (var rpt in zoneRetPts)
                            {
                                allUsedReturnPts.Add(rpt);
                                XYZ rXyz = new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                                Element rEl = PlaceMatchedSupplyOrReturnTerminal(
                                    doc, floorView, lvl, rXyz, fcu.AlongX ? 0.0 : (Math.PI * 0.5), isReturn: true, retCfmEach,
                                    $"{dsRetPrefix}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                    $"DS Return ({(opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct ? "Free Ceiling" : "Ducted")}) | {rm.RoomName} | {retCfmEach:0} CFM",
                                    report.RunTag, profile, opts);
                                if (rEl != null)
                                {
                                    report.ReturnGrillesPlaced++;
                                    Connector rConn = MepNetworkConnectivityHelper.GetPrimaryConnector(rEl, Domain.DomainHvac);
                                    fcuRetNodes.Add(new PlacedAirTerminalNode
                                    {
                                        PtMm = rpt,
                                        CeilZMm = ceilZMm,
                                        Cfm = retCfmEach,
                                        RoomTag = rm.RoomName,
                                        Element = rEl,
                                        DuctConnector = rConn,
                                        TopConnectXyz = rConn != null ? rConn.Origin : (rXyz + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                                    });
                                }
                            }

                            if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted && fcuRetNodes.Count > 0 && retSysType != null)
                            {
                                BuildDuctedSplitReturnDuctForRoom(
                                    doc, lvl, ductType.Id, retSysType.Id, flexType,
                                    fcu.FcuEl, fcu.UnitXMm, fcu.UnitYMm, unitZFt, fcu.AlongX, fcuRetNodes,
                                    opts, report.RunTag, report, rm.OuterBoundary);
                            }
                        }
                    }
                    else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted && retSysType != null && placedFcus.Count > 0)
                    {
                        if (TryPickLowReturnWallPoint(rm, levelWalls, levelDoors, out MepPt2D wallPtMm, out MepPt2D inwardDir, out double grilleRotRad))
                        {
                            double lowZMm = floorZMm + opts.LowReturnMountingHeightMm;
                            XYZ lowXyz = new XYZ(RevitUnitHelper.MmToFeet(wallPtMm.X), RevitUnitHelper.MmToFeet(wallPtMm.Y), RevitUnitHelper.MmToFeet(lowZMm));
                            Element lrgEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.LowReturnGrille, profile.LowReturnGrilleFamily,
                                lowXyz, lvl, grilleRotRad, $"LRG-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                $"DS Low Return @ {opts.LowReturnMountingHeightMm:0}mm | {rm.RoomName} | {roomCfm:0} CFM",
                                report.RunTag, flowCfm: roomCfm);
                            if (lrgEl != null)
                            {
                                report.ReturnGrillesPlaced++;
                                var firstFcu = placedFcus[0];
                                ConnectDuctedSplitRearToLowReturnGrille(
                                    doc, lvl, ductType.Id, retSysType.Id,
                                    firstFcu.FcuEl, firstFcu.UnitXMm, firstFcu.UnitYMm, unitZFt, firstFcu.AlongX,
                                    wallPtMm, inwardDir, lowZMm, roomCfm, lrgEl, report.RunTag, report);
                            }
                        }
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = 85.0;
            return report;
        }

        internal static List<List<PlacedAirTerminalNode>> PartitionDiffusersIntoUnitZones(List<PlacedAirTerminalNode> ordered, int unitCount)
        {
            var groups = new List<List<PlacedAirTerminalNode>>();
            int n = ordered.Count;
            if (n == 0 || unitCount <= 1) { groups.Add(ordered); return groups; }

            for (int u = 0; u < unitCount; u++)
            {
                int i0 = (int)Math.Floor(u * (double)n / unitCount);
                int i1 = (int)Math.Floor((u + 1) * (double)n / unitCount);
                var grp = new List<PlacedAirTerminalNode>();
                for (int k = i0; k < i1 && k < n; k++) grp.Add(ordered[k]);
                if (grp.Count > 0) groups.Add(grp);
            }
            return groups;
        }

        /// <summary>
        /// يبني شبكة صاج سبلاي نظيفة لماكينة الاسبليت الدكتد (v2.5.0):
        /// 1) خط Trunk رئيسي مستقيم يخرج من بق الماكينة على المحور الطويل للغرفة (بمساليب Reducers بعد كل محطة)
        /// 2) لأي جريلات تبعد أكثر من 650 مم عن خط الـ Trunk (يميناً أو يساراً) -> يُخرج لها برانش صاج فرعي صلب عمودي 90° (Take-Off + VCD + Reducers)
        ///    يمر مباشرةً فوق الجريلات، ثم ينزل منها فليكسيبل قصير جداً (40–60 سم — ولا يتعدى أبداً 1.5 م!)
        /// </summary>
        internal static void BuildDuctedSplitSupplyTreeWithShortFlex(
            Document doc, Level lvl, ElementId ductTypeId, ElementId supSysId, FlexDuctType flexType,
            Element fcuEl, MepPolygon2D roomPoly, double unitXMm, double unitYMm, double unitZFt, bool runAlongX,
            List<PlacedAirTerminalNode> zoneNodes, FamilyMappingProfile profile, Hvac3DOptions opts,
            string levelName, string runTag, Hvac3DReport report)
        {
            if (zoneNodes == null || zoneNodes.Count == 0) return;

            bool useFlex = (opts.TerminalConnection != TerminalConnectionMode.RigidDuct) && (flexType != null);
            bool isSlotMode = opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum;
            double maxFlexMm = Math.Max(800.0, Math.Min(1800.0, opts.MaxFlexLengthM * 1000.0));

            // Group unit diffusers into sequential stations along the trunk axis (950mm tolerance)
            var sortedByAlong = zoneNodes.OrderBy(n0 => runAlongX ? n0.PtMm.X : n0.PtMm.Y).ToList();
            var stations = new List<List<PlacedAirTerminalNode>>();
            foreach (var nd in sortedByAlong)
            {
                double aCur = runAlongX ? nd.PtMm.X : nd.PtMm.Y;
                if (stations.Count == 0)
                    stations.Add(new List<PlacedAirTerminalNode> { nd });
                else
                {
                    double aPrev = runAlongX ? stations[stations.Count - 1][0].PtMm.X : stations[stations.Count - 1][0].PtMm.Y;
                    if (Math.Abs(aCur - aPrev) <= 950.0)
                        stations[stations.Count - 1].Add(nd);
                    else
                        stations.Add(new List<PlacedAirTerminalNode> { nd });
                }
            }

            double remCfm = zoneNodes.Sum(n0 => n0.Cfm);
            double startAlongMm = (runAlongX ? unitXMm : unitYMm) + 480.0;
            double trunkFixedMm = runAlongX ? unitYMm : unitXMm;
            double gapTransMm = 200.0;

            Connector fcuSupConn = MepNetworkConnectivityHelper.GetElementMepConnectors(fcuEl, Domain.DomainHvac)
                .FirstOrDefault(c0 => c0.DuctSystemType == DuctSystemType.SupplyAir);
            bool hasNativeBevel = MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, doc.GetElement(ductTypeId) as DuctType);

            Duct prevTrunk = null;
            double prevW = 0.0, prevH = 0.0;
            double curAlongMm = startAlongMm;

            for (int s = 0; s < stations.Count; s++)
            {
                var stNodes = stations[s];
                bool isLastSt = (s == stations.Count - 1);
                double stAlongMm = stNodes.Average(n0 => runAlongX ? n0.PtMm.X : n0.PtMm.Y);

                // Pre-split station diffusers into Direct (overhead), Positive-Side, and Negative-Side BEFORE building trunkSeg!
                var directNodes = new List<PlacedAirTerminalNode>();
                var posSideNodes = new List<PlacedAirTerminalNode>();
                var negSideNodes = new List<PlacedAirTerminalNode>();

                foreach (var nd in stNodes)
                {
                    double latOffMm = (runAlongX ? nd.PtMm.Y : nd.PtMm.X) - trunkFixedMm;
                    if (Math.Abs(latOffMm) <= 650.0) directNodes.Add(nd);
                    else if (latOffMm > 0.0) posSideNodes.Add(nd);
                    else negSideNodes.Add(nd);
                }

                bool hasPos = posSideNodes.Count > 0;
                bool hasNeg = negSideNodes.Count > 0;
                bool hasSideBranches = hasPos || hasNeg;

                // CRITICAL FIX: Compute the EXACT branch centerline coordinate (including 460mm Linear Slot offset)
                // BEFORE sizing trunkSeg so NO Take-Off can EVER fall inside a Reducer or past the end of trunkSeg!
                double branchAxisAlongMm = (isSlotMode && hasSideBranches) ? (stAlongMm + 460.0) : stAlongMm;
                // Keep branch axis safely ahead of the previous trunk transition + bevel clearance (min 340mm downstream of segStart!)
                double minSafeBranchAlongMm = curAlongMm + (prevTrunk != null ? (gapTransMm + 320.0) : 260.0);
                if (branchAxisAlongMm < minSafeBranchAlongMm)
                    branchAxisAlongMm = minSafeBranchAlongMm;

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remCfm), opts.MaxMainVelocityMs * 0.72, 700.0, Math.Min(300.0, opts.MaxDuctHeightMm), 3.0,
                    out double tW, out double tH, out _, out _);
                tH = Math.Max(200.0, tH);

                if (prevTrunk != null)
                {
                    tH = Math.Min(tH, prevH);
                    if (Math.Abs(tW - prevW) < 10.0 && Math.Abs(tH - prevH) < 10.0 && prevW >= 250.0)
                        tW = prevW - 50.0;
                }

                // Estimate largest branch width at this station to leave clean straight trunk wall downstream of Take-Off before any Reducer!
                double maxSideCfm = Math.Max(posSideNodes.Sum(n0 => n0.Cfm), negSideNodes.Sum(n0 => n0.Cfm));
                double maxBrWEst = 200.0;
                if (maxSideCfm > 10.0)
                {
                    EngineeringCodeCore.SizeRectangularDuct(
                        maxSideCfm, opts.MaxMainVelocityMs * 0.65, Math.Max(150.0, tW - 50.0), Math.Max(150.0, tH - 50.0), 3.0,
                        out maxBrWEst, out _, out _, out _);
                }

                // LAST STATION with ONLY ONE branch side (and no overhead diffusers) -> REAL 90° ELBOW, NOT a Take-Off!
                bool isLastSingleSideCorner = isLastSt && directNodes.Count == 0 && (hasPos ^ hasNeg);

                double segStartMm = curAlongMm;
                bool needsTrans = prevTrunk != null && (Math.Abs(tW - prevW) > 10.0 || Math.Abs(tH - prevH) > 10.0);
                if (needsTrans) segStartMm = curAlongMm + gapTransMm;

                double targetEndMm;
                if (isLastSingleSideCorner)
                {
                    // Stop trunk cleanly before corner by elbow setback so NewElbowFitting forms a crisp 90° Elbow!
                    double elbowSetbackMm = Math.Max(220.0, tW * 0.55);
                    targetEndMm = branchAxisAlongMm - elbowSetbackMm;
                    if (targetEndMm < segStartMm + 220.0)
                    {
                        branchAxisAlongMm = segStartMm + 240.0 + elbowSetbackMm;
                        targetEndMm = branchAxisAlongMm - elbowSetbackMm;
                    }
                }
                else
                {
                    // Straight trunk extends cleanly PAST branchAxisAlongMm by (halfBranchW + 260mm) BEFORE any Reducer starts!
                    double pastTakeoffPadMm = (maxBrWEst * 0.5) + 260.0;
                    double farAnchorMm = Math.Max(stAlongMm + 260.0, branchAxisAlongMm + pastTakeoffPadMm);
                    targetEndMm = Math.Max(segStartMm + 420.0, farAnchorMm);
                }

                XYZ p1 = runAlongX
                    ? new XYZ(RevitUnitHelper.MmToFeet(segStartMm), RevitUnitHelper.MmToFeet(trunkFixedMm), unitZFt)
                    : new XYZ(RevitUnitHelper.MmToFeet(trunkFixedMm), RevitUnitHelper.MmToFeet(segStartMm), unitZFt);
                XYZ p2 = runAlongX
                    ? new XYZ(RevitUnitHelper.MmToFeet(targetEndMm), RevitUnitHelper.MmToFeet(trunkFixedMm), unitZFt)
                    : new XYZ(RevitUnitHelper.MmToFeet(trunkFixedMm), RevitUnitHelper.MmToFeet(targetEndMm), unitZFt);

                Duct trunkSeg = CreateRectDuctSafe(doc, supSysId, ductTypeId, lvl.Id, p1, p2, tW, tH, runTag, $"DS Trunk {tW:0}x{tH:0}");
                if (trunkSeg != null)
                {
                    report.DuctsCreated++;
                    doc.Regenerate();

                    if (s == 0 && fcuSupConn != null)
                    {
                        MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, trunkSeg, fcuSupConn);
                    }
                    else if (prevTrunk != null)
                    {
                        XYZ midT = (p1 + (runAlongX
                            ? new XYZ(RevitUnitHelper.MmToFeet(curAlongMm), RevitUnitHelper.MmToFeet(trunkFixedMm), unitZFt)
                            : new XYZ(RevitUnitHelper.MmToFeet(trunkFixedMm), RevitUnitHelper.MmToFeet(curAlongMm), unitZFt))) * 0.5;
                        if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevTrunk, trunkSeg, midT))
                            report.TransitionsCreated++;
                    }

                    // A) Overhead diffusers directly under trunk -> short 40-55cm Flex drop from trunk bottom
                    foreach (var dn in directNodes)
                    {
                        ConnectSingleTerminalShort(doc, lvl, ductTypeId, supSysId, flexType, trunkSeg, dn, tW, tH, unitZFt,
                            useFlex, takeOffFromBottom: true, maxFlexMm, runTag, report);
                    }

                    // B) Side branches (> 650mm from trunk) -> 90° Rigid Sub-Branch (45° Upstream Beveled Take-Off OR 90° Elbow on last single corner + Inline VCD + Reducers + Short Flex!)
                    foreach (var sidePack in new[]
                    {
                        (SignLat: 1.0, Nodes: posSideNodes.OrderBy(n0 => runAlongX ? n0.PtMm.Y : n0.PtMm.X).ToList()),
                        (SignLat: -1.0, Nodes: negSideNodes.OrderByDescending(n0 => runAlongX ? n0.PtMm.Y : n0.PtMm.X).ToList())
                    })
                    {
                        if (sidePack.Nodes.Count == 0) continue;
                        BuildRigidSubBranchOverDiffusers(
                            doc, lvl, ductTypeId, supSysId, flexType,
                            trunkSeg, branchAxisAlongMm, trunkFixedMm, tW, tH, unitZFt,
                            runAlongX, sidePack.SignLat, isLastSingleSideCorner, hasNativeBevel,
                            sidePack.Nodes, profile, opts, useFlex, isSlotMode, maxFlexMm, levelName, runTag, report);
                    }

                    prevTrunk = trunkSeg;
                    prevW = tW;
                    prevH = tH;
                    curAlongMm = targetEndMm;
                }

                remCfm = Math.Max(50.0, remCfm - stNodes.Sum(n0 => n0.Cfm));
            }
        }

        private static void BuildRigidSubBranchOverDiffusers(
            Document doc, Level lvl, ElementId ductTypeId, ElementId supSysId, FlexDuctType flexType,
            Duct parentTrunk, double branchAxisAlongMm, double trunkFixedMm, double parentWMm, double parentHMm, double ductZFt,
            bool trunkAlongX, double signLat, bool connectAsCornerElbow, bool hasNativeBevel,
            List<PlacedAirTerminalNode> sideNodes, FamilyMappingProfile profile,
            Hvac3DOptions opts, bool useFlex, bool isSlotMode, double maxFlexMm, string levelName, string runTag, Hvac3DReport report)
        {
            double remCfm = sideNodes.Sum(n0 => n0.Cfm);

            // On a corner 90° Elbow keep dimensions matched/smooth; on a Take-Off enforce SMACNA 2-inch (50 mm) smaller size!
            double maxBranchHFromParent = connectAsCornerElbow ? parentHMm : Math.Max(150.0, parentHMm - 50.0);
            double maxBranchWFromParent = connectAsCornerElbow
                ? parentWMm
                : (parentWMm >= 250.0 ? Math.Max(150.0, parentWMm - 50.0) : parentWMm);

            double startOffsetMm = connectAsCornerElbow
                ? (Math.Max(200.0, parentWMm) * 0.5 + 160.0)
                : (Math.Max(200.0, parentWMm) * 0.5 + 175.0); // Leaves exact 175mm flush seat for our 45° Beveled Shoe!

            double curLatMm = trunkFixedMm + signLat * startOffsetMm;
            double gapTransMm = 170.0;
            double endCushionMm = 260.0;
            double vcdHalfLenMm = 60.0;

            XYZ juncPt = trunkAlongX
                ? new XYZ(RevitUnitHelper.MmToFeet(branchAxisAlongMm), RevitUnitHelper.MmToFeet(trunkFixedMm), ductZFt)
                : new XYZ(RevitUnitHelper.MmToFeet(trunkFixedMm), RevitUnitHelper.MmToFeet(branchAxisAlongMm), ductZFt);

            Duct prevSub = null;
            double prevSW = 0.0, prevSH = 0.0;
            var segAttach = new List<(Duct Seg, PlacedAirTerminalNode Node, double W, double H)>();

            for (int i = 0; i < sideNodes.Count; i++)
            {
                var nd = sideNodes[i];
                bool isLast = (i == sideNodes.Count - 1);
                double ndLatMm = trunkAlongX ? nd.PtMm.Y : nd.PtMm.X;

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remCfm), opts.MaxMainVelocityMs * 0.65, maxBranchWFromParent, maxBranchHFromParent, 3.0,
                    out double sW, out double sH, out _, out _);
                sH = Math.Min(sH, maxBranchHFromParent);
                sW = Math.Min(sW, maxBranchWFromParent);

                if (prevSub != null)
                {
                    sH = Math.Min(sH, prevSH);
                    if (Math.Abs(sW - prevSW) < 10.0 && Math.Abs(sH - prevSH) < 10.0 && prevSW >= 200.0)
                        sW = prevSW - 50.0;
                }

                double targetLatEndMm = isLast ? (ndLatMm + signLat * endCushionMm) : (ndLatMm + signLat * 200.0);
                double segLatStartMm = curLatMm;
                if (prevSub != null && (Math.Abs(sW - prevSW) > 10.0 || Math.Abs(sH - prevSH) > 10.0) && signLat * (targetLatEndMm - curLatMm) > gapTransMm * 2.0)
                    segLatStartMm = curLatMm + signLat * gapTransMm;

                if (signLat * (targetLatEndMm - segLatStartMm) < 260.0)
                    targetLatEndMm = segLatStartMm + signLat * 300.0;

                Duct curSubSeg = null;

                // First segment: optionally insert Inline VCD right downstream of the 45° Take-Off / Corner Elbow!
                if (i == 0 && opts.PlaceVolumeControlDamper && signLat * (targetLatEndMm - segLatStartMm) > 640.0)
                {
                    double stubLenMm = 210.0;
                    double vcdCenterLatMm = segLatStartMm + signLat * (stubLenMm + vcdHalfLenMm);

                    XYZ sp1 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, segLatStartMm, ductZFt);
                    XYZ sp2 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, vcdCenterLatMm - signLat * vcdHalfLenMm, ductZFt);
                    XYZ bp1 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, vcdCenterLatMm + signLat * vcdHalfLenMm, ductZFt);
                    XYZ bp2 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, targetLatEndMm, ductZFt);

                    Duct stubSeg = CreateRectDuctSafe(doc, supSysId, ductTypeId, lvl.Id, sp1, sp2, sW, sH, runTag, $"Sub-Branch Stub {sW:0}x{sH:0}");
                    Duct bodySeg = CreateRectDuctSafe(doc, supSysId, ductTypeId, lvl.Id, bp1, bp2, sW, sH, runTag, $"Rigid Sub-Branch {sW:0}x{sH:0}");
                    doc.Regenerate();

                    if (stubSeg != null)
                    {
                        report.DuctsCreated++;
                        ConnectBranchEntryToSubMain(doc, lvl, parentTrunk, stubSeg, juncPt, sW, sH, hasNativeBevel, runTag, connectAsCornerElbow, report);
                    }

                    XYZ vcdPt = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, vcdCenterLatMm, ductZFt);
                    double vcdRot = trunkAlongX ? (signLat > 0 ? Math.PI * 0.5 : -Math.PI * 0.5) : (signLat > 0 ? 0.0 : Math.PI);
                    Element vcdEl = BuiltInStandardFamilyEngine.PlaceExactSizedInlineVcd(
                        doc, profile.VolumeDamperVcdFamily, vcdPt, lvl, vcdRot, sW, sH,
                        $"VCD-{levelName}-{report.VcdPlaced + 1:00}",
                        $"Inline Volume Control Damper | {sW:0}x{sH:0}", runTag);
                    if (vcdEl != null) report.VcdPlaced++;

                    if (bodySeg != null)
                    {
                        report.DuctsCreated++;
                        doc.Regenerate();
                        if (stubSeg != null)
                        {
                            if (!MepNetworkConnectivityHelper.ConnectInlineAccessoryBetweenDucts(doc, vcdEl, stubSeg, bodySeg))
                                MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, stubSeg, bodySeg, vcdPt);
                        }
                        curSubSeg = bodySeg;
                    }
                    else
                    {
                        curSubSeg = stubSeg;
                    }
                }
                else
                {
                    XYZ p1 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, segLatStartMm, ductZFt);
                    XYZ p2 = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, targetLatEndMm, ductZFt);

                    curSubSeg = CreateRectDuctSafe(doc, supSysId, ductTypeId, lvl.Id, p1, p2, sW, sH, runTag, $"Rigid Sub-Branch {sW:0}x{sH:0}");
                    if (curSubSeg != null)
                    {
                        report.DuctsCreated++;
                        doc.Regenerate();

                        if (i == 0)
                        {
                            ConnectBranchEntryToSubMain(doc, lvl, parentTrunk, curSubSeg, juncPt, sW, sH, hasNativeBevel, runTag, connectAsCornerElbow, report);
                        }
                        else if (prevSub != null)
                        {
                            XYZ midT = MakeAxisPoint(trunkAlongX, branchAxisAlongMm, (curLatMm + segLatStartMm) * 0.5, ductZFt);
                            if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevSub, curSubSeg, midT))
                                report.TransitionsCreated++;
                        }
                    }
                }

                if (curSubSeg != null)
                {
                    segAttach.Add((curSubSeg, nd, sW, sH));
                    prevSub = curSubSeg;
                    prevSW = sW;
                    prevSH = sH;
                    curLatMm = targetLatEndMm;
                }

                remCfm = Math.Max(50.0, remCfm - nd.Cfm);
            }

            doc.Regenerate();
            foreach (var att in segAttach)
            {
                ConnectSingleTerminalShort(doc, lvl, ductTypeId, supSysId, flexType, att.Seg, att.Node, att.W, att.H, ductZFt,
                    useFlex, takeOffFromBottom: true, maxFlexMm, runTag, report);
            }
        }

        private static XYZ MakeAxisPoint(bool trunkAlongX, double alongMm, double latMm, double zFt)
        {
            return trunkAlongX
                ? new XYZ(RevitUnitHelper.MmToFeet(alongMm), RevitUnitHelper.MmToFeet(latMm), zFt)
                : new XYZ(RevitUnitHelper.MmToFeet(latMm), RevitUnitHelper.MmToFeet(alongMm), zFt);
        }

        private static void ConnectSingleTerminalShort(
            Document doc, Level lvl, ElementId ductTypeId, ElementId supSysId, FlexDuctType flexType,
            Duct hostDuct, PlacedAirTerminalNode term, double ductW, double ductH, double ductZFt,
            bool useFlex, bool takeOffFromBottom, double maxFlexMm, string runTag, Hvac3DReport report)
        {
            if (hostDuct == null || term == null) return;
            if (useFlex && flexType != null)
            {
                double flexDia = MepNetworkConnectivityHelper.ComputeRecommendedFlexDiameterMm(term.Cfm, Math.Min(ductW, ductH));
                FlexDuct fd = MepNetworkConnectivityHelper.ConnectBranchToTerminalWithFlexDuct(
                    doc, supSysId, flexType.Id, lvl.Id,
                    hostDuct, term.Element, term.TopConnectXyz, flexDia, runTag,
                    takeOffFromBottom: takeOffFromBottom, maxFlexLengthMm: maxFlexMm);
                if (fd != null)
                {
                    report.FlexDuctsCreated++;
                    report.TerminalsConnected++;
                }
            }
            else
            {
                XYZ dropTop = new XYZ(term.TopConnectXyz.X, term.TopConnectXyz.Y, ductZFt - RevitUnitHelper.MmToFeet(ductH * 0.5 + 40.0));
                XYZ dropBot = term.TopConnectXyz;
                if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(80.0))
                {
                    Duct dropD = CreateRectDuctSafe(doc, supSysId, ductTypeId, lvl.Id, dropTop, dropBot, Math.Min(ductW, 250.0), Math.Min(ductH, 250.0), runTag, "Rigid Drop");
                    if (dropD != null)
                    {
                        report.DuctsCreated++;
                        doc.Regenerate();
                        if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, hostDuct, dropD, new XYZ(dropTop.X, dropTop.Y, ductZFt)))
                            report.TeesOrTakeoffsCreated++;
                        if (term.DuctConnector != null && MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, dropD, term.DuctConnector))
                            report.TerminalsConnected++;
                    }
                }
            }
        }

        internal static UniformGridLayout ComputeRoomOrCorridorSupplyGrid(
            MepRoomModel rm, int targetCount, List<MepPolygon2D> obstacles)
        {
            if (rm == null || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid)
                return new UniformGridLayout();

            rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
            double w = Math.Max(200.0, x2 - x1);
            double h = Math.Max(200.0, y2 - y1);
            double minDim = Math.Min(w, h);
            double aspect = Math.Max(w, h) / minDim;

            // إذا كان الفراغ طرقة (بالاسم أو مستطيل ممتد بعرض <= 3.8م) -> توزيع الجريلات في سنتر الطرقة بدقة 100%!
            bool isCorridorShape = rm.Activity == RoomActivityKind.Corridor || (aspect >= 2.3 && minDim <= 3800.0);
            if (isCorridorShape)
                return EngineeringCodeCore.ComputeCorridorCenterlinePoints(rm.OuterBoundary, targetCount, 4.2, obstacles, 300.0);

            double maxSpM = Math.Max(2.3, Math.Min(4.6, Math.Sqrt(rm.AreaM2 / Math.Max(1, targetCount))));
            return EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, maxSpM, maxSpM, obstacles, 300.0);
        }

        internal static void BuildDuctedSplitReturnDuctForRoom(
            Document doc, Level lvl, ElementId ductTypeId, ElementId retSysId, FlexDuctType flexType,
            Element fcuEl, double unitXMm, double unitYMm, double unitZFt, bool runAlongX,
            List<PlacedAirTerminalNode> retNodes, Hvac3DOptions opts, string runTag, Hvac3DReport report,
            MepPolygon2D roomBoundary = null)
        {
            if (retNodes == null || retNodes.Count == 0) return;

            double totalCfm = retNodes.Sum(n0 => n0.Cfm);
            EngineeringCodeCore.SizeRectangularDuct(
                Math.Max(100.0, totalCfm), opts.MaxMainVelocityMs * 0.65, 550.0, 220.0, 3.0,
                out double rW, out double rH, out _, out _);

            double rearStartMm = (runAlongX ? unitXMm : unitYMm) - 480.0;
            double axisFixedMm = runAlongX ? unitYMm : unitXMm;
            double desiredLenMm = 480.0;

            // Clamp rear plenum strictly inside the room boundary so it NEVER pokes through the exterior wall!
            if (roomBoundary != null && roomBoundary.IsValid)
            {
                roomBoundary.GetBounds(out double rx1, out double ry1, out double rx2, out double ry2);
                double wallMin = (runAlongX ? rx1 : ry1) + 220.0;
                double avail = rearStartMm - wallMin;
                desiredLenMm = Math.Max(220.0, Math.Min(desiredLenMm, avail));
            }
            double rearEndMm = rearStartMm - desiredLenMm;

            XYZ p1 = runAlongX
                ? new XYZ(RevitUnitHelper.MmToFeet(rearStartMm), RevitUnitHelper.MmToFeet(axisFixedMm), unitZFt)
                : new XYZ(RevitUnitHelper.MmToFeet(axisFixedMm), RevitUnitHelper.MmToFeet(rearStartMm), unitZFt);
            XYZ p2 = runAlongX
                ? new XYZ(RevitUnitHelper.MmToFeet(rearEndMm), RevitUnitHelper.MmToFeet(axisFixedMm), unitZFt)
                : new XYZ(RevitUnitHelper.MmToFeet(axisFixedMm), RevitUnitHelper.MmToFeet(rearEndMm), unitZFt);

            Duct retPlenum = CreateRectDuctSafe(doc, retSysId, ductTypeId, lvl.Id, p1, p2, rW, rH, runTag, $"DS Return Plenum {rW:0}x{rH:0}");
            if (retPlenum == null) return;
            report.DuctsCreated++;
            doc.Regenerate();

            Connector fcuRetConn = MepNetworkConnectivityHelper.GetElementMepConnectors(fcuEl, Domain.DomainHvac)
                .FirstOrDefault(c0 => c0.DuctSystemType == DuctSystemType.ReturnAir);
            if (fcuRetConn != null)
                MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, retPlenum, fcuRetConn);

            // If multiple return grilles span laterally across the room, extend a clean orthogonal return header along the perpendicular axis!
            Duct hostForFlex = retPlenum;
            if (retNodes.Count >= 2)
            {
                double minLat = retNodes.Min(n0 => runAlongX ? n0.PtMm.Y : n0.PtMm.X);
                double maxLat = retNodes.Max(n0 => runAlongX ? n0.PtMm.Y : n0.PtMm.X);
                minLat = Math.Min(minLat, axisFixedMm);
                maxLat = Math.Max(maxLat, axisFixedMm);
                if (maxLat - minLat > 900.0)
                {
                    double hdrAlongMm = (rearStartMm + rearEndMm) * 0.5;
                    XYZ h1 = runAlongX
                        ? new XYZ(RevitUnitHelper.MmToFeet(hdrAlongMm), RevitUnitHelper.MmToFeet(minLat - 180.0), unitZFt)
                        : new XYZ(RevitUnitHelper.MmToFeet(minLat - 180.0), RevitUnitHelper.MmToFeet(hdrAlongMm), unitZFt);
                    XYZ h2 = runAlongX
                        ? new XYZ(RevitUnitHelper.MmToFeet(hdrAlongMm), RevitUnitHelper.MmToFeet(maxLat + 180.0), unitZFt)
                        : new XYZ(RevitUnitHelper.MmToFeet(maxLat + 180.0), RevitUnitHelper.MmToFeet(hdrAlongMm), unitZFt);
                    Duct retHdr = CreateRectDuctSafe(doc, retSysId, ductTypeId, lvl.Id, h1, h2, Math.Max(200.0, rW - 50.0), Math.Max(150.0, rH - 50.0), runTag, "DS Return Header");
                    if (retHdr != null)
                    {
                        report.DuctsCreated++;
                        doc.Regenerate();
                        MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, retPlenum, retHdr, p2);
                        hostForFlex = retHdr;
                    }
                }
            }

            if (flexType != null)
            {
                double maxFlexMm = Math.Max(800.0, Math.Min(1800.0, opts.MaxFlexLengthM * 1000.0));
                foreach (var rn in retNodes)
                {
                    double dia = MepNetworkConnectivityHelper.ComputeRecommendedFlexDiameterMm(rn.Cfm, Math.Min(rW, rH));
                    FlexDuct fd = MepNetworkConnectivityHelper.ConnectBranchToTerminalWithFlexDuct(
                        doc, retSysId, flexType.Id, lvl.Id, hostForFlex, rn.Element, rn.TopConnectXyz, dia, runTag,
                        takeOffFromBottom: true, maxFlexLengthMm: maxFlexMm);
                    if (fd != null)
                    {
                        report.FlexDuctsCreated++;
                        report.TerminalsConnected++;
                    }
                }
            }
        }

        internal static void ConnectDuctedSplitRearToLowReturnGrille(
            Document doc, Level lvl, ElementId ductTypeId, ElementId retSysId,
            Element fcuEl, double unitXMm, double unitYMm, double unitZFt, bool runAlongX,
            MepPt2D wallPtMm, MepPt2D inwardDir, double lowZMm, double roomCfm, Element lrgEl,
            string runTag, Hvac3DReport report)
        {
            EngineeringCodeCore.SizeRectangularDuct(Math.Max(100.0, roomCfm), 4.0, 450.0, 220.0, 3.0, out double rW, out double rH, out _, out _);

            double rearX = runAlongX ? (unitXMm - 480.0) : unitXMm;
            double rearY = runAlongX ? unitYMm : (unitYMm - 480.0);
            double dropX = wallPtMm.X + inwardDir.X * 160.0;
            double dropY = wallPtMm.Y + inwardDir.Y * 160.0;

            XYZ pStart = new XYZ(RevitUnitHelper.MmToFeet(rearX), RevitUnitHelper.MmToFeet(rearY), unitZFt);
            XYZ pCorner = new XYZ(RevitUnitHelper.MmToFeet(dropX), RevitUnitHelper.MmToFeet(rearY), unitZFt);
            XYZ pTopDrop = new XYZ(RevitUnitHelper.MmToFeet(dropX), RevitUnitHelper.MmToFeet(dropY), unitZFt);
            XYZ pBotDrop = new XYZ(RevitUnitHelper.MmToFeet(dropX), RevitUnitHelper.MmToFeet(dropY), RevitUnitHelper.MmToFeet(lowZMm));

            Duct d1 = CreateRectDuctSafe(doc, retSysId, ductTypeId, lvl.Id, pStart, pCorner, rW, rH, runTag, "DS Low-Ret Run X");
            Duct d2 = CreateRectDuctSafe(doc, retSysId, ductTypeId, lvl.Id, pCorner, pTopDrop, rW, rH, runTag, "DS Low-Ret Run Y");
            Duct dVert = CreateRectDuctSafe(doc, retSysId, ductTypeId, lvl.Id, pTopDrop, pBotDrop, rW, rH, runTag, "DS Low-Ret Vertical Drop");
            if (d1 != null) report.DuctsCreated++;
            if (d2 != null) report.DuctsCreated++;
            if (dVert != null) report.DuctsCreated++;

            doc.Regenerate();

            Connector fcuRetConn = MepNetworkConnectivityHelper.GetElementMepConnectors(fcuEl, Domain.DomainHvac)
                .FirstOrDefault(c0 => c0.DuctSystemType == DuctSystemType.ReturnAir);
            Duct firstHorz = d1 ?? d2;
            if (firstHorz != null && fcuRetConn != null)
                MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, firstHorz, fcuRetConn);

            if (d1 != null && d2 != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, d1, d2, pCorner))
                report.ElbowsCreated++;

            Duct lastHorz = d2 ?? d1;
            if (lastHorz != null && dVert != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, lastHorz, dVert, pTopDrop))
                report.ElbowsCreated++;

            Connector lrgConn = MepNetworkConnectivityHelper.GetPrimaryConnector(lrgEl, Domain.DomainHvac);
            if (dVert != null && lrgConn != null && MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, dVert, lrgConn))
                report.TerminalsConnected++;
        }

        private static void ResolveLinearSlotDimensions(
            double diffuserCfm, LinearSlotSizeOption sizeOpt, out int lenMm, out int slotCount)
        {
            switch (sizeOpt)
            {
                case LinearSlotSizeOption.Slot1200mm: lenMm = 1200; slotCount = 2; return;
                case LinearSlotSizeOption.Slot1500mm: lenMm = 1500; slotCount = 2; return;
                case LinearSlotSizeOption.Slot1800mm: lenMm = 1800; slotCount = 3; return;
                case LinearSlotSizeOption.Slot2400mm: lenMm = 2400; slotCount = 3; return;
                default: // AutoByCfm: clean multi-size selection based on diffuser CFM
                    if (diffuserCfm <= 350.0) { lenMm = 1200; slotCount = 2; }
                    else if (diffuserCfm <= 500.0) { lenMm = 1500; slotCount = 2; }
                    else if (diffuserCfm <= 700.0) { lenMm = 1800; slotCount = 3; }
                    else { lenMm = 2400; slotCount = 3; }
                    return;
            }
        }

        /// <summary>
        /// Places either a multi-size Linear Slot Diffuser (+ Side Plenum Box) OR a 600x600 Square Diffuser
        /// for Supply OR Return — guaranteeing Return ALWAYS matches Supply diffuser type automatically!
        /// </summary>
        internal static Element PlaceMatchedSupplyOrReturnTerminal(
            Document doc, ViewPlan floorView, Level lvl, XYZ ptFt, double dominantAngleRad,
            bool isReturn, double cfmEach, string mark, string comments, string runTag,
            FamilyMappingProfile profile, Hvac3DOptions opts)
        {
            if (opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum)
            {
                ResolveLinearSlotDimensions(cfmEach, opts.SlotSizeOption, out int lenMm, out int slots);
                string mappedOverride = isReturn ? "" : profile.LinearSlotDiffuserFamily;
                return BuiltInStandardFamilyEngine.PlaceMultiSizeLinearSlotDiffuser(
                    doc, floorView, mappedOverride, ptFt, lvl, dominantAngleRad,
                    lenMm, slots, isReturn, mark, comments, runTag, cfmEach);
            }

            StandardMepFamilyKind sqKind = isReturn ? StandardMepFamilyKind.ReturnGrille : StandardMepFamilyKind.SupplyDiffuser;
            string sqMapped = isReturn ? profile.ReturnGrilleFamily : profile.SupplyDiffuserFamily;
            return BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                doc, floorView, sqKind, sqMapped, ptFt, lvl, 0.0, mark, comments, runTag, flowCfm: cfmEach);
        }

        private static Dictionary<long, MepRoomModel> BuildRoomOverrideLookup(IList<MepRoomModel> edited)
        {
            var dict = new Dictionary<long, MepRoomModel>();
            if (edited == null) return dict;
            foreach (var r in edited) dict[r.SourceElementId] = r;
            return dict;
        }

        private static void ApplyRoomOverrides(MepRoomModel rm, Dictionary<long, MepRoomModel> overrides)
        {
            if (rm == null || overrides == null) return;
            if (overrides.TryGetValue(rm.SourceElementId, out MepRoomModel ov))
            {
                rm.Activity = ov.Activity;
                rm.SuggestedAch = ov.SuggestedAch;
                rm.SuggestedTr = ov.SuggestedTr;
                rm.UseTrSizing = ov.UseTrSizing;
                if (ov.UserEditedUnitCount) rm.DuctedSplitUnitCount = ov.DuctedSplitUnitCount;
            }
        }

        private static double ComputeRoomDesignCfm(MepRoomModel rm, Hvac3DOptions opts, out double outTr)
        {
            double cfmPerTon = Math.Max(300.0, opts.CfmPerTon);
            if (opts.LoadSizingMode == HvacLoadSizingMode.AutoTrByOccupancyPlus25Pct)
            {
                outTr = EngineeringCodeCore.ComputeSuggestedCoolingTr(rm.Activity, rm.AreaM2, opts.CoolingSafetyPercent);
                return outTr * cfmPerTon;
            }
            if (opts.LoadSizingMode == HvacLoadSizingMode.ManualTrFromTable)
            {
                outTr = Math.Max(0.0, rm.SuggestedTr);
                return outTr * cfmPerTon;
            }
            // Manual ACH mode
            double achCfm = (rm.AreaM2 * (rm.CeilingHeightMm / 1000.0) * Math.Max(0.0, rm.SuggestedAch) / 3600.0) * 2118.88;
            outTr = achCfm / cfmPerTon;
            return achCfm;
        }

        /// <summary>
        /// Places Ducted Split return grilles cleanly inside each FCU's own zone (near the FCU return side,
        /// strictly inside the room polygon, clear of columns & >= 950mm away from all supply diffusers!).
        /// </summary>
        private static List<MepPt2D> ComputeDuctedSplitZoneReturnPoints(
            MepRoomModel rm,
            double unitXMm,
            double unitYMm,
            bool unitAlongX,
            List<PlacedAirTerminalNode> zoneSupNodes,
            List<MepPt2D> allRoomSupplyPts,
            List<MepPt2D> alreadyUsedReturnPts,
            int retCount,
            List<MepPolygon2D> obstacles)
        {
            var result = new List<MepPt2D>();
            if (rm == null || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid || retCount <= 0) return result;

            double zMinX = zoneSupNodes != null && zoneSupNodes.Count > 0 ? zoneSupNodes.Min(n0 => n0.PtMm.X) : unitXMm;
            double zMaxX = zoneSupNodes != null && zoneSupNodes.Count > 0 ? zoneSupNodes.Max(n0 => n0.PtMm.X) : unitXMm;
            double zMinY = zoneSupNodes != null && zoneSupNodes.Count > 0 ? zoneSupNodes.Min(n0 => n0.PtMm.Y) : unitYMm;
            double zMaxY = zoneSupNodes != null && zoneSupNodes.Count > 0 ? zoneSupNodes.Max(n0 => n0.PtMm.Y) : unitYMm;

            // Anchor return grilles near the FCU's return plenum side (650mm behind/beside FCU, strictly inside room)
            double baseAlong = (unitAlongX ? unitXMm : unitYMm) - 650.0;
            double latMin = unitAlongX ? Math.Min(zMinY, unitYMm - 700.0) : Math.Min(zMinX, unitXMm - 700.0);
            double latMax = unitAlongX ? Math.Max(zMaxY, unitYMm + 700.0) : Math.Max(zMaxX, unitXMm + 700.0);
            double latSpan = Math.Max(1200.0, latMax - latMin);

            for (int i = 0; i < retCount; i++)
            {
                double frac = (i + 0.5) / retCount;
                double latPos = latMin + latSpan * frac;
                MepPt2D desired = unitAlongX ? new MepPt2D(baseAlong, latPos) : new MepPt2D(latPos, baseAlong);

                MepPt2D safe = EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, desired, 520.0);

                // Ensure >= 950mm separation from supply diffusers & >= 850mm from existing return grilles
                if (IsTooCloseToPoints(safe, allRoomSupplyPts, 950.0) || IsTooCloseToPoints(safe, alreadyUsedReturnPts, 850.0) || IsTooCloseToPoints(safe, result, 850.0))
                {
                    // Try clean orthogonal offsets around FCU return area (front-side / opposite-side / shifted along)
                    double[] dAlong = { 0.0, 950.0, 1450.0, -450.0, 1950.0 };
                    double[] dLat = { 0.0, 950.0, -950.0, 1500.0, -1500.0 };
                    bool foundClean = false;
                    foreach (double da in dAlong)
                    {
                        foreach (double dl in dLat)
                        {
                            MepPt2D test = unitAlongX
                                ? new MepPt2D(safe.X + da, safe.Y + dl)
                                : new MepPt2D(safe.X + dl, safe.Y + da);
                            if (!rm.OuterBoundary.ContainsPoint(test) || rm.OuterBoundary.DistanceToEdgesMm(test) < 420.0) continue;
                            if (IsTooCloseToPoints(test, allRoomSupplyPts, 950.0)) continue;
                            if (IsTooCloseToPoints(test, alreadyUsedReturnPts, 850.0)) continue;
                            if (IsTooCloseToPoints(test, result, 850.0)) continue;
                            safe = test;
                            foundClean = true;
                            break;
                        }
                        if (foundClean) break;
                    }
                }

                result.Add(safe);
            }
            return result;
        }

        /// <summary>
        /// Engineered Ceiling Return Grille Placement (Central AHU & Free Ceiling Return — v3.4.0):
        /// • Corridors: strictly on the exact corridor centerline, neatly staggered midway between supply diffusers!
        /// • Regular & Chamfered Rooms: clean uniform 2D grid staggered halfway between supply diffuser rows/columns,
        ///   strictly inside room polygon (>= 450mm from walls), clear of columns & >= 950mm from every supply diffuser!
        /// </summary>
        internal static List<MepPt2D> ComputeStaggeredCeilingReturnPoints(
            MepRoomModel rm, List<MepPt2D> supplyPts, int retCount, List<MepPolygon2D> obstacles = null)
        {
            var pts = new List<MepPt2D>();
            if (rm == null || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid || retCount <= 0) return pts;

            rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
            double w = Math.Max(200.0, x2 - x1);
            double h = Math.Max(200.0, y2 - y1);
            double minDim = Math.Min(w, h);
            double aspect = Math.Max(w, h) / minDim;

            bool isCorridor = rm.Activity == RoomActivityKind.Corridor || (aspect >= 2.3 && minDim <= 3800.0);

            if (isCorridor)
            {
                // Corridor: place return grilles strictly on the corridor centerline, midway between supply diffusers!
                if (supplyPts != null && supplyPts.Count >= 2)
                {
                    var orderedSup = (w >= h ? supplyPts.OrderBy(p0 => p0.X) : supplyPts.OrderBy(p0 => p0.Y)).ToList();
                    var midCands = new List<MepPt2D>();
                    for (int i = 0; i < orderedSup.Count - 1; i++)
                    {
                        var mid = new MepPt2D((orderedSup[i].X + orderedSup[i + 1].X) * 0.5, (orderedSup[i].Y + orderedSup[i + 1].Y) * 0.5);
                        if (rm.OuterBoundary.ContainsPoint(mid) && !IsTooCloseToPoints(mid, supplyPts, 750.0))
                            midCands.Add(mid);
                    }
                    if (midCands.Count > 0)
                    {
                        int step = Math.Max(1, midCands.Count / Math.Max(1, retCount));
                        for (int i = 0; i < midCands.Count && pts.Count < retCount; i += step)
                            pts.Add(midCands[i]);
                        if (pts.Count > 0) return pts;
                    }
                }

                var corGrid = EngineeringCodeCore.ComputeCorridorCenterlinePoints(rm.OuterBoundary, retCount, 5.2, obstacles, 300.0);
                foreach (var cp in corGrid.Points)
                {
                    MepPt2D shifted = cp;
                    if (IsTooCloseToPoints(shifted, supplyPts, 850.0))
                    {
                        MepPt2D alt1 = w >= h ? new MepPt2D(cp.X + 1100.0, cp.Y) : new MepPt2D(cp.X, cp.Y + 1100.0);
                        MepPt2D alt2 = w >= h ? new MepPt2D(cp.X - 1100.0, cp.Y) : new MepPt2D(cp.X, cp.Y - 1100.0);
                        if (rm.OuterBoundary.ContainsPoint(alt1) && !IsTooCloseToPoints(alt1, supplyPts, 850.0)) shifted = alt1;
                        else if (rm.OuterBoundary.ContainsPoint(alt2) && !IsTooCloseToPoints(alt2, supplyPts, 850.0)) shifted = alt2;
                    }
                    pts.Add(shifted);
                }
                return pts;
            }

            // Regular / Large / Chamfered Room: clean uniform 2D return grid aligned with architecture & staggered from supply!
            double spM = Math.Max(2.8, Math.Min(5.8, Math.Sqrt(rm.AreaM2 / Math.Max(1, retCount))));
            var retGrid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, obstacles, 300.0);

            double halfShiftXMm = Math.Max(950.0, Math.Min(1600.0, (retGrid.ActualSxM * 1000.0) * 0.35));
            double halfShiftYMm = Math.Max(950.0, Math.Min(1600.0, (retGrid.ActualSyM * 1000.0) * 0.35));

            foreach (var rawPt in retGrid.Points)
            {
                MepPt2D finalPt = rawPt;
                if (IsTooCloseToPoints(finalPt, supplyPts, 950.0) || IsTooCloseToPoints(finalPt, pts, 900.0))
                {
                    MepPt2D[] offsets =
                    {
                        new MepPt2D(rawPt.X, rawPt.Y + halfShiftYMm),
                        new MepPt2D(rawPt.X, rawPt.Y - halfShiftYMm),
                        new MepPt2D(rawPt.X + halfShiftXMm, rawPt.Y),
                        new MepPt2D(rawPt.X - halfShiftXMm, rawPt.Y),
                        new MepPt2D(rawPt.X + halfShiftXMm * 0.7, rawPt.Y + halfShiftYMm * 0.7),
                        new MepPt2D(rawPt.X - halfShiftXMm * 0.7, rawPt.Y - halfShiftYMm * 0.7)
                    };
                    foreach (var cand in offsets)
                    {
                        if (!rm.OuterBoundary.ContainsPoint(cand) || rm.OuterBoundary.DistanceToEdgesMm(cand) < 420.0) continue;
                        if (IsTooCloseToPoints(cand, supplyPts, 950.0) || IsTooCloseToPoints(cand, pts, 900.0)) continue;
                        finalPt = cand;
                        break;
                    }
                }
                pts.Add(finalPt);
            }

            if (pts.Count == 0)
                pts.Add(EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, rm.OuterBoundary.GetCentroid(), 450.0));

            return pts;
        }

        private static bool IsTooCloseToPoints(MepPt2D pt, List<MepPt2D> others, double minDistMm)
        {
            if (others == null || others.Count == 0) return false;
            return others.Any(o => o.DistanceTo(pt) < minDistMm);
        }

        internal static bool TryPickLowReturnWallPoint(
            MepRoomModel rm, List<MepWallModel> levelWalls, List<MepDoorModel> levelDoors,
            out MepPt2D wallPtMm, out MepPt2D inwardDir, out double rotRad)
        {
            wallPtMm = new MepPt2D(0, 0);
            inwardDir = new MepPt2D(1, 0);
            rotRad = 0.0;
            if (rm == null || rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) return false;

            var ctr = rm.OuterBoundary.GetCentroid();
            var polyPts = rm.OuterBoundary.Points;

            double bestLen = -1.0;
            for (int i = 0; i < polyPts.Count; i++)
            {
                var a = polyPts[i];
                var b = polyPts[(i + 1) % polyPts.Count];
                double len = a.DistanceTo(b);
                if (len < 1200.0) continue;

                var mid = new MepPt2D((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                bool nearDoor = levelDoors != null && levelDoors.Any(d0 => d0.LocationMm.To2D().DistanceTo(mid) < 1100.0);
                if (nearDoor) continue;

                if (len > bestLen)
                {
                    bestLen = len;
                    double dx = (b.X - a.X) / len, dy = (b.Y - a.Y) / len;
                    var n1 = new MepPt2D(-dy, dx);
                    var n2 = new MepPt2D(dy, -dx);
                    var test1 = new MepPt2D(mid.X + n1.X * 250.0, mid.Y + n1.Y * 250.0);
                    inwardDir = rm.OuterBoundary.ContainsPoint(test1) ? n1 : n2;
                    wallPtMm = new MepPt2D(mid.X + inwardDir.X * 60.0, mid.Y + inwardDir.Y * 60.0);
                    rotRad = Math.Atan2(inwardDir.Y, inwardDir.X);
                }
            }

            if (bestLen > 0.0) return true;

            wallPtMm = ctr;
            return true;
        }

        /// <summary>
        /// محرك الاسبليت الجداري العادي (Wall-Mounted Split AC — وحدة داخلية IDU + وحدة خارجية ODU):
        /// • يحسب الحمل الحراري بنفس طرق التكييف (TR تلقائي +25% أمان / TR يدوي / ACH)
        /// • يلتزم بحد أقصى صارم 3.0 TR لكل وحدة! إذا زاد حمل الغرفة عن 3 طن يوزعه تلقائياً على وحدتين أو أكثر!
        /// • يضع الوحدة الداخلية على أطول جدار خالٍ في الغرفة (ارتفاع 2.35 م) ويضع الوحدة الخارجية على أقرب واجهة خارجية للمبنى!
        /// </summary>
        public static Hvac3DReport BuildWallMountedSplitAcNetwork(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsFromGrid,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new Hvac3DReport
            {
                ModeLabel = "Wall-Mounted Split AC (IDU + ODU | Max 3.0 TR/Unit)",
                RunTag = runSession != null ? runSession.RunTag : "HV-AC"
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var roomOverrides = BuildRoomOverrideLookup(editedRoomsFromGrid);
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int wsFlIdx = 0;

            foreach (var fp in orderedFloors)
            {
                wsFlIdx++;
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;
                MepStatusStrip.ReportRange($"Wall Split AC: Floor {fp.LevelName} ({wsFlIdx}/{orderedFloors.Count})...", wsFlIdx - 1, orderedFloors.Count, 15, 90);

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                double floorZMm = fp.ElevationM * 1000.0;

                // حدود المبنى الخارجية لوضع الوحدات الخارجية (ODU) خارج الواجهة الأقرب لكل غرفة
                double bMinX = double.MaxValue, bMinY = double.MaxValue, bMaxX = double.MinValue, bMaxY = double.MinValue;
                foreach (var r0 in levelRooms)
                {
                    if (r0.OuterBoundary == null || !r0.OuterBoundary.IsValid) continue;
                    r0.OuterBoundary.GetBounds(out double rx1, out double ry1, out double rx2, out double ry2);
                    if (rx1 < bMinX) bMinX = rx1;
                    if (ry1 < bMinY) bMinY = ry1;
                    if (rx2 > bMaxX) bMaxX = rx2;
                    if (ry2 > bMaxY) bMaxY = ry2;
                }

                var placedOduPtsMm = new List<MepPt2D>();

                foreach (var rm in levelRooms)
                {
                    ApplyRoomOverrides(rm, roomOverrides);
                    if (rm.Activity == RoomActivityKind.StairEnclosure || rm.Activity == RoomActivityKind.Toilet || rm.Activity == RoomActivityKind.Parking)
                        continue;
                    if (rm.OuterBoundary == null || !rm.OuterBoundary.IsValid) continue;

                    double roomCfm = ComputeRoomDesignCfm(rm, opts, out double roomTr);
                    if (roomTr < 0.35 && roomCfm < 150.0) continue;

                    // قاعدة الحد الأقصى الصارم: 3.0 TR لكل وحدة اسبليت جداري! لو زاد عن 3 طن يركّب وحدتين أو أكثر تلقائياً!
                    EngineeringCodeCore.SplitWallAcLoad(Math.Max(1.0, roomTr), 3.0, out int unitCount, out double trPerUnit);
                    if (unitCount <= 0) continue;

                    report.RoomsServed++;
                    report.TotalCoolingTons += unitCount * trPerUnit;
                    report.TotalCfm += unitCount * trPerUnit * opts.CfmPerTon;

                    // اختيار أطول جدار خالٍ في الغرفة لتركيب الوحدات الداخلية عليه بانتظام (ارتفاع 2.35 م)
                    var polyPts = rm.OuterBoundary.Points;
                    MepPt2D bestA = polyPts[0], bestB = polyPts[1];
                    double bestLen = 0.0;
                    for (int i = 0; i < polyPts.Count; i++)
                    {
                        var a = polyPts[i]; var b = polyPts[(i + 1) % polyPts.Count];
                        double ln = a.DistanceTo(b);
                        var mid = new MepPt2D((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                        bool hasDoor = levelDoors.Any(d0 => d0.LocationMm.To2D().DistanceTo(mid) < 1200.0);
                        double effScore = hasDoor ? (ln * 0.45) : ln;
                        if (effScore > bestLen) { bestLen = effScore; bestA = a; bestB = b; }
                    }

                    double segLen = Math.Max(100.0, bestA.DistanceTo(bestB));
                    double dx = (bestB.X - bestA.X) / segLen, dy = (bestB.Y - bestA.Y) / segLen;
                    var n1 = new MepPt2D(-dy, dx);
                    var n2 = new MepPt2D(dy, -dx);
                    var segMid = new MepPt2D((bestA.X + bestB.X) * 0.5, (bestA.Y + bestB.Y) * 0.5);
                    var inward = rm.OuterBoundary.ContainsPoint(new MepPt2D(segMid.X + n1.X * 200.0, segMid.Y + n1.Y * 200.0)) ? n1 : n2;
                    double iduRot = Math.Atan2(dy, dx);
                    double iduZFt = RevitUnitHelper.MmToFeet(floorZMm + Math.Min(2350.0, rm.CeilingHeightMm - 380.0));
                    double oduZFt = RevitUnitHelper.MmToFeet(floorZMm + 200.0);

                    for (int u = 0; u < unitCount; u++)
                    {
                        double frac = (u + 0.5) / unitCount;
                        var iduPtMm = new MepPt2D(
                            bestA.X + frac * (bestB.X - bestA.X) + inward.X * 140.0,
                            bestA.Y + frac * (bestB.Y - bestA.Y) + inward.Y * 140.0);

                        XYZ iduXyz = new XYZ(RevitUnitHelper.MmToFeet(iduPtMm.X), RevitUnitHelper.MmToFeet(iduPtMm.Y), iduZFt);
                        int pairIdx = report.WallSplitIndoorUnitsPlaced + 1;

                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.WallSplitIndoorUnit, "",
                            iduXyz, lvl, iduRot, $"AC-IDU-{fp.LevelName}-{pairIdx:00}",
                            $"Wall Split IDU {trPerUnit:0.#} TR ({u + 1}/{unitCount}) | {rm.RoomName} | Total {roomTr:0.#} TR",
                            report.RunTag) != null)
                            report.WallSplitIndoorUnitsPlaced++;

                        // وضع الوحدة الخارجية (ODU) على أقرب واجهة خارجية للمبنى مع إزاحة 650 مم للخارج ومنع تداخلها مع أي ODU أخرى
                        MepPt2D oduPtMm = PickNearestExteriorOduPoint(iduPtMm, bMinX, bMinY, bMaxX, bMaxY, placedOduPtsMm, out double oduRot);
                        placedOduPtsMm.Add(oduPtMm);

                        XYZ oduXyz = new XYZ(RevitUnitHelper.MmToFeet(oduPtMm.X), RevitUnitHelper.MmToFeet(oduPtMm.Y), oduZFt);
                        if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.WallSplitOutdoorUnit, "",
                            oduXyz, lvl, oduRot, $"AC-ODU-{fp.LevelName}-{pairIdx:00}",
                            $"Wall Split ODU {trPerUnit:0.#} TR → AC-IDU-{fp.LevelName}-{pairIdx:00} ({rm.RoomName})",
                            report.RunTag) != null)
                            report.WallSplitOutdoorUnitsPlaced++;

                        // خط نحاس متعامد 90° على المسقط الـ 2D يربط الوحدة الداخلية بوحدتها الخارجية بوضوح
                        if (floorView != null)
                            DrawOrthogonalRefrigerantLink2D(doc, floorView, iduPtMm, oduPtMm, floorZMm);
                    }
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = 0.0;
            return report;
        }

        private static MepPt2D PickNearestExteriorOduPoint(
            MepPt2D iduMm, double minX, double minY, double maxX, double maxY, List<MepPt2D> existingOdus, out double rotRad)
        {
            double dLeft = Math.Abs(iduMm.X - minX);
            double dRight = Math.Abs(maxX - iduMm.X);
            double dBot = Math.Abs(iduMm.Y - minY);
            double dTop = Math.Abs(maxY - iduMm.Y);

            double minD = Math.Min(Math.Min(dLeft, dRight), Math.Min(dBot, dTop));
            MepPt2D cand;
            MepPt2D stepDir;

            if (Math.Abs(minD - dLeft) < 1.0)
            {
                cand = new MepPt2D(minX - 650.0, iduMm.Y);
                stepDir = new MepPt2D(0.0, 1100.0);
                rotRad = Math.PI * 0.5;
            }
            else if (Math.Abs(minD - dRight) < 1.0)
            {
                cand = new MepPt2D(maxX + 650.0, iduMm.Y);
                stepDir = new MepPt2D(0.0, 1100.0);
                rotRad = -Math.PI * 0.5;
            }
            else if (Math.Abs(minD - dBot) < 1.0)
            {
                cand = new MepPt2D(iduMm.X, minY - 650.0);
                stepDir = new MepPt2D(1100.0, 0.0);
                rotRad = 0.0;
            }
            else
            {
                cand = new MepPt2D(iduMm.X, maxY + 650.0);
                stepDir = new MepPt2D(1100.0, 0.0);
                rotRad = Math.PI;
            }

            for (int k = 0; k < 25; k++)
            {
                if (existingOdus.All(e0 => e0.DistanceTo(cand) >= 950.0)) break;
                cand = new MepPt2D(cand.X + stepDir.X, cand.Y + stepDir.Y);
            }
            return cand;
        }

        private static void DrawOrthogonalRefrigerantLink2D(Document doc, ViewPlan view, MepPt2D iduMm, MepPt2D oduMm, double zMm)
        {
            try
            {
                var ogs = new OverrideGraphicSettings();
                ogs.SetProjectionLineColor(new Color(0, 145, 210));
                ogs.SetProjectionLineWeight(3);

                double zFt = RevitUnitHelper.MmToFeet(zMm);
                var pts = OrthogonalRouterHelper.BuildManhattanPath2D(iduMm, oduMm, horizontalFirst: true, tolMm: 40.0);
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    if (pts[i].DistanceTo(pts[i + 1]) < 60.0) continue;
                    DetailCurve dc = doc.Create.NewDetailCurve(view, Line.CreateBound(
                        new XYZ(RevitUnitHelper.MmToFeet(pts[i].X), RevitUnitHelper.MmToFeet(pts[i].Y), zFt),
                        new XYZ(RevitUnitHelper.MmToFeet(pts[i + 1].X), RevitUnitHelper.MmToFeet(pts[i + 1].Y), zFt)));
                    if (dc != null) view.SetElementOverrides(dc.Id, ogs);
                }
            }
            catch { }
        }

        public static Hvac3DReport BuildSmokeExtract3DNetwork(
            Document doc,
            XYZ fanLocationFeet,
            IList<MepFloorPlanItem> selectedFloors,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new Hvac3DReport
            {
                ModeLabel = $"Smoke Extract 3D (VCD={(opts.PlaceVolumeControlDamper ? "ON" : "OFF")})",
                RunTag = runSession != null ? runSession.RunTag : "SM-DIRECT"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType sysType = ResolveMechSystemType(doc, profile.SmokeExtractSystemName, MEPSystemClassification.ExhaustAir, "smoke", "exhaust");
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

            if (ductType == null || sysType == null)
            {
                report.Notes.Add("No DuctType or Exhaust/Smoke MechanicalSystemType found in project.");
                return report;
            }

            EnsureHvacSystemTypeGraphics(doc, null, null, sysType);
            double worstFloorEspPa = 0.0;
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            int smFlIdx = 0;

            foreach (var fp in orderedFloors)
            {
                smFlIdx++;
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;
                MepStatusStrip.ReportRange($"Smoke Extract 3D: Floor {fp.LevelName} ({smFlIdx}/{orderedFloors.Count})...", smFlIdx - 1, orderedFloors.Count, 16, 90);

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);
                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                var smokeZones = levelRooms.Where(r0 =>
                    r0.Activity == RoomActivityKind.Parking ||
                    r0.Activity == RoomActivityKind.Corridor ||
                    r0.Activity == RoomActivityKind.Lobby ||
                    r0.Activity == RoomActivityKind.RetailOrHall ||
                    r0.AreaM2 >= 60.0).ToList();
                if (smokeZones.Count == 0) smokeZones = levelRooms;

                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId && w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();

                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = smokeZones.Count > 0 ? smokeZones.Average(r0 => r0.CeilingHeightMm) : 3200.0;
                double ductZMm = floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm;
                double ductZFt = RevitUnitHelper.MmToFeet(ductZMm);

                var smokeGrilles = new List<PlacedAirTerminalNode>();
                foreach (var rm in smokeZones)
                {
                    double smokeAch = rm.Activity == RoomActivityKind.Parking ? 10.0 : Math.Max(6.0, rm.SuggestedAch);
                    double zoneCfm = Math.Max(400.0, (rm.AreaM2 * (rm.CeilingHeightMm / 1000.0) * smokeAch / 3600.0) * 2118.88);
                    int gCount = Math.Max(1, (int)Math.Ceiling(zoneCfm / Math.Max(250.0, opts.TargetCfmPerSmokeGrille)));
                    double spM = Math.Max(4.0, Math.Min(9.0, Math.Sqrt(rm.AreaM2 / gCount)));

                    var grid = EngineeringCodeCore.ComputeUniformAlignedGrid(rm.OuterBoundary, spM, spM, levelCols, 350.0);
                    int actualCnt = Math.Max(1, grid.Points.Count);
                    double cfmEach = zoneCfm / actualCnt;
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                    report.RoomsServed++;
                    report.TotalCfm += zoneCfm;

                    foreach (var pt in grid.Points)
                    {
                        XYZ gPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element gEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, floorView, StandardMepFamilyKind.SmokeGrille, profile.SmokeGrilleFamily,
                            gPt, lvl, 0.0, $"SMG-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                            $"Smoke Extract | {rm.RoomName} | {smokeAch:0} ACH | {cfmEach:0} CFM",
                            report.RunTag, flowCfm: cfmEach);
                        if (gEl != null)
                        {
                            report.TerminalsPlaced++;
                            Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(gEl, Domain.DomainHvac);
                            smokeGrilles.Add(new PlacedAirTerminalNode
                            {
                                PtMm = pt,
                                CeilZMm = ceilZMm,
                                Cfm = cfmEach,
                                RoomTag = rm.RoomName,
                                Element = gEl,
                                DuctConnector = dConn,
                                TopConnectXyz = dConn != null ? dConn.Origin : (gPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                            });
                        }
                    }
                }

                if (smokeGrilles.Count > 0)
                {
                    XYZ fanPt = new XYZ(fanLocationFeet.X, fanLocationFeet.Y, ductZFt);
                    double floorCfm = smokeGrilles.Sum(g0 => g0.Cfm);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, floorView, StandardMepFamilyKind.SmokeFanSef, profile.SmokeFanSefFamily,
                        fanPt, lvl, 0.0, $"SEF-{fp.LevelName}-01",
                        $"Smoke Extract Fan | {floorCfm:0} CFM", report.RunTag) != null)
                        report.FansPlaced++;

                    // سحب الدخان يستخدم صاج صلب افتراضياً (أو حسب خيار المستخدم)
                    double floorEsp = BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, sysType.Id, flexType,
                        fanLocationFeet, ductZFt, smokeGrilles, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: true, fp.LevelName, report);
                    if (floorEsp > worstFloorEspPa) worstFloorEspPa = floorEsp;
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = worstFloorEspPa;
            return report;
        }

        internal static double BuildConnectedThreeLevelDuctTree(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            DuctType ductType,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            XYZ anchorPtFt,
            double ductZFt,
            List<PlacedAirTerminalNode> terminals,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            string levelName,
            Hvac3DReport report,
            double subMainXOffsetMm = 0.0,
            List<Duct> outEntryTrunks = null,
            double riserClearanceMm = 0.0)
        {
            ElementId ductTypeId = ductType.Id;
            bool hasNativeBevel = MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, ductType);
            bool preferTap = MepNetworkConnectivityHelper.IsTapPreferred(ductType);
            double maxVel = isSmoke ? opts.MaxSmokeVelocityMs : opts.MaxMainVelocityMs;
            double maxW = isSmoke ? Math.Max(1600.0, opts.MaxDuctWidthMm) : opts.MaxDuctWidthMm;
            double maxH = opts.MaxDuctHeightMm;
            string runTag = report.RunTag;

            double minXMm = terminals.Min(t0 => t0.PtMm.X);
            double maxXMm = terminals.Max(t0 => t0.PtMm.X);
            double spanXMm = Math.Max(1000.0, maxXMm - minXMm);
            double subSpaceMm = Math.Max(6000.0, opts.SubMainSpacingM * 1000.0);

            int bayCount = opts.UseThreeLevelTreeDistribution
                ? Math.Max(1, (int)Math.Ceiling(spanXMm / subSpaceMm))
                : 1;
            double bayWMm = spanXMm / bayCount;

            double anchorXMm = RevitUnitHelper.FeetToMm(anchorPtFt.X);
            double anchorYMm = RevitUnitHelper.FeetToMm(anchorPtFt.Y);

            var bayGroups = new List<(double SubXMm, List<PlacedAirTerminalNode> Terms)>();
            for (int b = 0; b < bayCount; b++)
            {
                double bx0 = minXMm + b * bayWMm;
                double bx1 = (b == bayCount - 1) ? (maxXMm + 10.0) : (bx0 + bayWMm);
                var inBay = terminals.Where(t0 => t0.PtMm.X >= bx0 - 1.0 && t0.PtMm.X < bx1).ToList();
                if (inBay.Count == 0) continue;
                double sx = (bayCount == 1 ? anchorXMm : (bx0 + bx1) * 0.5) + subMainXOffsetMm;
                if (riserClearanceMm > 10.0 && Math.Abs(sx - anchorXMm) < (riserClearanceMm + 520.0))
                {
                    double pushSign = (inBay.Average(t0 => t0.PtMm.X) >= anchorXMm) ? 1.0 : -1.0;
                    sx = anchorXMm + pushSign * (riserClearanceMm + 680.0);
                }
                bayGroups.Add((sx, inBay));
            }

            var rightBays = bayGroups.Where(g0 => g0.SubXMm >= anchorXMm - 50.0).OrderBy(g0 => g0.SubXMm).ToList();
            var leftBays = bayGroups.Where(g0 => g0.SubXMm < anchorXMm - 50.0).OrderByDescending(g0 => g0.SubXMm).ToList();

            double straightFrictionPa = 0.0;
            double sumVel = 0.0;
            int velSamples = 0;
            double gapTransFt = RevitUnitHelper.MmToFeet(190.0);

            foreach (var dirPair in new[] { (SignX: 1.0, Bays: rightBays), (SignX: -1.0, Bays: leftBays) })
            {
                var bays = dirPair.Bays;
                if (bays.Count == 0) continue;
                double signX = dirPair.SignX;

                double remTotalCfm = bays.Sum(b0 => b0.Terms.Sum(t0 => t0.Cfm));
                Duct prevTrunk = null;
                double prevTrunkW = 0.0, prevTrunkH = 0.0;
                double prevXFt = riserClearanceMm > 10.0
                    ? (anchorPtFt.X + signX * RevitUnitHelper.MmToFeet(riserClearanceMm))
                    : anchorPtFt.X;

                for (int bIdx = 0; bIdx < bays.Count; bIdx++)
                {
                    var bay = bays[bIdx];
                    double subXFt = RevitUnitHelper.MmToFeet(bay.SubXMm);
                    bool isLastBay = (bIdx == bays.Count - 1);

                    EngineeringCodeCore.SizeRectangularDuct(
                        Math.Max(100.0, remTotalCfm), maxVel, maxW, maxH, opts.MaxAspectRatio,
                        out double tW, out double tH, out double tVel, out double tDp);

                    // مسلوب نظيف (Reducer) بفجوة 190 مم عند تغيّر مقاس الـ Main Trunk
                    double startXFt = prevXFt;
                    bool needsTrans = prevTrunk != null && (Math.Abs(tW - prevTrunkW) > 10.0 || Math.Abs(tH - prevTrunkH) > 10.0);
                    if (needsTrans && Math.Abs(subXFt - prevXFt) > gapTransFt * 2.2)
                        startXFt = prevXFt + signX * gapTransFt;

                    // تجهيز صفوف الـ Sub-Main أولاً لنعرف هل نهاية الـ Main Trunk تحتاج كوع 90° حقيقي أم Take-Off!
                    report.SubMainsCreated++;
                    var sortedY = bay.Terms.OrderBy(t0 => t0.PtMm.Y).ToList();
                    var rows = new List<List<PlacedAirTerminalNode>>();
                    foreach (var it in sortedY)
                    {
                        if (rows.Count == 0 || Math.Abs(it.PtMm.Y - rows[rows.Count - 1][0].PtMm.Y) > 1400.0)
                            rows.Add(new List<PlacedAirTerminalNode> { it });
                        else
                            rows[rows.Count - 1].Add(it);
                    }

                    var rowsUp = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) >= anchorYMm - 50.0).OrderBy(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();
                    var rowsDown = rows.Where(r0 => r0.Average(p0 => p0.PtMm.Y) < anchorYMm - 50.0).OrderByDescending(r0 => r0.Average(p0 => p0.PtMm.Y)).ToList();

                    bool isSingleCornerElbow = isLastBay && ((rowsUp.Count > 0) ^ (rowsDown.Count > 0));
                    double cornerSetbackFt = RevitUnitHelper.MmToFeet(Math.Max(260.0, tW * 0.55));
                    double minStraightLeadFt = RevitUnitHelper.MmToFeet(Math.Max(420.0, tW * 0.65));

                    // Guarantee clean straight Main Trunk wall upstream of subXFt when NOT anchored to a vertical riser
                    if (riserClearanceMm <= 10.0 && bIdx == 0 && !isSingleCornerElbow && signX * (subXFt - startXFt) < minStraightLeadFt)
                        startXFt = subXFt - signX * minStraightLeadFt;

                    double endXFt = isSingleCornerElbow
                        ? (subXFt - signX * cornerSetbackFt)
                        : (subXFt + signX * Math.Max(minStraightLeadFt, RevitUnitHelper.MmToFeet(360.0)));
                    if (signX * (endXFt - startXFt) < RevitUnitHelper.MmToFeet(260.0))
                        endXFt = startXFt + signX * RevitUnitHelper.MmToFeet(380.0);

                    XYZ pTrunk1 = new XYZ(startXFt, anchorPtFt.Y, ductZFt);
                    XYZ pTrunk2 = new XYZ(endXFt, anchorPtFt.Y, ductZFt);

                    Duct curTrunk = prevTrunk;
                    if (pTrunk1.DistanceTo(pTrunk2) > RevitUnitHelper.MmToFeet(180.0))
                    {
                        Duct td = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, pTrunk1, pTrunk2, tW, tH, runTag, $"Main Trunk {tW:0}x{tH:0}");
                        if (td != null)
                        {
                            if (bIdx == 0 && outEntryTrunks != null) outEntryTrunks.Add(td);
                            report.DuctsCreated++;
                            straightFrictionPa += RevitUnitHelper.FeetToMeters(pTrunk1.DistanceTo(pTrunk2)) * tDp;
                            sumVel += tVel; velSamples++;

                            if (prevTrunk != null)
                            {
                                XYZ transMid = new XYZ((prevXFt + startXFt) * 0.5, anchorPtFt.Y, ductZFt);
                                if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevTrunk, td, transMid))
                                    report.TransitionsCreated++;
                            }

                            if (opts.AutoInsertFsdAtFireWalls)
                                DetectAndInsertFsdOnCrossing(doc, floorView, lvl, pTrunk1, pTrunk2, tW, tH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                            curTrunk = td;
                            prevTrunk = td;
                            prevTrunkW = tW;
                            prevTrunkH = tH;
                            prevXFt = endXFt;
                        }
                    }

                    XYZ trunkAnchorNode = new XYZ(subXFt, anchorPtFt.Y, ductZFt);
                    double halfTrunkWFt = RevitUnitHelper.MmToFeet(Math.Max(200.0, tW) * 0.5);

                    foreach (var subDir in new[] { (SignY: 1.0, Rows: rowsUp), (SignY: -1.0, Rows: rowsDown) })
                    {
                        if (subDir.Rows.Count == 0) continue;
                        double signY = subDir.SignY;

                        BuildConnectedSubMainDuctHalf(
                            doc, floorView, lvl, ductTypeId, mechSysTypeId, flexType, preferTap,
                            curTrunk, trunkAnchorNode, halfTrunkWFt, signY, bay.SubXMm, subDir.Rows,
                            isSingleCornerElbow,
                            fireWalls, placedFsdPtsMm, profile, opts, isSmoke, maxVel, maxW, maxH,
                            levelName, runTag, report, ref straightFrictionPa, ref sumVel, ref velSamples);
                    }

                    remTotalCfm = Math.Max(50.0, remTotalCfm - bay.Terms.Sum(t0 => t0.Cfm));
                }
            }

            double avgVel = velSamples > 0 ? (sumVel / velSamples) : maxVel * 0.75;
            double dynP = 0.5 * 1.2 * avgVel * avgVel;
            double fittingsPa = (report.ElbowsCreated * 0.22 + report.TransitionsCreated * 0.14 + report.TeesOrTakeoffsCreated * 0.30) * dynP;
            double accPa = isSmoke ? 130.0 : 115.0;
            return (straightFrictionPa + fittingsPa + accPa) * (1.0 + Math.Max(0.0, opts.EspSafetyPercent) / 100.0);
        }

        private static void BuildConnectedSubMainDuctHalf(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            bool preferTap,
            Duct parentTrunk,
            XYZ trunkNode,
            double halfTrunkWFt,
            double signY,
            double subXMm,
            List<List<PlacedAirTerminalNode>> dirRows,
            bool useCornerElbowAtTrunk,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            double maxVel,
            double maxW,
            double maxH,
            string levelName,
            string runTag,
            Hvac3DReport report,
            ref double straightFrictionPa,
            ref double sumVel,
            ref int velSamples)
        {
            double subXFt = trunkNode.X;
            double ductZFt = trunkNode.Z;
            double remSubCfm = dirRows.Sum(r0 => r0.Sum(x0 => x0.Cfm));

            bool isFlexSide = (opts.TerminalConnection == TerminalConnectionMode.FlexDuctSide) && (flexType != null);
            double curYFt = trunkNode.Y + signY * (parentTrunk != null ? (halfTrunkWFt + RevitUnitHelper.MmToFeet(useCornerElbowAtTrunk ? 150.0 : 175.0)) : 0.0);
            double gapTransFt = RevitUnitHelper.MmToFeet(200.0);

            Duct prevSubDuct = null;
            double prevSubW = 0.0, prevSubH = 0.0;

            for (int r = 0; r < dirRows.Count; r++)
            {
                var row = dirRows[r];
                bool isLastRow = (r == dirRows.Count - 1);
                double rowYFt = RevitUnitHelper.MmToFeet(row.Average(p0 => p0.PtMm.Y));

                // توحيد محور البرانش هنا بالضبط (إزاحة 580 مم باتجاه signY في وضع Flex-Side حتى لا يتداخل الصاج مع الديفيوزر ولا ينفصل أبداً عن الـ Sub-Main!)
                double branchLineYFt = (opts.DiffuserKind == SupplyDiffuserKind.LinearSlotWithPlenum) ? (rowYFt + signY * RevitUnitHelper.MmToFeet(460.0)) : rowYFt;

                var rightTerms = row.Where(x0 => x0.PtMm.X >= subXMm - 30.0).OrderBy(x0 => x0.PtMm.X).ToList();
                var leftTerms = row.Where(x0 => x0.PtMm.X < subXMm - 30.0).OrderByDescending(x0 => x0.PtMm.X).ToList();
                bool hasR = rightTerms.Count > 0;
                bool hasL = leftTerms.Count > 0;
                bool isSingleLastCorner = isLastRow && (hasR ^ hasL);

                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remSubCfm), maxVel * 0.85, maxW, maxH, opts.MaxAspectRatio,
                    out double sW, out double sH, out double sVel, out double sDp);

                // ضمان عدم تضخم الارتفاع مقارنة بالمقطع السابق حتى يكون السلب (Reducer) أفقياً أنيقاً
                if (prevSubDuct != null && prevSubH > 150.0)
                    sH = Math.Min(sH, prevSubH);

                // ضمان وجود سلب (Reducer) حقيقي واضح بعد كل صف يأخذ تدفقاً معتبراً (إذا نزل الـ CFM > 20% وبقي المقاس نفسه نصغّر العرض 50 مم إن سمحت السرعة)
                if (prevSubDuct != null && Math.Abs(sW - prevSubW) < 10.0 && Math.Abs(sH - prevSubH) < 10.0 && prevSubW >= 250.0)
                {
                    double testW = prevSubW - 50.0;
                    double qM3s = Math.Max(0.05, remSubCfm * 0.000471947);
                    double testVel = qM3s / ((testW / 1000.0) * (sH / 1000.0));
                    if (testVel <= maxVel * 1.05)
                        sW = testW;
                }

                // تقدير عرض أكبر تفريعة تخرج عند هذا الصف لضمان أن الـ Sub-Main يمتد بعدها بـ 260 مم صافية للـ Take-Off ثم السلب!
                double maxRowSideCfm = Math.Max(rightTerms.Sum(t0 => t0.Cfm), leftTerms.Sum(t0 => t0.Cfm));
                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, maxRowSideCfm), maxVel * 0.65, maxW, sH, opts.MaxAspectRatio,
                    out double estBrW, out _, out _, out _);
                double halfEstBrWFt = RevitUnitHelper.MmToFeet(Math.Max(150.0, estBrW) * 0.5);

                // فجوة المسلوب (Reducer) 200 مم بعد المقطع السابق مباشرةً
                double segStartYFt = curYFt;
                bool needsTrans = prevSubDuct != null && (Math.Abs(sW - prevSubW) > 10.0 || Math.Abs(sH - prevSubH) > 10.0);
                if (needsTrans && signY * (branchLineYFt - curYFt) > gapTransFt * 2.0)
                    segStartYFt = curYFt + signY * gapTransFt;

                // نهاية مقطع الـ Sub-Main محسوبة بدقة حول branchLineYFt (يستحيل أن ينفصل الفرع عن الـ Sub-Main!)
                double segEndYFt;
                if (isSingleLastCorner)
                {
                    // آخر صف بجهة واحدة -> ننهي الـ Sub-Main قبل محور الفرع بمسافة كوع 90° نظيف!
                    double elbowSetbackFt = RevitUnitHelper.MmToFeet(Math.Max(220.0, sW * 0.55));
                    segEndYFt = branchLineYFt - signY * elbowSetbackFt;
                    if (signY * (segEndYFt - segStartYFt) < RevitUnitHelper.MmToFeet(200.0))
                    {
                        isSingleLastCorner = false;
                        segEndYFt = branchLineYFt + signY * (halfEstBrWFt + RevitUnitHelper.MmToFeet(260.0));
                    }
                }
                else
                {
                    // يمتد الـ Sub-Main بمقدار halfEstBrW + 260mm بعد محور التفريعة ليركب الـ Take-Off بـ 45° وبعده السلب (Reducer) بنظافة!
                    segEndYFt = branchLineYFt + signY * (halfEstBrWFt + RevitUnitHelper.MmToFeet(260.0));
                }

                if (signY * (segEndYFt - segStartYFt) < RevitUnitHelper.MmToFeet(220.0))
                    segEndYFt = segStartYFt + signY * RevitUnitHelper.MmToFeet(320.0);

                XYZ pSub1 = new XYZ(subXFt, segStartYFt, ductZFt);
                XYZ pSub2 = new XYZ(subXFt, segEndYFt, ductZFt);

                Duct curSubDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, pSub1, pSub2, sW, sH, runTag, $"Sub-Main {sW:0}x{sH:0}");
                if (curSubDuct != null)
                {
                    report.DuctsCreated++;
                    straightFrictionPa += RevitUnitHelper.FeetToMeters(pSub1.DistanceTo(pSub2)) * sDp;
                    sumVel += sVel; velSamples++;
                    doc.Regenerate();

                    if (prevSubDuct != null)
                    {
                        XYZ midTrans = new XYZ(subXFt, (curYFt + segStartYFt) * 0.5, ductZFt);
                        if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevSubDuct, curSubDuct, midTrans))
                            report.TransitionsCreated++;
                    }
                    else if (parentTrunk != null)
                    {
                        bool hasNativeBevelSub = MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, doc.GetElement(ductTypeId) as DuctType);
                        if (useCornerElbowAtTrunk)
                        {
                            if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.ElbowsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectTakeoffWith45Bevel(doc, lvl, parentTrunk, curSubDuct, trunkNode, sW, sH, hasNativeBevelSub, runTag))
                                report.TeesOrTakeoffsCreated++;
                        }
                        else
                        {
                            if (MepNetworkConnectivityHelper.TryConnectTakeoffWith45Bevel(doc, lvl, parentTrunk, curSubDuct, trunkNode, sW, sH, hasNativeBevelSub, runTag))
                                report.TeesOrTakeoffsCreated++;
                            else if (OrthogonalRouterHelper.BreakDuctAndConnectTee(doc, parentTrunk, curSubDuct, trunkNode, out _))
                                report.TeesOrTakeoffsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentTrunk, curSubDuct, trunkNode))
                                report.ElbowsCreated++;
                        }
                    }

                    if (opts.AutoInsertFsdAtFireWalls)
                        DetectAndInsertFsdOnCrossing(doc, floorView, lvl, pSub1, pSub2, sW, sH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                    prevSubDuct = curSubDuct;
                    prevSubW = sW;
                    prevSubH = sH;
                    curYFt = segEndYFt;
                }

                // Level 3: بناء التفريعات يمين وشمال من curSubDuct على نفس محور branchLineYFt بالضبط!
                double halfSubWFt = RevitUnitHelper.MmToFeet(Math.Max(200.0, sW) * 0.5);
                foreach (var sidePair in new[] { (SignX: 1.0, Terms: rightTerms), (SignX: -1.0, Terms: leftTerms) })
                {
                    if (sidePair.Terms.Count == 0 || curSubDuct == null) continue;

                    BuildConnectedBranchSideDuct(
                        doc, floorView, lvl, ductTypeId, mechSysTypeId, flexType, preferTap,
                        curSubDuct, subXFt, branchLineYFt, rowYFt, ductZFt, halfSubWFt, sidePair.SignX,
                        isSingleLastCorner, sidePair.Terms,
                        fireWalls, placedFsdPtsMm, profile, opts, isSmoke, maxVel, maxW, maxH,
                        levelName, runTag, report, ref straightFrictionPa, ref sumVel, ref velSamples);
                }

                remSubCfm = Math.Max(50.0, remSubCfm - row.Sum(x0 => x0.Cfm));
            }
        }

        private static void BuildConnectedBranchSideDuct(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            ElementId ductTypeId,
            ElementId mechSysTypeId,
            FlexDuctType flexType,
            bool preferTap,
            Duct parentSubMain,
            double subXFt,
            double branchLineYFt,
            double diffuserRowYFt,
            double ductZFt,
            double halfSubWFt,
            double signX,
            bool connectAsCornerElbow,
            List<PlacedAirTerminalNode> sideTerms,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            Hvac3DOptions opts,
            bool isSmoke,
            double maxVel,
            double maxW,
            double maxH,
            string levelName,
            string runTag,
            Hvac3DReport report,
            ref double straightFrictionPa,
            ref double sumVel,
            ref int velSamples)
        {
            double parentHMm = maxH;
            double parentWMm = maxW;
            try
            {
                Parameter ph = parentSubMain?.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                Parameter pw = parentSubMain?.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                if (ph != null && ph.HasValue) parentHMm = Math.Min(maxH, RevitUnitHelper.FeetToMm(ph.AsDouble()));
                if (pw != null && pw.HasValue) parentWMm = Math.Min(maxW, RevitUnitHelper.FeetToMm(pw.AsDouble()));
            }
            catch { }
            // Enforce SMACNA 2-inch (50 mm) smaller Take-Off branch height relative to parent Sub-Main!
            double maxBranchHMm = Math.Max(150.0, parentHMm - 50.0);
            double maxBranchWMm = parentWMm >= 250.0 ? Math.Max(150.0, parentWMm - 50.0) : parentWMm;
            bool hasNativeBevelBr = MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, doc.GetElement(ductTypeId) as DuctType);

            double remBrCfm = sideTerms.Sum(t0 => t0.Cfm);
            double gapTransFt = RevitUnitHelper.MmToFeet(190.0);
            double tapClearFt = connectAsCornerElbow
                ? (halfSubWFt + RevitUnitHelper.MmToFeet(160.0))
                : (halfSubWFt + RevitUnitHelper.MmToFeet(175.0));
            double vcdHalfLenFt = RevitUnitHelper.MmToFeet(60.0);
            bool useFlex = (opts.TerminalConnection != TerminalConnectionMode.RigidDuct) && (flexType != null);
            bool flexFromBottom = (opts.TerminalConnection == TerminalConnectionMode.FlexDuctBottom);

            // مسافة تمديد الصاج بعد آخر جريلة (320 مم) حتى يخرج الفليكسيبل دائماً من الجنب أو البطن وليس من الوش الأمامي أبداً!
            double deadEndCushionFt = useFlex ? RevitUnitHelper.MmToFeet(320.0) : 0.0;
            double postDiffuserPadFt = RevitUnitHelper.MmToFeet(240.0);

            XYZ junctionOnSub = new XYZ(subXFt, branchLineYFt, ductZFt);
            double curXFt = subXFt + signX * tapClearFt;
            Duct prevBr = null;
            double prevBrW = 0.0, prevBrH = 0.0;

            var branchAttachments = new List<(Duct BranchDuct, PlacedAirTerminalNode Term, double BW, double BH, bool IsLast)>();

            // =====================================================================
            // المرحلة 1: بناء مقاطع البرانش + 45° Take-Off (أو كوع 90° في النهاية) + VCD Inline + السلب (Reducers) بعد كل جريلة!
            // =====================================================================
            for (int i = 0; i < sideTerms.Count; i++)
            {
                var term = sideTerms[i];
                bool isLast = (i == sideTerms.Count - 1);
                double termXFt = term.TopConnectXyz.X;

                // تحجيم هادئ للبرانش (maxVel * 0.65 ≈ 4.0 m/s وفق SMACNA) حتى يتدرج المقاس بوضوح مع كل سلب (Reducer)!
                EngineeringCodeCore.SizeRectangularDuct(
                    Math.Max(100.0, remBrCfm), maxVel * 0.65, maxBranchWMm, maxBranchHMm, opts.MaxAspectRatio,
                    out double bW, out double bH, out double bVel, out double bDp);
                bH = Math.Min(bH, maxBranchHMm);
                bW = Math.Min(bW, maxBranchWMm);

                // توحيد ارتفاع البرانش مع المقطع السابق إن أمكن وضمان سلب واضح في العرض بعد كل تفريعة جريلة!
                if (prevBr != null)
                {
                    bH = Math.Min(bH, prevBrH);
                    if (Math.Abs(bW - prevBrW) < 10.0 && Math.Abs(bH - prevBrH) < 10.0 && prevBrW >= 200.0)
                    {
                        double steppedW = prevBrW - 50.0;
                        double qM3s = Math.Max(0.05, remBrCfm * 0.000471947);
                        double testVel = qM3s / ((steppedW / 1000.0) * (bH / 1000.0));
                        if (testVel <= maxVel * 0.90)
                            bW = steppedW;
                    }
                }

                // يمتد الصاج بعد الجريلة بـ 240 مم (للوضع الوسطي حتى يركب الـ Reducer بعدها) أو 320 مم (لآخر جريلة ليخرج الفليكسيبل من الجنب/البطن!)
                double targetEndXFt = isLast
                    ? (termXFt + signX * deadEndCushionFt)
                    : (termXFt + signX * postDiffuserPadFt);

                double segStartXFt = curXFt;
                bool needsTrans = prevBr != null && (Math.Abs(bW - prevBrW) > 10.0 || Math.Abs(bH - prevBrH) > 10.0);
                if (needsTrans && signX * (targetEndXFt - curXFt) > gapTransFt * 2.0)
                    segStartXFt = curXFt + signX * gapTransFt;

                if (signX * (targetEndXFt - segStartXFt) < RevitUnitHelper.MmToFeet(260.0))
                    targetEndXFt = segStartXFt + signX * RevitUnitHelper.MmToFeet(320.0);

                Duct curBr = null;

                if (i == 0 && opts.PlaceVolumeControlDamper && signX * (targetEndXFt - segStartXFt) > RevitUnitHelper.MmToFeet(620.0))
                {
                    // طول وصلة الـ Take-Off قبل الـ VCD (200 مم حسب SMACNA)
                    double stubLenFt = RevitUnitHelper.MmToFeet(220.0);
                    double vcdCenterXFt = segStartXFt + signX * (stubLenFt + vcdHalfLenFt);

                    XYZ stubP1 = new XYZ(segStartXFt, branchLineYFt, ductZFt);
                    XYZ stubP2 = new XYZ(vcdCenterXFt - signX * vcdHalfLenFt, branchLineYFt, ductZFt);
                    XYZ bodyP1 = new XYZ(vcdCenterXFt + signX * vcdHalfLenFt, branchLineYFt, ductZFt);
                    XYZ bodyP2 = new XYZ(targetEndXFt, branchLineYFt, ductZFt);

                    Duct stubDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, stubP1, stubP2, bW, bH, runTag, $"Takeoff Stub {bW:0}x{bH:0}");
                    Duct bodyDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, bodyP1, bodyP2, bW, bH, runTag, $"Branch {bW:0}x{bH:0}");
                    doc.Regenerate();

                    if (stubDuct != null)
                    {
                        report.DuctsCreated++;
                        ConnectBranchEntryToSubMain(doc, lvl, parentSubMain, stubDuct, junctionOnSub, bW, bH, hasNativeBevelBr, runTag, connectAsCornerElbow, report);
                    }

                    XYZ vcdPt = new XYZ(vcdCenterXFt, branchLineYFt, ductZFt);
                    double vcdRot = signX > 0 ? 0.0 : Math.PI;
                    Element vcdEl = BuiltInStandardFamilyEngine.PlaceExactSizedInlineVcd(
                        doc, profile.VolumeDamperVcdFamily, vcdPt, lvl, vcdRot, bW, bH,
                        $"VCD-{levelName}-{report.VcdPlaced + 1:00}",
                        $"Inline Volume Control Damper | {bW:0}x{bH:0}", runTag);
                    if (vcdEl != null) report.VcdPlaced++;

                    if (bodyDuct != null)
                    {
                        report.DuctsCreated++;
                        straightFrictionPa += RevitUnitHelper.FeetToMeters(stubP1.DistanceTo(bodyP2)) * bDp;
                        sumVel += bVel; velSamples++;
                        doc.Regenerate();

                        if (stubDuct != null)
                        {
                            if (!MepNetworkConnectivityHelper.ConnectInlineAccessoryBetweenDucts(doc, vcdEl, stubDuct, bodyDuct))
                                MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, stubDuct, bodyDuct, vcdPt);
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, bodyP1, bodyP2, bW, bH, fireWalls, placedFsdPtsMm, profile, levelName, report);

                        curBr = bodyDuct;
                    }
                    else
                    {
                        curBr = stubDuct;
                    }
                }
                else
                {
                    XYZ p1 = new XYZ(segStartXFt, branchLineYFt, ductZFt);
                    XYZ p2 = new XYZ(targetEndXFt, branchLineYFt, ductZFt);
                    curBr = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, p1, p2, bW, bH, runTag, $"Branch {bW:0}x{bH:0}");
                    if (curBr != null)
                    {
                        report.DuctsCreated++;
                        straightFrictionPa += RevitUnitHelper.FeetToMeters(p1.DistanceTo(p2)) * bDp;
                        sumVel += bVel; velSamples++;
                        doc.Regenerate();

                        if (i == 0)
                        {
                            ConnectBranchEntryToSubMain(doc, lvl, parentSubMain, curBr, junctionOnSub, bW, bH, hasNativeBevelBr, runTag, connectAsCornerElbow, report);
                        }
                        else if (prevBr != null)
                        {
                            XYZ transMid = new XYZ((curXFt + segStartXFt) * 0.5, branchLineYFt, ductZFt);
                            if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevBr, curBr, transMid))
                                report.TransitionsCreated++;
                        }

                        if (opts.AutoInsertFsdAtFireWalls)
                            DetectAndInsertFsdOnCrossing(doc, floorView, lvl, p1, p2, bW, bH, fireWalls, placedFsdPtsMm, profile, levelName, report);
                    }
                }

                if (curBr != null)
                {
                    branchAttachments.Add((curBr, term, bW, bH, isLast));
                    prevBr = curBr;
                    prevBrW = bW;
                    prevBrH = bH;
                    curXFt = targetEndXFt;
                }

                remBrCfm = Math.Max(50.0, remBrCfm - term.Cfm);
            }

            // =====================================================================
            // المرحلة 2: ربط كل جريلة من الجنب (Side Take-Off) أو البطن (Bottom Take-Off) — لا يلمس الوش الأمامي أبداً!
            // =====================================================================
            doc.Regenerate();
            foreach (var att in branchAttachments)
            {
                if (useFlex)
                {
                    double flexDiaMm = MepNetworkConnectivityHelper.ComputeRecommendedFlexDiameterMm(att.Term.Cfm, Math.Min(att.BW, att.BH));
                    FlexDuct fd = MepNetworkConnectivityHelper.ConnectBranchToTerminalWithFlexDuct(
                        doc, mechSysTypeId, flexType.Id, lvl.Id,
                        att.BranchDuct, att.Term.Element, att.Term.TopConnectXyz, flexDiaMm, runTag,
                        takeOffFromBottom: (flexFromBottom || opts.DiffuserKind == SupplyDiffuserKind.Square60x60), maxFlexLengthMm: Math.Max(800.0, Math.Min(1800.0, opts.MaxFlexLengthM * 1000.0)));
                    if (fd != null)
                    {
                        report.FlexDuctsCreated++;
                        report.TerminalsConnected++;
                    }
                }
                else
                {
                    XYZ dropTop = new XYZ(att.Term.TopConnectXyz.X, diffuserRowYFt, ductZFt - RevitUnitHelper.MmToFeet(att.BH * 0.5 + 40.0));
                    XYZ dropBot = new XYZ(att.Term.TopConnectXyz.X, diffuserRowYFt, att.Term.TopConnectXyz.Z);
                    if (dropTop.Z > dropBot.Z + RevitUnitHelper.MmToFeet(80.0))
                    {
                        double dropW = Math.Min(att.BW, 300.0);
                        double dropH = Math.Min(att.BH, 300.0);
                        Duct dropDuct = CreateRectDuctSafe(doc, mechSysTypeId, ductTypeId, lvl.Id, dropTop, dropBot, dropW, dropH, runTag, $"Rigid Drop {dropW:0}x{dropH:0}");
                        if (dropDuct != null)
                        {
                            report.DuctsCreated++;
                            doc.Regenerate();
                            XYZ topJunc = new XYZ(att.Term.TopConnectXyz.X, diffuserRowYFt, ductZFt);
                            if (att.IsLast && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, att.BranchDuct, dropDuct, topJunc))
                                report.ElbowsCreated++;
                            else if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, att.BranchDuct, dropDuct, topJunc))
                                report.TeesOrTakeoffsCreated++;

                            if (att.Term.DuctConnector != null && MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, dropDuct, att.Term.DuctConnector))
                                report.TerminalsConnected++;
                        }
                    }
                }
            }
        }

        private static void ConnectBranchEntryToSubMain(
            Document doc, Level lvl, Duct parentSubMain, Duct branchEntry, XYZ junctionPt,
            double bW, double bH, bool hasNativeBevel, string runTag, bool connectAsCornerElbow, Hvac3DReport report)
        {
            if (parentSubMain == null || branchEntry == null) return;
            if (connectAsCornerElbow)
            {
                if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentSubMain, branchEntry, junctionPt))
                    report.ElbowsCreated++;
                else if (MepNetworkConnectivityHelper.TryConnectTakeoffWith45Bevel(doc, lvl, parentSubMain, branchEntry, junctionPt, bW, bH, hasNativeBevel, runTag))
                    report.TeesOrTakeoffsCreated++;
            }
            else
            {
                if (MepNetworkConnectivityHelper.TryConnectTakeoffWith45Bevel(doc, lvl, parentSubMain, branchEntry, junctionPt, bW, bH, hasNativeBevel, runTag))
                    report.TeesOrTakeoffsCreated++;
                else if (OrthogonalRouterHelper.BreakDuctAndConnectTee(doc, parentSubMain, branchEntry, junctionPt, out _))
                    report.TeesOrTakeoffsCreated++;
                else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, parentSubMain, branchEntry, junctionPt))
                    report.ElbowsCreated++;
            }
        }

        private static void DetectAndInsertFsdOnCrossing(
            Document doc,
            ViewPlan floorView,
            Level lvl,
            XYZ startFt,
            XYZ endFt,
            double ductWMm,
            double ductHMm,
            List<MepWallModel> fireWalls,
            List<MepPt2D> placedFsdPtsMm,
            FamilyMappingProfile profile,
            string levelName,
            Hvac3DReport report)
        {
            if (fireWalls == null || fireWalls.Count == 0) return;

            var s2 = RevitUnitHelper.ToPt2DMm(startFt);
            var e2 = RevitUnitHelper.ToPt2DMm(endFt);
            double ductAng = Math.Atan2(endFt.Y - startFt.Y, endFt.X - startFt.X);
            double zFt = (startFt.Z + endFt.Z) * 0.5;

            foreach (var fw in fireWalls)
            {
                if (!EngineeringCodeCore.TryIntersectSegments2D(s2, e2, fw.StartMm, fw.EndMm, out MepPt2D hit))
                    continue;
                if (placedFsdPtsMm.Any(p0 => p0.DistanceTo(hit) < 350.0))
                    continue;

                placedFsdPtsMm.Add(hit);
                XYZ hitXyz = new XYZ(RevitUnitHelper.MmToFeet(hit.X), RevitUnitHelper.MmToFeet(hit.Y), zFt);
                string comment = $"Auto FSD @ Fire Wall ({fw.WallTypeName} | {fw.FireRatingHours:0.#}HR) | {ductWMm:0}x{ductHMm:0}";
                if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                    doc, floorView, StandardMepFamilyKind.FireSmokeDamperFsd, profile.FireSmokeDamperFsdFamily,
                    hitXyz, lvl, ductAng, $"FSD-{levelName}-{report.FsdPlaced + 1:00}", comment,
                    report.RunTag, overrideWidthMm: ductWMm, overrideDepthMm: ductHMm, draw2DSymbol: false) != null)
                    report.FsdPlaced++;
            }
        }

        internal static Duct CreateRectDuctSafe(
            Document doc, ElementId mechSysId, ElementId ductTypeId, ElementId levelId,
            XYZ p1, XYZ p2, double widthMm, double heightMm, string runTag, string comment)
        {
            if (p1.DistanceTo(p2) < RevitUnitHelper.MmToFeet(40.0)) return null;
            try
            {
                Duct d = Duct.Create(doc, mechSysId, ductTypeId, levelId, p1, p2);
                Parameter pw = d.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter ph = d.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                if (pw != null && !pw.IsReadOnly) pw.Set(RevitUnitHelper.MmToFeet(widthMm));
                if (ph != null && !ph.IsReadOnly) ph.Set(RevitUnitHelper.MmToFeet(heightMm));
                AutoSheetAndViewManager.StampElementRunTag(d, runTag, comment);
                return d;
            }
            catch { return null; }
        }

        /// <summary>
        /// Assigns distinct Revit Material & LineColor to Supply Air (Blue), Return Air (Magenta/Pink),
        /// and Exhaust/Smoke (Teal) MechanicalSystemTypes so Return Air ALWAYS renders in a distinct color
        /// even in Revit's default {3D} / "3D View 1" without needing custom manual filters!
        /// </summary>
        internal static void EnsureHvacSystemTypeGraphics(
            Document doc,
            MechanicalSystemType supSys,
            MechanicalSystemType retSys,
            MechanicalSystemType exhSys)
        {
            if (doc == null) return;
            try
            {
                if (supSys != null)
                    ApplyMechSystemTypeColorAndMaterial(doc, supSys, "MEP AUTO BIM - Supply Air Blue", new Color(18, 130, 225), new Color(28, 145, 235));
                if (retSys != null && (supSys == null || retSys.Id != supSys.Id))
                    ApplyMechSystemTypeColorAndMaterial(doc, retSys, "MEP AUTO BIM - Return Air Magenta", new Color(218, 48, 152), new Color(224, 62, 164));
                if (exhSys != null && (supSys == null || exhSys.Id != supSys.Id) && (retSys == null || exhSys.Id != retSys.Id))
                    ApplyMechSystemTypeColorAndMaterial(doc, exhSys, "MEP AUTO BIM - Exhaust Smoke Teal", new Color(16, 165, 132), new Color(24, 178, 145));
            }
            catch { }
        }

        private static void ApplyMechSystemTypeColorAndMaterial(
            Document doc, MechanicalSystemType sysType, string matName, Color lineColor, Color shadedColor)
        {
            if (doc == null || sysType == null) return;
            try { sysType.LineColor = lineColor; } catch { }
            try
            {
                Material mat = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .FirstOrDefault(m0 => string.Equals(m0.Name, matName, StringComparison.OrdinalIgnoreCase));

                if (mat == null)
                {
                    ElementId matId = Material.Create(doc, matName);
                    mat = doc.GetElement(matId) as Material;
                }
                if (mat != null)
                {
                    try { mat.Color = shadedColor; } catch { }
                    try { mat.UseRenderAppearanceForShading = false; } catch { }
                    try { sysType.MaterialId = mat.Id; } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Mixed Per-Room HVAC 3D Builder for the standalone "HVAC & Smoke" window (v3.6.0):
        /// Respects each room's own AssignedHvacSystem (CentralAHU / ChilledWaterFCU / DuctedSplit / WallSplit / Unconditioned)
        /// and AssignedDiffuserStyle (LinearSlot / Square60x60) on the same floor!
        /// </summary>
        public static Hvac3DReport BuildMixedPerRoomHvacNetwork(
            Document doc,
            XYZ ahuOrRiserPtFeet,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> editedRoomsFromGrid,
            ArchScanResult scan,
            Hvac3DOptions opts,
            DedicatedRunSession runSession = null)
        {
            var report = new Hvac3DReport
            {
                ModeLabel = "Mixed Per-Room HVAC 3D (AHU / CHW FCU / Ducted / Wall Split)",
                RunTag = runSession != null ? runSession.RunTag : "HV-MIX"
            };
            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }
            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType supSys = ResolveMechSystemType(doc, profile.HvacSupplySystemName, MEPSystemClassification.SupplyAir, "supply", "fresh");
            MechanicalSystemType retSys = ResolveMechSystemType(doc, profile.HvacReturnSystemName, MEPSystemClassification.ReturnAir, "return", "exhaust") ?? supSys;
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);
            if (ductType == null || supSys == null)
            {
                report.Notes.Add("No Rectangular DuctType or Supply MechanicalSystemType found in project.");
                return report;
            }

            EnsureHvacSystemTypeGraphics(doc, supSys, retSys, null);
            MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, ductType);

            var ovMap = BuildRoomOverrideLookup(editedRoomsFromGrid);
            var orderedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
            double worstEsp = 0.0;
            int totalRoomsEst = Math.Max(1, scan.Rooms.Count);
            int doneRooms = 0;

            foreach (var fp in orderedFloors)
            {
                Level lvl = doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) as Level;
                if (lvl == null) continue;
                report.LevelsProcessed++;

                ViewPlan floorView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, floorView);

                var levelRooms = scan.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId && r0.OuterBoundary != null && r0.OuterBoundary.IsValid).ToList();
                var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                var fireWalls = levelWalls.Where(w0 => w0.IsFireRated).ToList();
                var placedFsdPtsMm = new List<MepPt2D>();
                double floorZMm = fp.ElevationM * 1000.0;
                double avgCeilH = levelRooms.Count > 0 ? levelRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                double ductZFt = RevitUnitHelper.MmToFeet(floorZMm + avgCeilH + opts.DuctClearanceAboveCeilingMm);

                var ahuSupTerms = new List<PlacedAirTerminalNode>();
                var ahuRetTerms = new List<PlacedAirTerminalNode>();
                var ahuLowRetNodes = new List<(MepPt2D WallPtMm, MepPt2D InwardDir, double Cfm, double LowZMm, string RoomName, Element GrilleEl)>();
                var placedOduPtsMm = new List<MepPt2D>();

                double bMinX = double.MaxValue, bMinY = double.MaxValue, bMaxX = double.MinValue, bMaxY = double.MinValue;
                foreach (var r0 in levelRooms)
                {
                    r0.OuterBoundary.GetBounds(out double rx1, out double ry1, out double rx2, out double ry2);
                    if (rx1 < bMinX) bMinX = rx1; if (ry1 < bMinY) bMinY = ry1;
                    if (rx2 > bMaxX) bMaxX = rx2; if (ry2 > bMaxY) bMaxY = ry2;
                }

                foreach (var rm in levelRooms)
                {
                    doneRooms++;
                    MepStatusStrip.ReportRange($"HVAC 3D: {fp.LevelName} — {rm.RoomName} ({doneRooms}/{totalRoomsEst})", doneRooms, totalRoomsEst, 14, 86);

                    ApplyRoomOverrides(rm, ovMap);
                    if (ovMap.TryGetValue(rm.SourceElementId, out MepRoomModel ovR))
                    {
                        rm.AssignedHvacSystem = ovR.AssignedHvacSystem;
                        rm.AssignedDiffuserStyle = ovR.AssignedDiffuserStyle;
                    }

                    if (rm.AssignedHvacSystem == RoomHvacSystemKind.Unconditioned)
                        continue;

                    double roomCfm = ComputeRoomDesignCfm(rm, opts, out double roomTr);
                    if (roomCfm < 40.0) continue;

                    bool rmUsesSlot = rm.AssignedDiffuserStyle != RoomDiffuserPreference.Square60x60;
                    var rmOpts = CloneOptsForDiffuser(opts, rmUsesSlot);
                    string supPfx = rmUsesSlot ? "LSD" : "SCD";
                    string retPfx = rmUsesSlot ? "LRD" : "RCD";
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;

                    report.RoomsServed++;
                    report.TotalCfm += roomCfm;
                    report.TotalCoolingTons += roomTr;

                    if (rm.AssignedHvacSystem == RoomHvacSystemKind.CentralAHU)
                    {
                        int targetCount = Math.Max(1, (int)Math.Ceiling(roomCfm / Math.Max(100.0, opts.TargetCfmPerDiffuser)));
                        var grid = ComputeRoomOrCorridorSupplyGrid(rm, targetCount, levelCols);
                        double cfmEach = roomCfm / Math.Max(1, grid.Points.Count);

                        foreach (var pt in grid.Points)
                        {
                            XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            Element termEl = PlaceMatchedSupplyOrReturnTerminal(
                                doc, floorView, lvl, tPt, grid.DominantAngleRad, isReturn: false, cfmEach,
                                $"{supPfx}-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                                $"AHU Supply | {rm.RoomName} | {roomTr:0.#}TR | {cfmEach:0} CFM",
                                report.RunTag, profile, rmOpts);
                            if (termEl != null)
                            {
                                report.TerminalsPlaced++;
                                Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(termEl, Domain.DomainHvac);
                                ahuSupTerms.Add(new PlacedAirTerminalNode { PtMm = pt, CeilZMm = ceilZMm, Cfm = cfmEach, RoomTag = rm.RoomName, Element = termEl, DuctConnector = dConn, TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                            }
                        }

                        if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted || opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct)
                        {
                            int retCnt = Math.Max(1, (int)Math.Ceiling(roomCfm / Math.Max(200.0, opts.TargetCfmPerDiffuser * 1.25)));
                            double retCfmEach = roomCfm / retCnt;
                            var retPts = ComputeStaggeredCeilingReturnPoints(rm, grid.Points, retCnt, levelCols);
                            foreach (var rpt in retPts)
                            {
                                XYZ rXyz = new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                                Element rEl = PlaceMatchedSupplyOrReturnTerminal(
                                    doc, floorView, lvl, rXyz, grid.DominantAngleRad, isReturn: true, retCfmEach,
                                    $"{retPfx}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                    $"AHU Return | {rm.RoomName} | {retCfmEach:0} CFM",
                                    report.RunTag, profile, rmOpts);
                                if (rEl != null)
                                {
                                    report.ReturnGrillesPlaced++;
                                    Connector rConn = MepNetworkConnectivityHelper.GetPrimaryConnector(rEl, Domain.DomainHvac);
                                    ahuRetTerms.Add(new PlacedAirTerminalNode { PtMm = rpt, CeilZMm = ceilZMm, Cfm = retCfmEach, RoomTag = rm.RoomName, Element = rEl, DuctConnector = rConn, TopConnectXyz = rConn != null ? rConn.Origin : (rXyz + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                                }
                            }
                        }
                        else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted)
                        {
                            if (TryPickLowReturnWallPoint(rm, levelWalls, levelDoors, out MepPt2D wPt, out MepPt2D inDir, out double gRot))
                            {
                                double lowZMm = floorZMm + opts.LowReturnMountingHeightMm;
                                XYZ lXyz = new XYZ(RevitUnitHelper.MmToFeet(wPt.X), RevitUnitHelper.MmToFeet(wPt.Y), RevitUnitHelper.MmToFeet(lowZMm));
                                Element lEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                    doc, floorView, StandardMepFamilyKind.LowReturnGrille, profile.LowReturnGrilleFamily,
                                    lXyz, lvl, gRot, $"LRG-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                    $"Low Return @ {opts.LowReturnMountingHeightMm:0}mm | {rm.RoomName}", report.RunTag, flowCfm: roomCfm);
                                if (lEl != null) { report.ReturnGrillesPlaced++; ahuLowRetNodes.Add((wPt, inDir, roomCfm, lowZMm, rm.RoomName, lEl)); }
                            }
                        }
                    }
                    else if (rm.AssignedHvacSystem == RoomHvacSystemKind.DuctedSplit || rm.AssignedHvacSystem == RoomHvacSystemKind.ChilledWaterFCU)
                    {
                        bool isChwFcu = (rm.AssignedHvacSystem == RoomHvacSystemKind.ChilledWaterFCU);
                        rm.OuterBoundary.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
                        bool runAlongX = (maxX - minX) >= (maxY - minY);
                        double unitZFt = RevitUnitHelper.MmToFeet(ceilZMm + Math.Max(480.0, Math.Min(650.0, opts.DuctClearanceAboveCeilingMm)));

                        double capTr = isChwFcu ? Math.Max(2.5, Math.Min(8.0, opts.MaxTrPerDuctedSplitUnit)) : Math.Max(2.5, opts.MaxTrPerDuctedSplitUnit);
                        int unitCount = rm.UserEditedUnitCount ? Math.Max(1, rm.DuctedSplitUnitCount) : Math.Max(1, (int)Math.Ceiling(Math.Max(0.5, roomTr) / capTr));
                        double trPerUnit = roomTr / unitCount;

                        int targetDiffs = Math.Max(unitCount, (int)Math.Ceiling(roomCfm / Math.Max(150.0, opts.TargetCfmPerDiffuser)));
                        var supGrid = ComputeRoomOrCorridorSupplyGrid(rm, targetDiffs, levelCols);
                        double cfmEach = roomCfm / Math.Max(1, supGrid.Points.Count);

                        var roomSupNodes = new List<PlacedAirTerminalNode>();
                        foreach (var pt in supGrid.Points)
                        {
                            XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            Element termEl = PlaceMatchedSupplyOrReturnTerminal(
                                doc, floorView, lvl, tPt, supGrid.DominantAngleRad, isReturn: false, cfmEach,
                                $"{supPfx}-{fp.LevelName}-{report.TerminalsPlaced + 1:000}",
                                $"{(isChwFcu ? "CHW FCU" : "DS")} Supply | {rm.RoomName} | {trPerUnit:0.#}TR | {cfmEach:0} CFM",
                                report.RunTag, profile, rmOpts);
                            if (termEl != null)
                            {
                                report.TerminalsPlaced++;
                                Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(termEl, Domain.DomainHvac);
                                roomSupNodes.Add(new PlacedAirTerminalNode { PtMm = pt, CeilZMm = ceilZMm, Cfm = cfmEach, RoomTag = rm.RoomName, Element = termEl, DuctConnector = dConn, TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                            }
                        }

                        var sortedAll = (runAlongX ? roomSupNodes.OrderBy(n0 => n0.PtMm.X).ThenBy(n0 => n0.PtMm.Y) : roomSupNodes.OrderBy(n0 => n0.PtMm.Y).ThenBy(n0 => n0.PtMm.X)).ToList();
                        var unitGroups = PartitionDiffusersIntoUnitZones(sortedAll, Math.Min(unitCount, Math.Max(1, sortedAll.Count)));
                        var placedFcus = new List<(Element FcuEl, double UnitXMm, double UnitYMm, bool AlongX, List<PlacedAirTerminalNode> ZoneSupNodes)>();

                        for (int u = 0; u < unitGroups.Count; u++)
                        {
                            var zn = unitGroups[u];
                            if (zn.Count == 0) continue;
                            double zMinX = zn.Min(n0 => n0.PtMm.X), zMaxX = zn.Max(n0 => n0.PtMm.X);
                            double zMinY = zn.Min(n0 => n0.PtMm.Y), zMaxY = zn.Max(n0 => n0.PtMm.Y);
                            bool zAlongX = (unitGroups.Count == 1) ? runAlongX : ((zMaxX - zMinX) >= (zMaxY - zMinY));
                            MepPt2D pref = zAlongX
                                ? new MepPt2D(Math.Max(minX + 750.0, zMinX - 850.0), (zMinY + zMaxY) * 0.5)
                                : new MepPt2D((zMinX + zMaxX) * 0.5, Math.Max(minY + 750.0, zMinY - 850.0));
                            MepPt2D safePt = EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, pref, 680.0);

                            StandardMepFamilyKind uKind = isChwFcu ? StandardMepFamilyKind.ChilledWaterFcu : StandardMepFamilyKind.DuctedSplitUnit;
                            string uMap = isChwFcu ? "" : profile.DuctedSplitUnitFamily;
                            string uTag = $"{(isChwFcu ? "FCU" : "DS")}-{fp.LevelName}-{report.DuctedSplitUnitsPlaced + 1:00}";
                            Element fcuEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, uKind, uMap,
                                new XYZ(RevitUnitHelper.MmToFeet(safePt.X), RevitUnitHelper.MmToFeet(safePt.Y), unitZFt),
                                lvl, zAlongX ? 0.0 : (Math.PI * 0.5), uTag,
                                $"{(isChwFcu ? "Chilled Water FCU" : "Ducted Split")} ({u + 1}/{unitGroups.Count}) | {rm.RoomName} | {trPerUnit:0.#} TR",
                                report.RunTag, draw2DSymbol: false);
                            if (fcuEl != null) report.DuctedSplitUnitsPlaced++;
                            placedFcus.Add((fcuEl, safePt.X, safePt.Y, zAlongX, zn));

                            BuildDuctedSplitSupplyTreeWithShortFlex(
                                doc, lvl, ductType.Id, supSys.Id, flexType,
                                fcuEl, rm.OuterBoundary, safePt.X, safePt.Y, unitZFt, zAlongX,
                                zn, profile, rmOpts, fp.LevelName, report.RunTag, report);
                        }

                        if (opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct || opts.ReturnMode == HvacReturnMode.CeilingReturnDucted)
                        {
                            var usedRetPts = new List<MepPt2D>();
                            foreach (var fcu in placedFcus)
                            {
                                double zCfm = Math.Max(150.0, fcu.ZoneSupNodes.Sum(n0 => n0.Cfm));
                                int zRetCnt = Math.Max(1, (int)Math.Ceiling(zCfm / Math.Max(300.0, opts.TargetCfmPerDiffuser * 1.45)));
                                double rCfmEach = zCfm / zRetCnt;
                                var zRetPts = ComputeDuctedSplitZoneReturnPoints(rm, fcu.UnitXMm, fcu.UnitYMm, fcu.AlongX, fcu.ZoneSupNodes, supGrid.Points, usedRetPts, zRetCnt, levelCols);
                                var fcuRetNodes = new List<PlacedAirTerminalNode>();

                                foreach (var rpt in zRetPts)
                                {
                                    usedRetPts.Add(rpt);
                                    XYZ rXyz = new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                                    Element rEl = PlaceMatchedSupplyOrReturnTerminal(
                                        doc, floorView, lvl, rXyz, fcu.AlongX ? 0.0 : (Math.PI * 0.5), isReturn: true, rCfmEach,
                                        $"{retPfx}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                        $"{(isChwFcu ? "FCU" : "DS")} Return | {rm.RoomName} | {rCfmEach:0} CFM",
                                        report.RunTag, profile, rmOpts);
                                    if (rEl != null)
                                    {
                                        report.ReturnGrillesPlaced++;
                                        Connector rConn = MepNetworkConnectivityHelper.GetPrimaryConnector(rEl, Domain.DomainHvac);
                                        fcuRetNodes.Add(new PlacedAirTerminalNode { PtMm = rpt, CeilZMm = ceilZMm, Cfm = rCfmEach, RoomTag = rm.RoomName, Element = rEl, DuctConnector = rConn, TopConnectXyz = rConn != null ? rConn.Origin : (rXyz + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                                    }
                                }
                                if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted && fcuRetNodes.Count > 0 && retSys != null)
                                    BuildDuctedSplitReturnDuctForRoom(doc, lvl, ductType.Id, retSys.Id, flexType, fcu.FcuEl, fcu.UnitXMm, fcu.UnitYMm, unitZFt, fcu.AlongX, fcuRetNodes, rmOpts, report.RunTag, report, rm.OuterBoundary);
                            }
                        }
                    }
                    else if (rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit)
                    {
                        EngineeringCodeCore.SplitWallAcLoad(Math.Max(1.0, roomTr), Math.Max(1.5, opts.MaxTrPerWallSplitUnit), out int uCount, out double trEach);
                        if (uCount <= 0) continue;

                        var polyPts = rm.OuterBoundary.Points;
                        MepPt2D bestA = polyPts[0], bestB = polyPts[1];
                        double bestLen = 0.0;
                        for (int i = 0; i < polyPts.Count; i++)
                        {
                            var a = polyPts[i]; var b = polyPts[(i + 1) % polyPts.Count];
                            double ln = a.DistanceTo(b);
                            var mid = new MepPt2D((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                            bool hasDoor = levelDoors.Any(d0 => d0.LocationMm.To2D().DistanceTo(mid) < 1200.0);
                            double sc = hasDoor ? (ln * 0.45) : ln;
                            if (sc > bestLen) { bestLen = sc; bestA = a; bestB = b; }
                        }
                        double sLen = Math.Max(100.0, bestA.DistanceTo(bestB));
                        double dx = (bestB.X - bestA.X) / sLen, dy = (bestB.Y - bestA.Y) / sLen;
                        var n1 = new MepPt2D(-dy, dx);
                        var n2 = new MepPt2D(dy, -dx);
                        var sm = new MepPt2D((bestA.X + bestB.X) * 0.5, (bestA.Y + bestB.Y) * 0.5);
                        var inward = rm.OuterBoundary.ContainsPoint(new MepPt2D(sm.X + n1.X * 200.0, sm.Y + n1.Y * 200.0)) ? n1 : n2;
                        double iduRot = Math.Atan2(dy, dx);
                        double iduZFt = RevitUnitHelper.MmToFeet(floorZMm + Math.Min(2350.0, rm.CeilingHeightMm - 380.0));

                        for (int u = 0; u < uCount; u++)
                        {
                            double frac = (u + 0.5) / uCount;
                            var iduPtMm = new MepPt2D(bestA.X + frac * (bestB.X - bestA.X) + inward.X * 140.0, bestA.Y + frac * (bestB.Y - bestA.Y) + inward.Y * 140.0);
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.WallSplitIndoorUnit, "",
                                new XYZ(RevitUnitHelper.MmToFeet(iduPtMm.X), RevitUnitHelper.MmToFeet(iduPtMm.Y), iduZFt),
                                lvl, iduRot, $"AC-{fp.LevelName}-{report.WallSplitIndoorUnitsPlaced + 1:00}",
                                $"Wall Split IDU {trEach:0.#} TR ({u + 1}/{uCount}) | {rm.RoomName}", report.RunTag) != null)
                                report.WallSplitIndoorUnitsPlaced++;

                            MepPt2D oduPtMm = PickNearestExteriorOduPoint(iduPtMm, bMinX, bMinY, bMaxX, bMaxY, placedOduPtsMm, out double oduRot);
                            placedOduPtsMm.Add(oduPtMm);
                            if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                doc, floorView, StandardMepFamilyKind.WallSplitOutdoorUnit, "",
                                new XYZ(RevitUnitHelper.MmToFeet(oduPtMm.X), RevitUnitHelper.MmToFeet(oduPtMm.Y), RevitUnitHelper.MmToFeet(floorZMm + 250.0)),
                                lvl, oduRot, $"ODU-{fp.LevelName}-{report.WallSplitOutdoorUnitsPlaced + 1:00}",
                                $"Wall Split ODU {trEach:0.#} TR | {rm.RoomName}", report.RunTag) != null)
                                report.WallSplitOutdoorUnitsPlaced++;
                        }
                    }
                }

                // Central AHU Supply & Return Trees for any CentralAHU rooms on this floor
                if (ahuSupTerms.Count > 0)
                {
                    double esp = BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, supSys.Id, flexType,
                        ahuOrRiserPtFeet, ductZFt, ahuSupTerms, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: false, fp.LevelName, report);
                    if (esp > worstEsp) worstEsp = esp;
                }

                XYZ retAnchor = ahuOrRiserPtFeet + new XYZ(0.0, RevitUnitHelper.MmToFeet(1100.0), 0.0);
                double retDuctZFt = ductZFt + RevitUnitHelper.MmToFeet(Math.Max(420.0, opts.MaxDuctHeightMm + 80.0));
                if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted && ahuRetTerms.Count > 0 && retSys != null)
                {
                    BuildConnectedThreeLevelDuctTree(
                        doc, floorView, lvl, ductType, retSys.Id, flexType,
                        retAnchor, retDuctZFt, ahuRetTerms, fireWalls, placedFsdPtsMm,
                        profile, opts, isSmoke: false, fp.LevelName + "-RET", report, subMainXOffsetMm: 950.0);
                }

                if (runSession != null && runSession.ByLevelId.TryGetValue(fp.LevelElementId, out DedicatedFloorOutput outSh) && !string.IsNullOrEmpty(outSh.SheetNumber))
                    report.CreatedSheets.Add($"{outSh.SheetNumber} — {outSh.SheetName}");
            }

            report.EstimatedEspPa = worstEsp > 0 ? worstEsp : 85.0;
            return report;
        }

        private static Hvac3DOptions CloneOptsForDiffuser(Hvac3DOptions src, bool useSlot)
        {
            return new Hvac3DOptions
            {
                SystemArchitecture = src.SystemArchitecture,
                ReturnMode = src.ReturnMode,
                LoadSizingMode = src.LoadSizingMode,
                CoolingSafetyPercent = src.CoolingSafetyPercent,
                CfmPerTon = src.CfmPerTon,
                DiffuserKind = useSlot ? SupplyDiffuserKind.LinearSlotWithPlenum : SupplyDiffuserKind.Square60x60,
                SlotSizeOption = src.SlotSizeOption,
                MaxTrPerDuctedSplitUnit = src.MaxTrPerDuctedSplitUnit,
                MaxTrPerWallSplitUnit = src.MaxTrPerWallSplitUnit,
                MaxFlexLengthM = src.MaxFlexLengthM,
                UseThreeLevelTreeDistribution = src.UseThreeLevelTreeDistribution,
                SubMainSpacingM = src.SubMainSpacingM,
                MaxMainVelocityMs = src.MaxMainVelocityMs,
                MaxDuctHeightMm = src.MaxDuctHeightMm,
                MaxDuctWidthMm = src.MaxDuctWidthMm,
                MaxAspectRatio = src.MaxAspectRatio,
                AutoInsertFsdAtFireWalls = src.AutoInsertFsdAtFireWalls,
                PlaceVolumeControlDamper = src.PlaceVolumeControlDamper,
                TerminalConnection = src.TerminalConnection,
                TargetCfmPerDiffuser = src.TargetCfmPerDiffuser,
                DuctClearanceAboveCeilingMm = src.DuctClearanceAboveCeilingMm,
                LowReturnMountingHeightMm = src.LowReturnMountingHeightMm
            };
        }

        internal static DuctType ResolveDuctType(Document doc, string preferredName)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>().ToList();
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(x0 => x0.Shape == ConnectorProfileType.Rectangular) ?? all.FirstOrDefault();
        }

        internal static MechanicalSystemType ResolveMechSystemType(
            Document doc, string preferredName, MEPSystemClassification cls, params string[] keywords)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<MechanicalSystemType>().ToList();
            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = all.FirstOrDefault(x0 => string.Equals(x0.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            foreach (string kw in keywords)
            {
                var hit = all.FirstOrDefault(x0 => x0.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                if (hit != null) return hit;
            }
            return all.FirstOrDefault(x0 => x0.SystemClassification == cls) ?? all.FirstOrDefault();
        }
    }
}
