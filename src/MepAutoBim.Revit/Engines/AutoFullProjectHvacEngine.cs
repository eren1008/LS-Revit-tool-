using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class FullProjectHvacOptions
    {
        public long RoofLevelElementId { get; set; } = -1L; // -1 = Auto-detect Roof or Highest Level + 4.0m
        public FullProjectAhuStrategy AhuStrategy { get; set; } = FullProjectAhuStrategy.VerticalZoneRisers;
        public double MaxCfmPerAhu { get; set; } = 40000.0; // 30,000 / 40,000 / 50,000 CFM per AHU
        public double MaxTonsPerChiller { get; set; } = 150.0;
        public bool IncludeStandbyChillerAndPumpN1 { get; set; } = true;
        public bool BuildRoofChilledWaterPiping { get; set; } = true;
        public bool PlaceOutdoorUnitsOnRoof { get; set; } = true;
        public HvacReturnMode ReturnMode { get; set; } = HvacReturnMode.CeilingReturnDucted;
        public HvacLoadSizingMode LoadSizingMode { get; set; } = HvacLoadSizingMode.AutoTrByOccupancyPlus25Pct;
        public LinearSlotSizeOption SlotSizeOption { get; set; } = LinearSlotSizeOption.AutoByCfm;
        public double MaxTrPerDuctedSplitUnit { get; set; } = 10.0;
        public double MaxFlexLengthM { get; set; } = 1.5;
        public double MaxMainVelocityMs { get; set; } = 6.5;
        public double MaxDuctHeightMm { get; set; } = 400.0;
        public bool PlaceVolumeControlDamper { get; set; } = true;
        public bool AutoInsertFsdAtFireWalls { get; set; } = true;
        public bool ExportHtmlReport { get; set; } = true;
    }

    public class FullProjectRoomScheduleRow
    {
        public string LevelName { get; set; } = "";
        public string RoomName { get; set; } = "";
        public double AreaM2 { get; set; }
        public string ActivityName { get; set; } = "";
        public RoomHvacSystemKind SystemKind { get; set; }
        public double CoolingTons { get; set; }
        public double DesignCfm { get; set; }
        public string DiffuserTypeLabel { get; set; } = "";
        public int SupplyDiffuserQty { get; set; }
        public int ReturnGrilleQty { get; set; }
        public int RoomUnitsQty { get; set; }
        public string AssignedEquipmentOrRiser { get; set; } = "";
    }

    public class FullProjectAhuClusterSummary
    {
        public string AhuTag { get; set; } = "";
        public string ZoneLabel { get; set; } = "";
        public string FloorsServedText { get; set; } = "";
        public int RoomsServed { get; set; }
        public double TotalCfm { get; set; }
        public double TotalTons { get; set; }
        public double ChilledWaterGpm { get; set; }
        public double ChwBranchPipeDnMm { get; set; }
        public double SupplyRiserWMm { get; set; }
        public double SupplyRiserHMm { get; set; }
        public double ReturnRiserWMm { get; set; }
        public double ReturnRiserHMm { get; set; }
        public double ShaftXMm { get; set; }
        public double ShaftYMm { get; set; }
    }

    public class FullProjectHvacReport
    {
        public string RunTag { get; set; } = "";
        public string RoofLevelName { get; set; } = "";
        public int ConditionedFloorsCount { get; set; }
        public int TotalRoomsProcessed { get; set; }
        public int CentralAhuRoomsCount { get; set; }
        public int ChwFcuRoomsCount { get; set; }
        public int DuctedSplitRoomsCount { get; set; }
        public int WallSplitRoomsCount { get; set; }

        public int ActiveChillersCount { get; set; }
        public int StandbyChillersCount { get; set; }
        public double TonsPerChiller { get; set; }
        public int ChwPumpsPlaced { get; set; }
        public double TotalChwGpm { get; set; }
        public double MainChwHeaderDnMm { get; set; }
        public int ChwPipesCreated { get; set; }
        public int ChwFittingsCreated { get; set; }

        public int RoofAhusPlaced { get; set; }
        public int VerticalRisersBuilt { get; set; }
        public int ChwFcuUnitsPlaced { get; set; }
        public int ChwRisersBuilt { get; set; }
        public int DuctedSplitIndoorUnits { get; set; }
        public int WallSplitIndoorUnits { get; set; }
        public int RoofOutdoorUnitsPlaced { get; set; }

        public int SupplyTerminalsPlaced { get; set; }
        public int ReturnGrillesPlaced { get; set; }
        public int DuctsCreated { get; set; }
        public int FlexDuctsCreated { get; set; }
        public int FittingsCreated { get; set; }
        public int VcdsPlaced { get; set; }
        public int FsdsPlaced { get; set; }

        public double TotalBuildingTons { get; set; }
        public double TotalAhuTons { get; set; }
        public double TotalChwFcuTons { get; set; }
        public double TotalChillerPlantTons => TotalAhuTons + TotalChwFcuTons;
        public double TotalBuildingCfm { get; set; }

        public string ExportedReportPath { get; set; } = "";
        public List<FullProjectAhuClusterSummary> AhuClusters { get; } = new List<FullProjectAhuClusterSummary>();
        public List<FullProjectRoomScheduleRow> RoomSchedule { get; } = new List<FullProjectRoomScheduleRow>();
        public List<string> Notes { get; } = new List<string>();
    }

    internal class AhuShaftPlan
    {
        public string AhuTag { get; set; } = "";
        public string ZoneLabel { get; set; } = "";
        public List<MepRoomModel> Rooms { get; } = new List<MepRoomModel>();
        public double TotalCfm { get; set; }
        public double TotalTons { get; set; }
        public double ShaftXMm { get; set; }
        public double ShaftYMm { get; set; }
        public double RoofAhuXMm { get; set; }
        public double RoofAhuYMm { get; set; }
        public Element PlacedAhuElement { get; set; }
        public XYZ ChwsCoilPtFt { get; set; }
        public XYZ ChwrCoilPtFt { get; set; }
        public double ChwGpm { get; set; }
        public double ChwDnMm { get; set; }
        public double TopSupRiserWMm { get; set; }
        public double TopSupRiserHMm { get; set; }
        public double TopRetRiserWMm { get; set; }
        public double TopRetRiserHMm { get; set; }
        public Dictionary<long, Duct> SupplyRiserByLevel { get; } = new Dictionary<long, Duct>();
        public Dictionary<long, Duct> ReturnRiserByLevel { get; } = new Dictionary<long, Duct>();
    }

    internal class RoofOduOrder
    {
        public string Tag { get; set; } = "";
        public string SourceLabel { get; set; } = "";
        public double Tons { get; set; }
        public bool IsDuctedSplit { get; set; }
        public double FloorElevMm { get; set; }
        public MepPt2D IndoorPtMm { get; set; }
    }

    internal class PlacedChwFcuNode
    {
        public long LevelElementId { get; set; }
        public double FloorElevMm { get; set; }
        public double PipeZMm { get; set; }
        public double XMm { get; set; }
        public double YMm { get; set; }
        public double Tons { get; set; }
        public double Gpm { get; set; }
        public string FcuTag { get; set; } = "";
        public Element FcuElement { get; set; }
    }

    /// <summary>
    /// Full-Building Coordinated HVAC Engine (v3.0.0 — Chiller -> Pumps -> CHWS/CHWR Piping -> Roof AHUs
    /// -> Vertical Supply & Return Risers -> Multi-Floor Distribution -> Ducted Splits & Wall Splits -> Roof ODU Farm):
    /// • Supports mixed per-room HVAC systems on every floor (Central AHU + Ducted Split + Wall Split + Unconditioned)
    /// • Supports BOTH Vertical Zone Risers (Left/Center/Right capped at 30k/40k/50k CFM per AHU) AND Dedicated AHU per Floor!
    /// • Coordinates Roof Plant layout with zero clashes between Chillers, Pumps, CHW Headers, AHUs, Risers, and ODU Farm!
    /// </summary>
    public static class AutoFullProjectHvacEngine
    {
        public static FullProjectHvacReport BuildFullBuildingCoordinatedHvac(
            Document doc,
            IList<MepFloorPlanItem> selectedFloors,
            IList<MepRoomModel> masterEditedRooms,
            ArchScanResult scan,
            FullProjectHvacOptions opts,
            DedicatedRunSession runSession = null)
        {
            if (opts == null) opts = new FullProjectHvacOptions();
            var report = new FullProjectHvacReport
            {
                RunTag = runSession != null ? runSession.RunTag : "FP-DIRECT"
            };

            if (doc == null || selectedFloors == null || selectedFloors.Count == 0)
            {
                report.Notes.Add("No floors selected in the Arch tab.");
                return report;
            }

            if (scan == null)
                scan = RevitArchScanner.ScanSelectedLevels(doc, selectedFloors);

            var profile = FamilyMappingProfile.LoadOrDefault();
            DuctType ductType = AutoHvacAndSmoke3DEngine.ResolveDuctType(doc, profile.HvacDuctTypeName);
            MechanicalSystemType supSys = AutoHvacAndSmoke3DEngine.ResolveMechSystemType(doc, profile.HvacSupplySystemName, MEPSystemClassification.SupplyAir, "supply", "fresh");
            MechanicalSystemType retSys = AutoHvacAndSmoke3DEngine.ResolveMechSystemType(doc, profile.HvacReturnSystemName, MEPSystemClassification.ReturnAir, "return", "exhaust") ?? supSys;
            FlexDuctType flexType = MepNetworkConnectivityHelper.ResolveRoundFlexDuctType(doc);

            if (ductType == null || supSys == null)
            {
                report.Notes.Add("No Rectangular DuctType or Supply MechanicalSystemType found in project.");
                return report;
            }

            AutoHvacAndSmoke3DEngine.EnsureHvacSystemTypeGraphics(doc, supSys, retSys, null);
            MepNetworkConnectivityHelper.EnsureBeveledTakeoffIfAvailable(doc, ductType);
            PipeType chwPipeType = MepNetworkConnectivityHelper.EnsureAllSizeChwPipeType(doc);
            PipingSystemType chwsSys = ResolveHydronicSystemType(doc, MEPSystemClassification.SupplyHydronic, "chilled", "supply", "hydronic");
            PipingSystemType chwrSys = ResolveHydronicSystemType(doc, MEPSystemClassification.ReturnHydronic, "chilled", "return", "hydronic") ?? chwsSys;

            // 1) Resolve Roof Level vs Conditioned Floors
            ResolveRoofAndConditionedFloors(doc, selectedFloors, opts.RoofLevelElementId,
                out Level roofLevel, out double roofElevMm, out List<MepFloorPlanItem> conditionedFloors);

            report.RoofLevelName = roofLevel != null ? roofLevel.Name : $"Virtual Roof ({roofElevMm / 1000.0:0.0} m)";
            report.ConditionedFloorsCount = conditionedFloors.Count;

            if (conditionedFloors.Count == 0)
            {
                report.Notes.Add("No conditioned floors found below the Roof level.");
                return report;
            }

            // 2) Apply user overrides from Master Room Schedule to every scanned room
            var ovMap = new Dictionary<long, MepRoomModel>();
            if (masterEditedRooms != null)
            {
                foreach (var er in masterEditedRooms)
                    ovMap[er.SourceElementId] = er;
            }

            var condLevelIds = new HashSet<long>(conditionedFloors.Select(f0 => f0.LevelElementId));
            var allCondRooms = scan.Rooms.Where(r0 => condLevelIds.Contains(r0.LevelElementId) && r0.OuterBoundary != null && r0.OuterBoundary.IsValid).ToList();

            var centralAhuRooms = new List<MepRoomModel>();
            var chwFcuRooms = new List<MepRoomModel>();
            var ductedSplitRooms = new List<MepRoomModel>();
            var wallSplitRooms = new List<MepRoomModel>();

            // Compute building plan footprint across all conditioned rooms
            double bMinX = double.MaxValue, bMinY = double.MaxValue, bMaxX = double.MinValue, bMaxY = double.MinValue;
            foreach (var rm in allCondRooms)
            {
                if (ovMap.TryGetValue(rm.SourceElementId, out MepRoomModel ov))
                {
                    rm.Activity = ov.Activity;
                    rm.SuggestedTr = ov.SuggestedTr;
                    rm.SuggestedAch = ov.SuggestedAch;
                    rm.UseTrSizing = ov.UseTrSizing;
                    rm.AssignedHvacSystem = ov.AssignedHvacSystem;
                    rm.AssignedDiffuserStyle = ov.AssignedDiffuserStyle;
                    rm.AssignedRiserZone = ov.AssignedRiserZone;
                    if (ov.UserEditedUnitCount) rm.DuctedSplitUnitCount = ov.DuctedSplitUnitCount;
                }

                rm.OuterBoundary.GetBounds(out double x1, out double y1, out double x2, out double y2);
                if (x1 < bMinX) bMinX = x1;
                if (y1 < bMinY) bMinY = y1;
                if (x2 > bMaxX) bMaxX = x2;
                if (y2 > bMaxY) bMaxY = y2;

                report.TotalRoomsProcessed++;
                if (rm.AssignedHvacSystem == RoomHvacSystemKind.CentralAHU) centralAhuRooms.Add(rm);
                else if (rm.AssignedHvacSystem == RoomHvacSystemKind.ChilledWaterFCU) chwFcuRooms.Add(rm);
                else if (rm.AssignedHvacSystem == RoomHvacSystemKind.DuctedSplit || rm.AssignedHvacSystem == RoomHvacSystemKind.ChilledWaterFCU) ductedSplitRooms.Add(rm);
                else if (rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit) wallSplitRooms.Add(rm);
            }

            if (bMaxX <= bMinX) { bMinX = 0; bMaxX = 20000; bMinY = 0; bMaxY = 15000; }

            report.CentralAhuRoomsCount = centralAhuRooms.Count;
            report.ChwFcuRoomsCount = chwFcuRooms.Count;
            report.DuctedSplitRoomsCount = ductedSplitRooms.Count;
            report.WallSplitRoomsCount = wallSplitRooms.Count;

            string runTag = report.RunTag;
            var roofOduOrders = new List<RoofOduOrder>();
            var subReportAccum = new Hvac3DReport { RunTag = runTag };

            // =====================================================================
            // 3) CLUSTER CENTRAL AHU ROOMS INTO VERTICAL RISER SHAFTS & ROOF AHUs
            //    (Vertical Zone Risers Left/Center/Right capped at 30k/40k/50k CFM
            //     OR Dedicated AHU per Floor!)
            // =====================================================================
            var ahuPlans = BuildAhuAndVerticalRiserClusters(
                centralAhuRooms, conditionedFloors, opts, bMinX, bMaxX, bMinY, bMaxY);

            // Level lookup map
            var levelById = new Dictionary<long, Level>();
            foreach (var fp in conditionedFloors)
            {
                if (doc.GetElement(RevitUnitHelper.MakeId(fp.LevelElementId)) is Level lv)
                    levelById[fp.LevelElementId] = lv;
            }
            Level roofHostLevel = roofLevel ?? levelById.Values.OrderByDescending(lv => lv.Elevation).FirstOrDefault();

            // =====================================================================
            // 4) BUILD VERTICAL SUPPLY & RETURN DUCT RISERS + MULTI-FLOOR BRANCHES
            // =====================================================================
            double roofDuctZMm = roofElevMm + 1150.0;
            double roofDuctZFt = RevitUnitHelper.MmToFeet(roofDuctZMm);

            int ahuDoneIdx = 0;
            foreach (var ahu in ahuPlans)
            {
                ahuDoneIdx++;
                MepStatusStrip.ReportRange($"Full HVAC: {ahu.AhuTag} Risers & Floors ({ahuDoneIdx}/{Math.Max(1, ahuPlans.Count)})...", ahuDoneIdx - 1, Math.Max(1, ahuPlans.Count), 14, 48);
                var servedFloors = conditionedFloors
                    .Where(f0 => ahu.Rooms.Any(r0 => r0.LevelElementId == f0.LevelElementId))
                    .OrderBy(f0 => f0.ElevationM)
                    .ToList();

                if (servedFloors.Count == 0) continue;

                // Supply Riser at (ShaftX, ShaftY), Return Riser cleanly offset 1050mm along Y so they NEVER collide!
                double supXMm = ahu.ShaftXMm;
                double supYMm = ahu.ShaftYMm;
                double retXMm = ahu.ShaftXMm;
                double retYMm = ahu.ShaftYMm + 1050.0;

                // Build Vertical Duct Riser segments cleanly stopping ABOVE each floor's horizontal trunk
                // so REAL 90° Elbows (lowest floor) and Tees (intermediate floors) connect with ZERO stabbing through!
                double retZClearMm = Math.Max(420.0, opts.MaxDuctHeightMm + 80.0);
                double cumulativeCfm = 0.0;
                var supRiserAboveByLevel = new Dictionary<long, Duct>();
                var supRiserBelowByLevel = new Dictionary<long, Duct>();
                var retRiserAboveByLevel = new Dictionary<long, Duct>();
                var retRiserBelowByLevel = new Dictionary<long, Duct>();
                var riserHalfWByLevel = new Dictionary<long, double>();
                Duct prevSupRiser = null;
                Duct prevRetRiser = null;

                for (int fi = 0; fi < servedFloors.Count; fi++)
                {
                    var fp = servedFloors[fi];
                    if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;

                    var flRooms = ahu.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                    double floorCfm = flRooms.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                    cumulativeCfm += floorCfm;

                    EngineeringCodeCore.SizeRectangularDuct(
                        Math.Max(200.0, cumulativeCfm), Math.Max(7.5, opts.MaxMainVelocityMs * 1.15), 1400.0, 800.0, 3.0,
                        out double rW, out double rH, out _, out _);

                    riserHalfWByLevel[fp.LevelElementId] = Math.Max(rW, rH) * 0.5;
                    double elbowGapZMm = Math.Max(280.0, (Math.Min(opts.MaxDuctHeightMm, 400.0) * 0.5) + 160.0);

                    double flZMm = fp.ElevationM * 1000.0;
                    double avgCeilH = flRooms.Count > 0 ? flRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                    double flSupDuctZMm = flZMm + avgCeilH + 620.0;
                    double flRetDuctZMm = flSupDuctZMm + retZClearMm;

                    double nextSupZMm;
                    double nextRetZMm;
                    if (fi < servedFloors.Count - 1)
                    {
                        var nextFp = servedFloors[fi + 1];
                        var nextRooms = ahu.Rooms.Where(r0 => r0.LevelElementId == nextFp.LevelElementId).ToList();
                        double nextCeilH = nextRooms.Count > 0 ? nextRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                        nextSupZMm = nextFp.ElevationM * 1000.0 + nextCeilH + 620.0;
                        nextRetZMm = nextSupZMm + retZClearMm;
                    }
                    else
                    {
                        nextSupZMm = roofDuctZMm;
                        nextRetZMm = roofDuctZMm;
                    }

                    // Supply Vertical Riser starts cleanly ABOVE flSupDuctZMm (NEVER pokes below horizontal duct!)
                    double supBotZMm = flSupDuctZMm + elbowGapZMm;
                    double supTopZMm = nextSupZMm - ((fi < servedFloors.Count - 1) ? elbowGapZMm : 260.0);
                    if (supTopZMm < supBotZMm + 400.0) supTopZMm = supBotZMm + 800.0;

                    XYZ sBot = new XYZ(RevitUnitHelper.MmToFeet(supXMm), RevitUnitHelper.MmToFeet(supYMm), RevitUnitHelper.MmToFeet(supBotZMm));
                    XYZ sTop = new XYZ(RevitUnitHelper.MmToFeet(supXMm), RevitUnitHelper.MmToFeet(supYMm), RevitUnitHelper.MmToFeet(supTopZMm));
                    Duct supSeg = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, supSys.Id, ductType.Id, lvl.Id, sBot, sTop, rW, rH, runTag, $"{ahu.AhuTag} Supply Riser ({cumulativeCfm:0} CFM)");
                    if (supSeg != null)
                    {
                        report.DuctsCreated++;
                        ahu.SupplyRiserByLevel[fp.LevelElementId] = supSeg;
                        supRiserAboveByLevel[fp.LevelElementId] = supSeg;
                        if (prevSupRiser != null) supRiserBelowByLevel[fp.LevelElementId] = prevSupRiser;
                        prevSupRiser = supSeg;
                    }

                    // Return Vertical Riser starts cleanly ABOVE flRetDuctZMm (exact return duct elevation!)
                    if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted || opts.ReturnMode == HvacReturnMode.LowReturnDucted)
                    {
                        double retBotZMm = flRetDuctZMm + elbowGapZMm;
                        double retTopZMm = nextRetZMm - ((fi < servedFloors.Count - 1) ? elbowGapZMm : 260.0);
                        if (retTopZMm < retBotZMm + 400.0) retTopZMm = retBotZMm + 800.0;

                        XYZ rBot = new XYZ(RevitUnitHelper.MmToFeet(retXMm), RevitUnitHelper.MmToFeet(retYMm), RevitUnitHelper.MmToFeet(retBotZMm));
                        XYZ rTop = new XYZ(RevitUnitHelper.MmToFeet(retXMm), RevitUnitHelper.MmToFeet(retYMm), RevitUnitHelper.MmToFeet(retTopZMm));
                        Duct retSeg = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, retSys.Id, ductType.Id, lvl.Id, rBot, rTop, rW, rH, runTag, $"{ahu.AhuTag} Return Riser ({cumulativeCfm:0} CFM)");
                        if (retSeg != null)
                        {
                            report.DuctsCreated++;
                            ahu.ReturnRiserByLevel[fp.LevelElementId] = retSeg;
                            retRiserAboveByLevel[fp.LevelElementId] = retSeg;
                            if (prevRetRiser != null) retRiserBelowByLevel[fp.LevelElementId] = prevRetRiser;
                            prevRetRiser = retSeg;
                        }
                    }

                    ahu.TopSupRiserWMm = rW;
                    ahu.TopSupRiserHMm = rH;
                    ahu.TopRetRiserWMm = rW;
                    ahu.TopRetRiserHMm = rH;
                }
                report.VerticalRisersBuilt++;

                // Horizontal floor-by-floor Supply & Return distribution anchored directly at this AHU's Riser Shaft!
                foreach (var fp in servedFloors)
                {
                    if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;
                    ViewPlan flView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                    OrthogonalRouterHelper.EnsureFineDetailOnProjectViews(doc, flView);

                    var flRooms = ahu.Rooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                    var levelWalls = scan.Walls.Where(w0 => w0.LevelElementId == fp.LevelElementId).ToList();
                    var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                    var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();
                    var fireWalls = levelWalls.Where(w0 => w0.IsFireRated).ToList();
                    var placedFsdPtsMm = new List<MepPt2D>();

                    double flZMm = fp.ElevationM * 1000.0;
                    double avgCeilH = flRooms.Count > 0 ? flRooms.Average(r0 => r0.CeilingHeightMm) : 3000.0;
                    double supZFt = RevitUnitHelper.MmToFeet(flZMm + avgCeilH + 620.0);
                    double retZFt = supZFt + RevitUnitHelper.MmToFeet(Math.Max(420.0, opts.MaxDuctHeightMm + 80.0));

                    var flSupTerms = new List<PlacedAirTerminalNode>();
                    var flRetTerms = new List<PlacedAirTerminalNode>();
                    var flLowRetNodes = new List<(MepPt2D WallPtMm, MepPt2D InwardDir, double Cfm, double LowZMm, string RoomName, Element GrilleEl)>();

                    foreach (var rm in flRooms)
                    {
                        double roomCfm = ComputeRoomCfmSafe(rm, opts, out double roomTr);
                        if (roomCfm < 40.0) continue;

                        bool roomUsesSlot = rm.AssignedDiffuserStyle != RoomDiffuserPreference.Square60x60;
                        var roomHvacOpts = BuildSubHvacOptions(opts, roomUsesSlot);
                        int targetDiffs = Math.Max(1, (int)Math.Ceiling(roomCfm / 450.0));
                        var grid = AutoHvacAndSmoke3DEngine.ComputeRoomOrCorridorSupplyGrid(rm, targetDiffs, levelCols);
                        int actualDiffs = Math.Max(1, grid.Points.Count);
                        double cfmEach = roomCfm / actualDiffs;
                        double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                        string supPfx = roomUsesSlot ? "LSD" : "SCD";
                        string retPfx = roomUsesSlot ? "LRD" : "RCD";

                        int rmSupPlaced = 0;
                        foreach (var pt in grid.Points)
                        {
                            XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                            Element el = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                                doc, flView, lvl, tPt, grid.DominantAngleRad, isReturn: false, cfmEach,
                                $"{supPfx}-{fp.LevelName}-{report.SupplyTerminalsPlaced + 1:000}",
                                $"{ahu.AhuTag} Supply | {rm.RoomName} | {roomTr:0.#}TR | {cfmEach:0} CFM",
                                runTag, profile, roomHvacOpts);
                            if (el != null)
                            {
                                report.SupplyTerminalsPlaced++;
                                rmSupPlaced++;
                                Connector dConn = MepNetworkConnectivityHelper.GetPrimaryConnector(el, Domain.DomainHvac);
                                flSupTerms.Add(new PlacedAirTerminalNode
                                {
                                    PtMm = pt, CeilZMm = ceilZMm, Cfm = cfmEach, RoomTag = rm.RoomName,
                                    Element = el, DuctConnector = dConn,
                                    TopConnectXyz = dConn != null ? dConn.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                                });
                            }
                        }

                        int rmRetPlaced = 0;
                        if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted || opts.ReturnMode == HvacReturnMode.FreeCeilingReturnNoDuct)
                        {
                            int retCnt = Math.Max(1, (int)Math.Ceiling(roomCfm / 560.0));
                            double retCfmEach = roomCfm / retCnt;
                            var retPts = AutoHvacAndSmoke3DEngine.ComputeStaggeredCeilingReturnPoints(rm, grid.Points, retCnt, levelCols);
                            foreach (var rpt in retPts)
                            {
                                XYZ rXyz = new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                                Element rEl = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                                    doc, flView, lvl, rXyz, grid.DominantAngleRad, isReturn: true, retCfmEach,
                                    $"{retPfx}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                    $"{ahu.AhuTag} Return | {rm.RoomName} | {retCfmEach:0} CFM",
                                    runTag, profile, roomHvacOpts);
                                if (rEl != null)
                                {
                                    report.ReturnGrillesPlaced++;
                                    rmRetPlaced++;
                                    Connector rConn = MepNetworkConnectivityHelper.GetPrimaryConnector(rEl, Domain.DomainHvac);
                                    flRetTerms.Add(new PlacedAirTerminalNode
                                    {
                                        PtMm = rpt, CeilZMm = ceilZMm, Cfm = retCfmEach, RoomTag = rm.RoomName,
                                        Element = rEl, DuctConnector = rConn,
                                        TopConnectXyz = rConn != null ? rConn.Origin : (rXyz + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0)))
                                    });
                                }
                            }
                        }
                        else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted)
                        {
                            if (AutoHvacAndSmoke3DEngine.TryPickLowReturnWallPoint(rm, levelWalls, levelDoors, out MepPt2D wPt, out MepPt2D inDir, out double gRot))
                            {
                                double lowZMm = flZMm + 350.0;
                                XYZ lXyz = new XYZ(RevitUnitHelper.MmToFeet(wPt.X), RevitUnitHelper.MmToFeet(wPt.Y), RevitUnitHelper.MmToFeet(lowZMm));
                                Element lEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                                    doc, flView, StandardMepFamilyKind.LowReturnGrille, profile.LowReturnGrilleFamily,
                                    lXyz, lvl, gRot, $"LRG-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                                    $"{ahu.AhuTag} Low Return @ 350mm | {rm.RoomName} | {roomCfm:0} CFM", runTag, flowCfm: roomCfm);
                                if (lEl != null)
                                {
                                    report.ReturnGrillesPlaced++;
                                    rmRetPlaced++;
                                    flLowRetNodes.Add((wPt, inDir, roomCfm, lowZMm, rm.RoomName, lEl));
                                }
                            }
                        }

                        report.TotalBuildingTons += roomTr;
                        report.TotalAhuTons += roomTr;
                        report.TotalBuildingCfm += roomCfm;
                        report.RoomSchedule.Add(new FullProjectRoomScheduleRow
                        {
                            LevelName = fp.LevelName,
                            RoomName = rm.RoomName,
                            AreaM2 = rm.AreaM2,
                            ActivityName = rm.Activity.ToString(),
                            SystemKind = RoomHvacSystemKind.CentralAHU,
                            CoolingTons = roomTr,
                            DesignCfm = roomCfm,
                            DiffuserTypeLabel = roomUsesSlot ? "Linear Slot + Plenum" : "Square 600x600",
                            SupplyDiffuserQty = rmSupPlaced,
                            ReturnGrilleQty = rmRetPlaced,
                            RoomUnitsQty = 0,
                            AssignedEquipmentOrRiser = $"{ahu.AhuTag} ({ahu.ZoneLabel})"
                        });
                    }

                    bool floorDominantSlot = flRooms.Count(r0 => r0.AssignedDiffuserStyle != RoomDiffuserPreference.Square60x60) >= (flRooms.Count / 2.0);
                    var flTreeOpts = BuildSubHvacOptions(opts, floorDominantSlot);

                    double riserClrMm = riserHalfWByLevel.TryGetValue(fp.LevelElementId, out double rhW) ? (rhW + 190.0) : 450.0;

                    // Supply Tree anchored at this AHU's Supply Riser + REAL 90° Elbow / Vertical Riser Tee!
                    if (flSupTerms.Count > 0)
                    {
                        XYZ supAnchor = new XYZ(RevitUnitHelper.MmToFeet(supXMm), RevitUnitHelper.MmToFeet(supYMm), supZFt);
                        var supEntries = new List<Duct>();
                        AutoHvacAndSmoke3DEngine.BuildConnectedThreeLevelDuctTree(
                            doc, flView, lvl, ductType, supSys.Id, flexType,
                            supAnchor, supZFt, flSupTerms, fireWalls, placedFsdPtsMm,
                            profile, flTreeOpts, isSmoke: false, $"{fp.LevelName}-{ahu.AhuTag}", subReportAccum,
                            subMainXOffsetMm: 0.0, outEntryTrunks: supEntries, riserClearanceMm: riserClrMm);

                        supRiserAboveByLevel.TryGetValue(fp.LevelElementId, out Duct supUp);
                        supRiserBelowByLevel.TryGetValue(fp.LevelElementId, out Duct supDn);
                        ConnectVerticalDuctRiserToFloorTrunks(doc, supUp, supDn, supEntries, supAnchor, report);
                    }

                    // Return Tree anchored at this AHU's Return Riser + REAL 90° Elbow / Vertical Riser Tee!
                    if (opts.ReturnMode == HvacReturnMode.CeilingReturnDucted && flRetTerms.Count > 0 && retSys != null)
                    {
                        XYZ retAnchor = new XYZ(RevitUnitHelper.MmToFeet(retXMm), RevitUnitHelper.MmToFeet(retYMm), retZFt);
                        var retEntries = new List<Duct>();
                        AutoHvacAndSmoke3DEngine.BuildConnectedThreeLevelDuctTree(
                            doc, flView, lvl, ductType, retSys.Id, flexType,
                            retAnchor, retZFt, flRetTerms, fireWalls, placedFsdPtsMm,
                            profile, flTreeOpts, isSmoke: false, $"{fp.LevelName}-{ahu.AhuTag}-RET", subReportAccum,
                            subMainXOffsetMm: 950.0, outEntryTrunks: retEntries, riserClearanceMm: riserClrMm);

                        retRiserAboveByLevel.TryGetValue(fp.LevelElementId, out Duct retUp);
                        retRiserBelowByLevel.TryGetValue(fp.LevelElementId, out Duct retDn);
                        ConnectVerticalDuctRiserToFloorTrunks(doc, retUp, retDn, retEntries, retAnchor, report);
                    }
                    else if (opts.ReturnMode == HvacReturnMode.LowReturnDucted && flLowRetNodes.Count > 0 && retSys != null)
                    {
                        var lowTops = new List<PlacedAirTerminalNode>();
                        foreach (var lr in flLowRetNodes)
                        {
                            EngineeringCodeCore.SizeRectangularDuct(Math.Max(100.0, lr.Cfm), opts.MaxMainVelocityMs * 0.65, 450.0, 250.0, 3.0, out double dW, out double dH, out _, out _);
                            double dx = lr.WallPtMm.X + lr.InwardDir.X * 160.0;
                            double dy = lr.WallPtMm.Y + lr.InwardDir.Y * 160.0;
                            XYZ dt = new XYZ(RevitUnitHelper.MmToFeet(dx), RevitUnitHelper.MmToFeet(dy), retZFt - RevitUnitHelper.MmToFeet(140.0));
                            XYZ db = new XYZ(RevitUnitHelper.MmToFeet(dx), RevitUnitHelper.MmToFeet(dy), RevitUnitHelper.MmToFeet(lr.LowZMm));
                            Duct vDrop = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, retSys.Id, ductType.Id, lvl.Id, dt, db, Math.Max(200.0, dW), Math.Max(150.0, dH), runTag, $"{ahu.AhuTag} Low-Ret Drop");
                            if (vDrop != null)
                            {
                                subReportAccum.DuctsCreated++;
                                Connector lc = MepNetworkConnectivityHelper.GetPrimaryConnector(lr.GrilleEl, Domain.DomainHvac);
                                if (lc != null) { doc.Regenerate(); MepNetworkConnectivityHelper.ConnectCurveToElementConnector(doc, vDrop, lc); }
                                lowTops.Add(new PlacedAirTerminalNode { PtMm = new MepPt2D(dx, dy), CeilZMm = RevitUnitHelper.FeetToMm(dt.Z), Cfm = lr.Cfm, RoomTag = lr.RoomName, Element = vDrop, DuctConnector = MepNetworkConnectivityHelper.GetUnusedConnectorNearest(vDrop, dt), TopConnectXyz = dt });
                            }
                        }
                        if (lowTops.Count > 0)
                        {
                            var lowOpts = BuildSubHvacOptions(opts, false);
                            lowOpts.TerminalConnection = TerminalConnectionMode.RigidDuct;
                            XYZ retAnchor = new XYZ(RevitUnitHelper.MmToFeet(retXMm), RevitUnitHelper.MmToFeet(retYMm), retZFt);
                            var lowRetEntries = new List<Duct>();
                            AutoHvacAndSmoke3DEngine.BuildConnectedThreeLevelDuctTree(
                                doc, flView, lvl, ductType, retSys.Id, flexType,
                                retAnchor, retZFt, lowTops, fireWalls, placedFsdPtsMm,
                                profile, lowOpts, isSmoke: false, $"{fp.LevelName}-{ahu.AhuTag}-LRET", subReportAccum,
                                subMainXOffsetMm: 950.0, outEntryTrunks: lowRetEntries, riserClearanceMm: riserClrMm);
                            retRiserAboveByLevel.TryGetValue(fp.LevelElementId, out Duct lRetUp);
                            retRiserBelowByLevel.TryGetValue(fp.LevelElementId, out Duct lRetDn);
                            ConnectVerticalDuctRiserToFloorTrunks(doc, lRetUp, lRetDn, lowRetEntries, retAnchor, report);
                        }
                    }
                }
            }

            // =====================================================================
            // 4B) PROCESS ALL CHILLED WATER FCU ROOMS (WATER-COOLED FCUs FED BY CHWS/CHWR RISERS FROM ROOF CHILLER!)
            // =====================================================================
            var placedChwFcus = new List<PlacedChwFcuNode>();
            int fcuFlIdx = 0;
            foreach (var fp in conditionedFloors)
            {
                fcuFlIdx++;
                if (chwFcuRooms.Count > 0)
                    MepStatusStrip.ReportRange($"Full HVAC: CHW FCUs & Risers — {fp.LevelName} ({fcuFlIdx}/{conditionedFloors.Count})...", fcuFlIdx - 1, conditionedFloors.Count, 50, 64);
                if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;
                ViewPlan flView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();

                foreach (var rm in chwFcuRooms.Where(r0 => r0.LevelElementId == fp.LevelElementId))
                {
                    double roomCfm = ComputeRoomCfmSafe(rm, opts, out double roomTr);
                    if (roomCfm < 120.0) continue;

                    bool roomUsesSlot = rm.AssignedDiffuserStyle != RoomDiffuserPreference.Square60x60;
                    var fcuOpts = BuildSubHvacOptions(opts, roomUsesSlot);
                    rm.OuterBoundary.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
                    bool runAlongX = (maxX - minX) >= (maxY - minY);
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                    double unitZMm = ceilZMm + 540.0;
                    double unitZFt = RevitUnitHelper.MmToFeet(unitZMm);

                    double capTr = Math.Max(2.5, Math.Min(8.0, opts.MaxTrPerDuctedSplitUnit));
                    int unitCount = rm.UserEditedUnitCount
                        ? Math.Max(1, rm.DuctedSplitUnitCount)
                        : Math.Max(1, (int)Math.Ceiling(Math.Max(0.5, roomTr) / capTr));
                    double trPerUnit = roomTr / unitCount;
                    double gpmPerUnit = EngineeringCodeCore.GetChilledWaterGpm(trPerUnit);

                    int targetDiffs = Math.Max(unitCount, (int)Math.Ceiling(roomCfm / 450.0));
                    var supGrid = AutoHvacAndSmoke3DEngine.ComputeRoomOrCorridorSupplyGrid(rm, targetDiffs, levelCols);
                    double cfmEach = roomCfm / Math.Max(1, supGrid.Points.Count);
                    string supPfx = roomUsesSlot ? "LSD" : "SCD";
                    string retPfx = roomUsesSlot ? "LRD" : "RCD";

                    var rmSupNodes = new List<PlacedAirTerminalNode>();
                    foreach (var pt in supGrid.Points)
                    {
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element el = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                            doc, flView, lvl, tPt, supGrid.DominantAngleRad, isReturn: false, cfmEach,
                            $"{supPfx}-{fp.LevelName}-{report.SupplyTerminalsPlaced + 1:000}",
                            $"CHW FCU Supply | {rm.RoomName} | {trPerUnit:0.#}TR | {cfmEach:0} CFM",
                            runTag, profile, fcuOpts);
                        if (el != null)
                        {
                            report.SupplyTerminalsPlaced++;
                            Connector dc = MepNetworkConnectivityHelper.GetPrimaryConnector(el, Domain.DomainHvac);
                            rmSupNodes.Add(new PlacedAirTerminalNode { PtMm = pt, CeilZMm = ceilZMm, Cfm = cfmEach, RoomTag = rm.RoomName, Element = el, DuctConnector = dc, TopConnectXyz = dc != null ? dc.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                        }
                    }

                    var sortedAll = (runAlongX ? rmSupNodes.OrderBy(n0 => n0.PtMm.X) : rmSupNodes.OrderBy(n0 => n0.PtMm.Y)).ToList();
                    var unitGroups = AutoHvacAndSmoke3DEngine.PartitionDiffusersIntoUnitZones(sortedAll, Math.Min(unitCount, Math.Max(1, sortedAll.Count)));
                    var fcuTags = new List<string>();

                    for (int u = 0; u < unitGroups.Count; u++)
                    {
                        var zn = unitGroups[u];
                        if (zn.Count == 0) continue;
                        double zMinX = zn.Min(n0 => n0.PtMm.X), zMaxX = zn.Max(n0 => n0.PtMm.X);
                        double zMinY = zn.Min(n0 => n0.PtMm.Y), zMaxY = zn.Max(n0 => n0.PtMm.Y);
                        bool zAlongX = (unitGroups.Count == 1) ? runAlongX : ((zMaxX - zMinX) >= (zMaxY - zMinY));
                        MepPt2D prefPt = zAlongX
                            ? new MepPt2D(Math.Max(minX + 750.0, zMinX - 850.0), (zMinY + zMaxY) * 0.5)
                            : new MepPt2D((zMinX + zMaxX) * 0.5, Math.Max(minY + 750.0, zMinY - 850.0));
                        MepPt2D safePt = EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, prefPt, 680.0);

                        report.ChwFcuUnitsPlaced++;
                        string fcuTag = $"FCU-{fp.LevelName}-{report.ChwFcuUnitsPlaced:00}";
                        fcuTags.Add(fcuTag);

                        Element fcuEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, flView, StandardMepFamilyKind.ChilledWaterFcu, "",
                            new XYZ(RevitUnitHelper.MmToFeet(safePt.X), RevitUnitHelper.MmToFeet(safePt.Y), unitZFt),
                            lvl, zAlongX ? 0.0 : (Math.PI * 0.5), fcuTag,
                            $"Chilled Water FCU ({u + 1}/{unitGroups.Count}) | {rm.RoomName} | {trPerUnit:0.#} TR | {gpmPerUnit:0.0} GPM CHW",
                            runTag, draw2DSymbol: false);

                        AutoHvacAndSmoke3DEngine.BuildDuctedSplitSupplyTreeWithShortFlex(
                            doc, lvl, ductType.Id, supSys.Id, flexType,
                            fcuEl, rm.OuterBoundary, safePt.X, safePt.Y, unitZFt, zAlongX,
                            zn, profile, fcuOpts, fp.LevelName, runTag, subReportAccum);

                        placedChwFcus.Add(new PlacedChwFcuNode
                        {
                            LevelElementId = fp.LevelElementId,
                            FloorElevMm = fp.ElevationM * 1000.0,
                            PipeZMm = unitZMm + 220.0,
                            XMm = safePt.X,
                            YMm = safePt.Y,
                            Tons = trPerUnit,
                            Gpm = gpmPerUnit,
                            FcuTag = fcuTag,
                            FcuElement = fcuEl
                        });
                    }

                    // Matched Return Grilles (Free Ceiling Return)
                    int retCnt = Math.Max(unitGroups.Count, (int)Math.Ceiling(roomCfm / 620.0));
                    var retPts = AutoHvacAndSmoke3DEngine.ComputeStaggeredCeilingReturnPoints(rm, supGrid.Points, retCnt, levelCols);
                    int rmRetPlaced = 0;
                    foreach (var rpt in retPts)
                    {
                        Element rEl = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                            doc, flView, lvl, new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm)),
                            supGrid.DominantAngleRad, isReturn: true, roomCfm / retCnt,
                            $"{retPfx}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                            $"CHW FCU Return | {rm.RoomName}", runTag, profile, fcuOpts);
                        if (rEl != null) { report.ReturnGrillesPlaced++; rmRetPlaced++; }
                    }

                    report.TotalBuildingTons += roomTr;
                    report.TotalChwFcuTons += roomTr;
                    report.TotalBuildingCfm += roomCfm;
                    report.RoomSchedule.Add(new FullProjectRoomScheduleRow
                    {
                        LevelName = fp.LevelName,
                        RoomName = rm.RoomName,
                        AreaM2 = rm.AreaM2,
                        ActivityName = rm.Activity.ToString(),
                        SystemKind = RoomHvacSystemKind.ChilledWaterFCU,
                        CoolingTons = roomTr,
                        DesignCfm = roomCfm,
                        DiffuserTypeLabel = roomUsesSlot ? "Linear Slot + Plenum" : "Square 600x600",
                        SupplyDiffuserQty = rmSupNodes.Count,
                        ReturnGrilleQty = rmRetPlaced,
                        RoomUnitsQty = unitGroups.Count,
                        AssignedEquipmentOrRiser = string.Join(", ", fcuTags) + $" ({EngineeringCodeCore.GetChilledWaterGpm(roomTr):0.0} GPM CHW Riser)"
                    });
                }
            }

            // Build Vertical CHWS & CHWR Pipe Risers + Per-Floor Horizontal Piping connecting EVERY Chilled Water FCU up to the Roof Chiller Plant!
            XYZ fcuChwsRiserRoofPtFt = null;
            XYZ fcuChwrRiserRoofPtFt = null;
            double fcuTotalChwGpm = placedChwFcus.Sum(f0 => f0.Gpm);
            if (placedChwFcus.Count > 0 && chwPipeType != null && chwsSys != null && chwrSys != null)
            {
                BuildChilledWaterFcuRisersAndFloorPiping(
                    doc, levelById, conditionedFloors, roofElevMm,
                    chwPipeType.Id, chwsSys.Id, chwrSys.Id,
                    placedChwFcus, bMinX, bMaxX, bMinY, bMaxY,
                    runTag, report, out XYZ rSupRoof, out XYZ rRetRoof);
                fcuChwsRiserRoofPtFt = rSupRoof;
                fcuChwrRiserRoofPtFt = rRetRoof;
            }

            // =====================================================================
            // 5) PROCESS ALL DUCTED SPLIT ROOMS ACROSS ALL FLOORS (+ REGISTER ROOF ODUs!)
            // =====================================================================
            int dsFlIdx = 0;
            foreach (var fp in conditionedFloors)
            {
                dsFlIdx++;
                if (ductedSplitRooms.Count > 0)
                    MepStatusStrip.ReportRange($"Full HVAC: Ducted Splits — {fp.LevelName} ({dsFlIdx}/{conditionedFloors.Count})...", dsFlIdx - 1, conditionedFloors.Count, 65, 76);
                if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;
                ViewPlan flView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                var levelCols = scan.Columns.Select(c0 => c0.Footprint).ToList();

                foreach (var rm in ductedSplitRooms.Where(r0 => r0.LevelElementId == fp.LevelElementId))
                {
                    double roomCfm = ComputeRoomCfmSafe(rm, opts, out double roomTr);
                    if (roomCfm < 120.0) continue;

                    bool roomUsesSlot = rm.AssignedDiffuserStyle != RoomDiffuserPreference.Square60x60;
                    var dsOpts = BuildSubHvacOptions(opts, roomUsesSlot);
                    rm.OuterBoundary.GetBounds(out double minX, out double minY, out double maxX, out double maxY);
                    bool runAlongX = (maxX - minX) >= (maxY - minY);
                    double ceilZMm = rm.LevelElevationMm + rm.CeilingHeightMm;
                    double unitZFt = RevitUnitHelper.MmToFeet(ceilZMm + 540.0);

                    double capTr = Math.Max(2.5, opts.MaxTrPerDuctedSplitUnit);
                    int unitCount = rm.UserEditedUnitCount
                        ? Math.Max(1, rm.DuctedSplitUnitCount)
                        : Math.Max(1, (int)Math.Ceiling(Math.Max(0.5, roomTr) / capTr));
                    double trPerUnit = roomTr / unitCount;

                    int targetDiffs = Math.Max(unitCount, (int)Math.Ceiling(roomCfm / 450.0));
                    var supGrid = AutoHvacAndSmoke3DEngine.ComputeRoomOrCorridorSupplyGrid(rm, targetDiffs, levelCols);
                    double cfmEach = roomCfm / Math.Max(1, supGrid.Points.Count);
                    string supPfx = roomUsesSlot ? "LSD" : "SCD";
                    string retPfx = roomUsesSlot ? "LRD" : "RCD";

                    var rmSupNodes = new List<PlacedAirTerminalNode>();
                    foreach (var pt in supGrid.Points)
                    {
                        XYZ tPt = new XYZ(RevitUnitHelper.MmToFeet(pt.X), RevitUnitHelper.MmToFeet(pt.Y), RevitUnitHelper.MmToFeet(ceilZMm));
                        Element el = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                            doc, flView, lvl, tPt, supGrid.DominantAngleRad, isReturn: false, cfmEach,
                            $"{supPfx}-{fp.LevelName}-{report.SupplyTerminalsPlaced + 1:000}",
                            $"Ducted Split Supply | {rm.RoomName} | {trPerUnit:0.#}TR | {cfmEach:0} CFM",
                            runTag, profile, dsOpts);
                        if (el != null)
                        {
                            report.SupplyTerminalsPlaced++;
                            Connector dc = MepNetworkConnectivityHelper.GetPrimaryConnector(el, Domain.DomainHvac);
                            rmSupNodes.Add(new PlacedAirTerminalNode { PtMm = pt, CeilZMm = ceilZMm, Cfm = cfmEach, RoomTag = rm.RoomName, Element = el, DuctConnector = dc, TopConnectXyz = dc != null ? dc.Origin : (tPt + new XYZ(0, 0, RevitUnitHelper.MmToFeet(150.0))) });
                        }
                    }

                    var sortedAll = (runAlongX ? rmSupNodes.OrderBy(n0 => n0.PtMm.X) : rmSupNodes.OrderBy(n0 => n0.PtMm.Y)).ToList();
                    var unitGroups = AutoHvacAndSmoke3DEngine.PartitionDiffusersIntoUnitZones(sortedAll, Math.Min(unitCount, Math.Max(1, sortedAll.Count)));
                    var unitTags = new List<string>();

                    for (int u = 0; u < unitGroups.Count; u++)
                    {
                        var zn = unitGroups[u];
                        if (zn.Count == 0) continue;
                        double zMinX = zn.Min(n0 => n0.PtMm.X), zMaxX = zn.Max(n0 => n0.PtMm.X);
                        double zMinY = zn.Min(n0 => n0.PtMm.Y), zMaxY = zn.Max(n0 => n0.PtMm.Y);
                        bool zAlongX = (unitGroups.Count == 1) ? runAlongX : ((zMaxX - zMinX) >= (zMaxY - zMinY));
                        MepPt2D prefPt = zAlongX
                            ? new MepPt2D(Math.Max(minX + 750.0, zMinX - 850.0), (zMinY + zMaxY) * 0.5)
                            : new MepPt2D((zMinX + zMaxX) * 0.5, Math.Max(minY + 750.0, zMinY - 850.0));
                        MepPt2D safePt = EngineeringCodeCore.FindSafeInteriorPointInPolygon(rm.OuterBoundary, prefPt, 680.0);

                        report.DuctedSplitIndoorUnits++;
                        string dsTag = $"DS-{fp.LevelName}-{report.DuctedSplitIndoorUnits:00}";
                        unitTags.Add(dsTag);

                        Element fcuEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, flView, StandardMepFamilyKind.DuctedSplitUnit, profile.DuctedSplitUnitFamily,
                            new XYZ(RevitUnitHelper.MmToFeet(safePt.X), RevitUnitHelper.MmToFeet(safePt.Y), unitZFt),
                            lvl, zAlongX ? 0.0 : (Math.PI * 0.5), dsTag,
                            $"Ducted Split ({u + 1}/{unitGroups.Count}) | {rm.RoomName} | {trPerUnit:0.#} TR", runTag, draw2DSymbol: false);

                        AutoHvacAndSmoke3DEngine.BuildDuctedSplitSupplyTreeWithShortFlex(
                            doc, lvl, ductType.Id, supSys.Id, flexType,
                            fcuEl, rm.OuterBoundary, safePt.X, safePt.Y, unitZFt, zAlongX,
                            zn, profile, dsOpts, fp.LevelName, runTag, subReportAccum);

                        roofOduOrders.Add(new RoofOduOrder { Tag = $"ODU-{dsTag}", SourceLabel = $"{fp.LevelName} / {rm.RoomName}", Tons = trPerUnit, IsDuctedSplit = true, FloorElevMm = fp.ElevationM * 1000.0, IndoorPtMm = safePt });
                    }

                    // Matched Return Grilles (Free Ceiling Return for Ducted Split)
                    int retCnt = Math.Max(unitGroups.Count, (int)Math.Ceiling(roomCfm / 620.0));
                    var retPts = AutoHvacAndSmoke3DEngine.ComputeStaggeredCeilingReturnPoints(rm, supGrid.Points, retCnt, levelCols);
                    int rmRetPlaced = 0;
                    foreach (var rpt in retPts)
                    {
                        Element rEl = AutoHvacAndSmoke3DEngine.PlaceMatchedSupplyOrReturnTerminal(
                            doc, flView, lvl, new XYZ(RevitUnitHelper.MmToFeet(rpt.X), RevitUnitHelper.MmToFeet(rpt.Y), RevitUnitHelper.MmToFeet(ceilZMm)),
                            supGrid.DominantAngleRad, isReturn: true, roomCfm / retCnt,
                            $"{retPfx}-{fp.LevelName}-{report.ReturnGrillesPlaced + 1:000}",
                            $"DS Return | {rm.RoomName}", runTag, profile, dsOpts);
                        if (rEl != null) { report.ReturnGrillesPlaced++; rmRetPlaced++; }
                    }

                    report.TotalBuildingTons += roomTr;
                    report.TotalBuildingCfm += roomCfm;
                    report.RoomSchedule.Add(new FullProjectRoomScheduleRow
                    {
                        LevelName = fp.LevelName,
                        RoomName = rm.RoomName,
                        AreaM2 = rm.AreaM2,
                        ActivityName = rm.Activity.ToString(),
                        SystemKind = RoomHvacSystemKind.DuctedSplit,
                        CoolingTons = roomTr,
                        DesignCfm = roomCfm,
                        DiffuserTypeLabel = roomUsesSlot ? "Linear Slot + Plenum" : "Square 600x600",
                        SupplyDiffuserQty = rmSupNodes.Count,
                        ReturnGrilleQty = rmRetPlaced,
                        RoomUnitsQty = unitGroups.Count,
                        AssignedEquipmentOrRiser = string.Join(", ", unitTags) + " (ODU on Roof)"
                    });
                }
            }

            // =====================================================================
            // 6) PROCESS ALL WALL-MOUNTED SPLIT AC ROOMS (MAX 3.0 TR/UNIT + ROOF ODUs!)
            // =====================================================================
            int wsFlIdx = 0;
            foreach (var fp in conditionedFloors)
            {
                wsFlIdx++;
                if (wallSplitRooms.Count > 0)
                    MepStatusStrip.ReportRange($"Full HVAC: Wall Splits — {fp.LevelName} ({wsFlIdx}/{conditionedFloors.Count})...", wsFlIdx - 1, conditionedFloors.Count, 77, 83);
                if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;
                ViewPlan flView = runSession != null ? runSession.GetViewForLevel(fp.LevelElementId, doc.ActiveView as ViewPlan) : (doc.ActiveView as ViewPlan);
                var levelDoors = scan.Doors.Where(d0 => d0.LevelElementId == fp.LevelElementId).ToList();
                double flZMm = fp.ElevationM * 1000.0;

                foreach (var rm in wallSplitRooms.Where(r0 => r0.LevelElementId == fp.LevelElementId))
                {
                    ComputeRoomCfmSafe(rm, opts, out double roomTr);
                    EngineeringCodeCore.SplitWallAcLoad(Math.Max(1.0, roomTr), 3.0, out int uCount, out double trEach);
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
                    double iduZFt = RevitUnitHelper.MmToFeet(flZMm + Math.Min(2350.0, rm.CeilingHeightMm - 380.0));

                    var acTags = new List<string>();
                    for (int u = 0; u < uCount; u++)
                    {
                        double frac = (u + 0.5) / uCount;
                        var iduPtMm = new MepPt2D(bestA.X + frac * (bestB.X - bestA.X) + inward.X * 140.0, bestA.Y + frac * (bestB.Y - bestA.Y) + inward.Y * 140.0);
                        report.WallSplitIndoorUnits++;
                        string iduTag = $"AC-{fp.LevelName}-{report.WallSplitIndoorUnits:00}";
                        acTags.Add(iduTag);

                        BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                            doc, flView, StandardMepFamilyKind.WallSplitIndoorUnit, "",
                            new XYZ(RevitUnitHelper.MmToFeet(iduPtMm.X), RevitUnitHelper.MmToFeet(iduPtMm.Y), iduZFt),
                            lvl, iduRot, iduTag, $"Wall Split IDU {trEach:0.#} TR ({u + 1}/{uCount}) | {rm.RoomName}", runTag);

                        roofOduOrders.Add(new RoofOduOrder { Tag = $"ODU-{iduTag}", SourceLabel = $"{fp.LevelName} / {rm.RoomName}", Tons = trEach, IsDuctedSplit = false, FloorElevMm = fp.ElevationM * 1000.0, IndoorPtMm = iduPtMm });
                    }

                    double actualTons = uCount * trEach;
                    report.TotalBuildingTons += actualTons;
                    report.TotalBuildingCfm += actualTons * 400.0;
                    report.RoomSchedule.Add(new FullProjectRoomScheduleRow
                    {
                        LevelName = fp.LevelName,
                        RoomName = rm.RoomName,
                        AreaM2 = rm.AreaM2,
                        ActivityName = rm.Activity.ToString(),
                        SystemKind = RoomHvacSystemKind.WallSplit,
                        CoolingTons = actualTons,
                        DesignCfm = actualTons * 400.0,
                        DiffuserTypeLabel = "Wall Split (No Diffusers)",
                        SupplyDiffuserQty = 0,
                        ReturnGrilleQty = 0,
                        RoomUnitsQty = uCount,
                        AssignedEquipmentOrRiser = string.Join(", ", acTags) + $" ({trEach:0.#}TR each | ODU on Roof)"
                    });
                }
            }

            // =====================================================================
            // 7) FULLY COORDINATED ROOF PLANT (AHUs -> Risers + CHILLERS + PUMPS
            //    + CHWS/CHWR PIPING + ROOF ODU FARM!)
            // =====================================================================
            ViewPlan roofView = (roofLevel != null && runSession != null)
                ? runSession.GetViewForLevel(RevitUnitHelper.GetIdValue(roofLevel.Id), null)
                : null;

            if (roofHostLevel != null)
            {
                MepStatusStrip.Report("Full HVAC: Building Roof Chillers, Pumps, CHW Piping, AHUs & ODU Farm...", 85);
                BuildCoordinatedRoofPlant(
                    doc, roofView, roofHostLevel, roofElevMm,
                    ductType, supSys, retSys, chwPipeType, chwsSys, chwrSys,
                    ahuPlans, fcuChwsRiserRoofPtFt, fcuChwrRiserRoofPtFt, fcuTotalChwGpm,
                    roofOduOrders, bMinX, bMaxX, bMinY, bMaxY,
                    opts, runTag, report);
            }

            // Merge sub-report metrics
            report.DuctsCreated += subReportAccum.DuctsCreated;
            report.FlexDuctsCreated += subReportAccum.FlexDuctsCreated;
            report.FittingsCreated += subReportAccum.ElbowsCreated + subReportAccum.TransitionsCreated + subReportAccum.TeesOrTakeoffsCreated;
            report.VcdsPlaced += subReportAccum.VcdPlaced;
            report.FsdsPlaced += subReportAccum.FsdPlaced;

            // Populate AHU Cluster summaries
            foreach (var a in ahuPlans)
            {
                var flNames = conditionedFloors
                    .Where(f0 => a.Rooms.Any(r0 => r0.LevelElementId == f0.LevelElementId))
                    .Select(f0 => f0.LevelName)
                    .ToList();
                report.AhuClusters.Add(new FullProjectAhuClusterSummary
                {
                    AhuTag = a.AhuTag,
                    ZoneLabel = a.ZoneLabel,
                    FloorsServedText = string.Join(", ", flNames),
                    RoomsServed = a.Rooms.Count,
                    TotalCfm = a.TotalCfm,
                    TotalTons = a.TotalTons,
                    ChilledWaterGpm = a.ChwGpm,
                    ChwBranchPipeDnMm = a.ChwDnMm,
                    SupplyRiserWMm = a.TopSupRiserWMm,
                    SupplyRiserHMm = a.TopSupRiserHMm,
                    ReturnRiserWMm = a.TopRetRiserWMm,
                    ReturnRiserHMm = a.TopRetRiserHMm,
                    ShaftXMm = a.ShaftXMm,
                    ShaftYMm = a.ShaftYMm
                });
            }

            if (opts.ExportHtmlReport)
                report.ExportedReportPath = ExportFullProjectHtmlReport(report, openInBrowser: true);

            return report;
        }

        /// <summary>
        /// Connects a vertical Supply or Return Duct Riser cleanly to the horizontal floor Main Trunk(s):
        /// • Lowest floor (upperRiser only + 1 horizontal trunk) -> REAL 90° Revit Duct Elbow!
        /// • Lowest floor (upperRiser only + 2 opposing horizontal trunks) -> REAL Bullhead Duct Tee!
        /// • Intermediate floor (upperRiser + lowerRiser + 1 horizontal trunk) -> REAL Vertical Riser Duct Tee!
        /// • Intermediate floor (upperRiser + lowerRiser + 2 opposing trunks) -> REAL Duct Cross (or Tee + Take-Off fallback)!
        /// </summary>
        private static void ConnectVerticalDuctRiserToFloorTrunks(
            Document doc, Duct upperRiser, Duct lowerRiser, List<Duct> floorEntryTrunks, XYZ riserNodePt, FullProjectHvacReport report)
        {
            if (doc == null || floorEntryTrunks == null || floorEntryTrunks.Count == 0) return;
            try
            {
                doc.Regenerate();
                Duct t1 = floorEntryTrunks[0];
                Duct t2 = floorEntryTrunks.Count >= 2 ? floorEntryTrunks[1] : null;

                if (upperRiser != null && lowerRiser == null)
                {
                    // Bottom-most served floor: vertical riser terminates here -> 90° Elbow (1 side) or Tee (2 sides)!
                    if (t2 != null)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, t1, t2, upperRiser, riserNodePt))
                            report.FittingsCreated++;
                        else if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, upperRiser, t1, riserNodePt))
                            report.FittingsCreated++;
                    }
                    else
                    {
                        if (MepNetworkConnectivityHelper.TryConnectElbowAt(doc, upperRiser, t1, riserNodePt))
                            report.FittingsCreated++;
                        else if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, upperRiser, t1, riserNodePt))
                            report.FittingsCreated++;
                    }
                }
                else if (upperRiser != null && lowerRiser != null)
                {
                    // Intermediate floor: riser continues both up and down!
                    if (t2 != null)
                    {
                        if (MepNetworkConnectivityHelper.TryConnectCrossAt(doc, upperRiser, lowerRiser, t1, t2, riserNodePt))
                            report.FittingsCreated++;
                        else if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, upperRiser, lowerRiser, t1, riserNodePt))
                        {
                            report.FittingsCreated++;
                            doc.Regenerate();
                            if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, upperRiser, t2, riserNodePt))
                                report.FittingsCreated++;
                        }
                    }
                    else
                    {
                        if (MepNetworkConnectivityHelper.TryConnectTeeAt(doc, upperRiser, lowerRiser, t1, riserNodePt))
                            report.FittingsCreated++;
                        else
                        {
                            if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, lowerRiser, upperRiser, riserNodePt))
                                report.FittingsCreated++;
                            doc.Regenerate();
                            if (MepNetworkConnectivityHelper.TryConnectTakeoffAt(doc, upperRiser, t1, riserNodePt))
                                report.FittingsCreated++;
                        }
                    }
                }
            }
            catch { }
        }

        // =====================================================================
        // ROOF PLANT BUILDER: AHUs + Riser Hookups + Chillers + Pumps + CHW Piping + ODU Farm
        // =====================================================================
        private static void BuildCoordinatedRoofPlant(
            Document doc, ViewPlan roofView, Level roofHostLevel, double roofElevMm,
            DuctType ductType, MechanicalSystemType supSys, MechanicalSystemType retSys,
            PipeType chwPipeType, PipingSystemType chwsSys, PipingSystemType chwrSys,
            List<AhuShaftPlan> ahuPlans, XYZ fcuChwsRiserRoofPtFt, XYZ fcuChwrRiserRoofPtFt, double fcuTotalChwGpm,
            List<RoofOduOrder> roofOduOrders,
            double bMinX, double bMaxX, double bMinY, double bMaxY,
            FullProjectHvacOptions opts, string runTag, FullProjectHvacReport report)
        {
            double roofPadZFt = RevitUnitHelper.MmToFeet(roofElevMm + 150.0);
            double roofDuctZFt = RevitUnitHelper.MmToFeet(roofElevMm + 1150.0);
            double bSpanX = Math.Max(12000.0, bMaxX - bMinX);
            double bSpanY = Math.Max(10000.0, bMaxY - bMinY);

            // 1) PLACE ROOF AHUs ALIGNED WITH THEIR VERTICAL RISER SHAFTS & CONNECT SUPPLY/RETURN DUCTS DOWN INTO RISERS!
            double ahuRowYMm = bMinY + bSpanY * 0.42;
            var usedAhuXs = new List<double>();
            for (int i = 0; i < ahuPlans.Count; i++)
            {
                var ahu = ahuPlans[i];
                double ax = Math.Max(bMinX + 2400.0, Math.Min(bMaxX - 2400.0, ahu.ShaftXMm - 1800.0));
                while (usedAhuXs.Any(ux => Math.Abs(ux - ax) < 4600.0)) ax += 4600.0;
                usedAhuXs.Add(ax);

                double ay = Math.Max(bMinY + 2000.0, Math.Min(bMaxY - 4800.0, ahu.ShaftYMm));
                ahu.RoofAhuXMm = ax;
                ahu.RoofAhuYMm = ay;
                ahu.ChwGpm = EngineeringCodeCore.GetChilledWaterGpm(ahu.TotalTons);
                ahu.ChwDnMm = EngineeringCodeCore.GetChilledWaterPipeDnMm(ahu.ChwGpm);

                XYZ ahuPt = new XYZ(RevitUnitHelper.MmToFeet(ax), RevitUnitHelper.MmToFeet(ay), roofPadZFt);
                Element ahuEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                    doc, roofView, StandardMepFamilyKind.RoofAirHandlingUnit, "",
                    ahuPt, roofHostLevel, 0.0, ahu.AhuTag,
                    $"{ahu.AhuTag} ({ahu.ZoneLabel}) | {ahu.TotalCfm:0} CFM | {ahu.TotalTons:0.#} TR | {ahu.ChwGpm:0} GPM CHW",
                    runTag);
                if (ahuEl != null)
                {
                    report.RoofAhusPlaced++;
                    ahu.PlacedAhuElement = ahuEl;
                }

                // Store CHWS & CHWR coil connection points (+Y side of AHU)
                ahu.ChwsCoilPtFt = new XYZ(RevitUnitHelper.MmToFeet(ax + 220.0), RevitUnitHelper.MmToFeet(ay + 1100.0), RevitUnitHelper.MmToFeet(roofElevMm + 720.0));
                ahu.ChwrCoilPtFt = new XYZ(RevitUnitHelper.MmToFeet(ax - 220.0), RevitUnitHelper.MmToFeet(ay + 1100.0), RevitUnitHelper.MmToFeet(roofElevMm + 980.0));

                // Connect AHU Supply (+X collar) horizontally to top of Supply Vertical Riser + 90° Elbow!
                Duct topSupRiser = ahu.SupplyRiserByLevel.Values.LastOrDefault();
                if (topSupRiser != null)
                {
                    XYZ supCollarStart = new XYZ(RevitUnitHelper.MmToFeet(ax + 1950.0), RevitUnitHelper.MmToFeet(ay), roofDuctZFt);
                    XYZ supCorner = new XYZ(RevitUnitHelper.MmToFeet(ahu.ShaftXMm), RevitUnitHelper.MmToFeet(ay), roofDuctZFt);
                    XYZ supRiserTop = new XYZ(RevitUnitHelper.MmToFeet(ahu.ShaftXMm), RevitUnitHelper.MmToFeet(ahu.ShaftYMm), roofDuctZFt);

                    double rw = Math.Max(400.0, ahu.TopSupRiserWMm);
                    double rh = Math.Max(300.0, ahu.TopSupRiserHMm);
                    Duct d1 = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, supSys.Id, ductType.Id, roofHostLevel.Id, supCollarStart, supCorner, rw, rh, runTag, $"{ahu.AhuTag} Roof Supply X");
                    Duct d2 = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, supSys.Id, ductType.Id, roofHostLevel.Id, supCorner, supRiserTop, rw, rh, runTag, $"{ahu.AhuTag} Roof Supply Y");
                    if (d1 != null) report.DuctsCreated++;
                    if (d2 != null) report.DuctsCreated++;
                    doc.Regenerate();
                    if (d1 != null && d2 != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, d1, d2, supCorner)) report.FittingsCreated++;
                    Duct lastSup = d2 ?? d1;
                    if (lastSup != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, lastSup, topSupRiser, supRiserTop)) report.FittingsCreated++;
                }

                // Connect AHU Return (-X collar) horizontally to top of Return Vertical Riser + 90° Elbow!
                Duct topRetRiser = ahu.ReturnRiserByLevel.Values.LastOrDefault();
                if (topRetRiser != null && retSys != null)
                {
                    double retY = ahu.ShaftYMm + 1050.0;
                    XYZ retCollarStart = new XYZ(RevitUnitHelper.MmToFeet(ax - 1950.0), RevitUnitHelper.MmToFeet(ay), roofDuctZFt);
                    XYZ retMid = new XYZ(RevitUnitHelper.MmToFeet(ax - 1950.0), RevitUnitHelper.MmToFeet(retY), roofDuctZFt);
                    XYZ retRiserTop = new XYZ(RevitUnitHelper.MmToFeet(ahu.ShaftXMm), RevitUnitHelper.MmToFeet(retY), roofDuctZFt);

                    double rw = Math.Max(400.0, ahu.TopRetRiserWMm);
                    double rh = Math.Max(300.0, ahu.TopRetRiserHMm);
                    Duct r1 = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, retSys.Id, ductType.Id, roofHostLevel.Id, retCollarStart, retMid, rw, rh, runTag, $"{ahu.AhuTag} Roof Return Y");
                    Duct r2 = AutoHvacAndSmoke3DEngine.CreateRectDuctSafe(doc, retSys.Id, ductType.Id, roofHostLevel.Id, retMid, retRiserTop, rw, rh, runTag, $"{ahu.AhuTag} Roof Return X");
                    if (r1 != null) report.DuctsCreated++;
                    if (r2 != null) report.DuctsCreated++;
                    doc.Regenerate();
                    if (r1 != null && r2 != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, r1, r2, retMid)) report.FittingsCreated++;
                    Duct lastRet = r2 ?? r1;
                    if (lastRet != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, lastRet, topRetRiser, retRiserTop)) report.FittingsCreated++;
                }
            }

            // 2) CHILLER PLANT + CHILLED WATER PUMPS + CHWS/CHWR ROOF PIPING (Sizes for BOTH Roof AHUs AND Chilled Water FCUs!)
            if (report.TotalChillerPlantTons > 1.0)
            {
                EngineeringCodeCore.SizeChillerPlant(
                    report.TotalChillerPlantTons, opts.MaxTonsPerChiller, opts.IncludeStandbyChillerAndPumpN1,
                    out int activeCh, out int standbyCh, out double tonsPerCh);
                report.ActiveChillersCount = activeCh;
                report.StandbyChillersCount = standbyCh;
                report.TonsPerChiller = tonsPerCh;
                report.TotalChwGpm = EngineeringCodeCore.GetChilledWaterGpm(report.TotalChillerPlantTons);
                report.MainChwHeaderDnMm = EngineeringCodeCore.GetChilledWaterPipeDnMm(report.TotalChwGpm);

                int totalCh = activeCh + standbyCh;
                double maxAhuY = ahuPlans.Count > 0 ? ahuPlans.Max(a0 => a0.RoofAhuYMm) : (bMinY + bSpanY * 0.40);
                double chillerZoneYMm = Math.Max(bMaxY - 2600.0, maxAhuY + 4600.0);
                double chillerStartXMm = bMinX + 2600.0;

                var chillerChwsPtsFt = new List<XYZ>();
                var chillerChwrPtsFt = new List<XYZ>();

                for (int c = 0; c < totalCh; c++)
                {
                    double cx = chillerStartXMm + (c * 5200.0);
                    string role = c < activeCh ? "DUTY" : "STANDBY (N+1)";
                    XYZ chPt = new XYZ(RevitUnitHelper.MmToFeet(cx), RevitUnitHelper.MmToFeet(chillerZoneYMm), roofPadZFt);
                    BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, roofView, StandardMepFamilyKind.RoofChillerUnit, "",
                        chPt, roofHostLevel, 0.0, $"CH-{c + 1:00}",
                        $"Air-Cooled Chiller {tonsPerCh:0} TR ({role}) | {EngineeringCodeCore.GetChilledWaterGpm(tonsPerCh):0} GPM",
                        runTag);

                    chillerChwsPtsFt.Add(new XYZ(RevitUnitHelper.MmToFeet(cx + 2250.0), RevitUnitHelper.MmToFeet(chillerZoneYMm - 420.0), RevitUnitHelper.MmToFeet(roofElevMm + 720.0)));
                    chillerChwrPtsFt.Add(new XYZ(RevitUnitHelper.MmToFeet(cx + 2250.0), RevitUnitHelper.MmToFeet(chillerZoneYMm + 420.0), RevitUnitHelper.MmToFeet(roofElevMm + 980.0)));
                }

                // Place Chilled Water Pumps (Duty + N+1 Standby) beside Chiller Header
                int totalPumps = activeCh + (opts.IncludeStandbyChillerAndPumpN1 ? 1 : 0);
                double pumpBaseXMm = chillerStartXMm + (totalCh * 5200.0) + 1200.0;
                for (int p = 0; p < totalPumps; p++)
                {
                    double py = chillerZoneYMm - 600.0 + (p * 1350.0);
                    string pRole = p < activeCh ? "DUTY" : "STANDBY";
                    XYZ pPt = new XYZ(RevitUnitHelper.MmToFeet(pumpBaseXMm), RevitUnitHelper.MmToFeet(py), roofPadZFt);
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, roofView, StandardMepFamilyKind.ChilledWaterPump, "",
                        pPt, roofHostLevel, 0.0, $"CHWP-{p + 1:00}",
                        $"Chilled Water Pump ({pRole}) | {report.TotalChwGpm / Math.Max(1, activeCh):0} GPM", runTag) != null)
                        report.ChwPumpsPlaced++;
                }

                // Build Orthogonal 90° CHWS (Supply @ Z+720mm) & CHWR (Return @ Z+980mm) Roof Piping Headers & AHU Branches!
                if (opts.BuildRoofChilledWaterPiping && chwPipeType != null && chwsSys != null && chwrSys != null)
                {
                    BuildRoofChilledWaterHeaderAndBranches(
                        doc, roofHostLevel, chwPipeType.Id, chwsSys.Id,
                        chillerChwsPtsFt, ahuPlans, fcuChwsRiserRoofPtFt, fcuTotalChwGpm, isReturn: false,
                        report.MainChwHeaderDnMm, chillerZoneYMm - 1750.0, roofElevMm + 720.0, runTag, report);

                    BuildRoofChilledWaterHeaderAndBranches(
                        doc, roofHostLevel, chwPipeType.Id, chwrSys.Id,
                        chillerChwrPtsFt, ahuPlans, fcuChwrRiserRoofPtFt, fcuTotalChwGpm, isReturn: true,
                        report.MainChwHeaderDnMm, chillerZoneYMm - 2200.0, roofElevMm + 980.0, runTag, report);
                }
            }

            // 3) ROOF OUTDOOR UNITS FARM (ALL Ducted Split & Wall Split ODUs neatly arrayed with 1.2m service aisles!)
            if (opts.PlaceOutdoorUnitsOnRoof && roofOduOrders.Count > 0)
            {
                double oduZoneStartXMm = bMinX + 1800.0;
                double oduZoneStartYMm = bMinY + 1400.0;
                // Keep ODU Farm clear of AHUs if AHUs sit near south edge
                if (ahuPlans.Count > 0 && ahuPlans.Min(a0 => a0.RoofAhuYMm) < bMinY + 3600.0)
                    oduZoneStartYMm = bMinY - 2200.0;

                int maxCols = Math.Max(4, Math.Min(12, (int)Math.Floor(bSpanX / 1500.0)));
                for (int i = 0; i < roofOduOrders.Count; i++)
                {
                    var ord = roofOduOrders[i];
                    int col = i % maxCols;
                    int row = i / maxCols;
                    double ox = oduZoneStartXMm + (col * 1450.0);
                    double oy = oduZoneStartYMm + (row * 1650.0);

                    XYZ oduPt = new XYZ(RevitUnitHelper.MmToFeet(ox), RevitUnitHelper.MmToFeet(oy), roofPadZFt);
                    string kindLbl = ord.IsDuctedSplit ? "Ducted Split ODU" : "Wall Split ODU";
                    if (BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, roofView, StandardMepFamilyKind.WallSplitOutdoorUnit, "",
                        oduPt, roofHostLevel, 0.0, ord.Tag,
                        $"{kindLbl} {ord.Tons:0.#} TR -> {ord.SourceLabel} (Roof ODU Farm)", runTag) != null)
                        report.RoofOutdoorUnitsPlaced++;

                    // Coordinated vertical refrigerant pipe chase connecting each indoor Split/Ducted unit to its Roof ODU!
                    if (chwPipeType != null && chwsSys != null && roofElevMm > ord.FloorElevMm + 1500.0)
                    {
                        XYZ refBot = new XYZ(RevitUnitHelper.MmToFeet(ox), RevitUnitHelper.MmToFeet(oy), RevitUnitHelper.MmToFeet(ord.FloorElevMm + 2350.0));
                        XYZ refTop = new XYZ(RevitUnitHelper.MmToFeet(ox), RevitUnitHelper.MmToFeet(oy), RevitUnitHelper.MmToFeet(roofElevMm + 300.0));
                        Pipe refRiser = CreateChwPipeSafe(doc, chwsSys.Id, chwPipeType.Id, roofHostLevel.Id, refBot, refTop, 25.0, runTag, $"Refrigerant Chase -> {ord.Tag} ({ord.SourceLabel})");
                        if (refRiser != null) report.ChwPipesCreated++;
                    }
                }
            }
        }

        private static void BuildRoofChilledWaterHeaderAndBranches(
            Document doc, Level roofLvl, ElementId pipeTypeId, ElementId sysTypeId,
            List<XYZ> chillerPtsFt, List<AhuShaftPlan> ahuPlans, XYZ fcuRiserRoofPtFt, double fcuTotalGpm, bool isReturn,
            double mainHeaderDnMm, double headerYMm, double headerZMm, string runTag, FullProjectHvacReport report)
        {
            string sysLbl = isReturn ? "CHWR" : "CHWS";
            double hYFt = RevitUnitHelper.MmToFeet(headerYMm);
            double hZFt = RevitUnitHelper.MmToFeet(headerZMm);

            var allXFt = new List<double>();
            allXFt.AddRange(chillerPtsFt.Select(p0 => p0.X));
            allXFt.AddRange(ahuPlans.Select(a0 => (isReturn ? a0.ChwrCoilPtFt.X : a0.ChwsCoilPtFt.X)));
            if (fcuRiserRoofPtFt != null) allXFt.Add(fcuRiserRoofPtFt.X);
            if (allXFt.Count == 0) return;

            double minX = allXFt.Min();
            double maxX = allXFt.Max();
            if (maxX - minX < RevitUnitHelper.MmToFeet(300.0)) maxX = minX + RevitUnitHelper.MmToFeet(800.0);

            var headerSegs = new List<Pipe>();
            Pipe mainHeader = CreateChwPipeSafe(doc, sysTypeId, pipeTypeId, roofLvl.Id,
                new XYZ(minX, hYFt, hZFt), new XYZ(maxX, hYFt, hZFt),
                mainHeaderDnMm, runTag, $"Roof Main {sysLbl} Header DN{mainHeaderDnMm:0}");
            if (mainHeader == null) return;
            report.ChwPipesCreated++;
            headerSegs.Add(mainHeader);
            doc.Regenerate();

            // Connect every Chiller stub perpendicular 90° into Main Roof Header via Tee/Elbow!
            double perChDn = EngineeringCodeCore.GetChilledWaterPipeDnMm(report.TotalChwGpm / Math.Max(1, chillerPtsFt.Count));
            foreach (XYZ cPt in chillerPtsFt)
            {
                XYZ hNode = new XYZ(cPt.X, hYFt, hZFt);
                XYZ chStart = new XYZ(cPt.X, cPt.Y, hZFt);
                Pipe chLeg = CreateChwPipeSafe(doc, sysTypeId, pipeTypeId, roofLvl.Id, chStart, hNode, perChDn, runTag, $"Chiller {sysLbl} Feed DN{perChDn:0}");
                if (chLeg != null)
                {
                    report.ChwPipesCreated++;
                    doc.Regenerate();
                    if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, headerSegs, chLeg, hNode, out _))
                        report.ChwFittingsCreated++;
                }
            }

            // Connect every AHU cooling coil perpendicular 90° from Main Roof Header via Tee/Elbow!
            foreach (var ahu in ahuPlans)
            {
                XYZ coilPt = isReturn ? ahu.ChwrCoilPtFt : ahu.ChwsCoilPtFt;
                XYZ hNode = new XYZ(coilPt.X, hYFt, hZFt);
                XYZ coilEnd = new XYZ(coilPt.X, coilPt.Y, hZFt);
                double brDn = Math.Max(32.0, Math.Min(mainHeaderDnMm, ahu.ChwDnMm));
                Pipe ahuLeg = CreateChwPipeSafe(doc, sysTypeId, pipeTypeId, roofLvl.Id, hNode, coilEnd, brDn, runTag, $"{ahu.AhuTag} {sysLbl} Coil Branch DN{brDn:0}");
                if (ahuLeg != null)
                {
                    report.ChwPipesCreated++;
                    doc.Regenerate();
                    if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, headerSegs, ahuLeg, hNode, out _))
                        report.ChwFittingsCreated++;
                }
            }

            // Connect the Vertical CHWS/CHWR FCU Riser top point cleanly into the Roof Main CHW Header!
            if (fcuRiserRoofPtFt != null && fcuTotalGpm > 0.5)
            {
                XYZ rPt = fcuRiserRoofPtFt;
                XYZ hNode = new XYZ(rPt.X, hYFt, hZFt);
                XYZ rTopAtZ = new XYZ(rPt.X, rPt.Y, hZFt);
                double fcuRiserDn = Math.Max(32.0, Math.Min(mainHeaderDnMm, EngineeringCodeCore.GetChilledWaterPipeDnMm(fcuTotalGpm)));
                Pipe fcuMainLeg = CreateChwPipeSafe(doc, sysTypeId, pipeTypeId, roofLvl.Id, hNode, rTopAtZ, fcuRiserDn, runTag, $"FCU Riser {sysLbl} Feed DN{fcuRiserDn:0}");
                if (fcuMainLeg != null)
                {
                    report.ChwPipesCreated++;
                    doc.Regenerate();
                    if (OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, headerSegs, fcuMainLeg, hNode, out _))
                        report.ChwFittingsCreated++;
                }
            }
        }

        /// <summary>
        /// Builds vertical CHWS & CHWR Pipe Risers dropping from Roof Chiller Plant through ALL floors with ChilledWaterFCU rooms,
        /// plus orthogonal 90° per-floor CHWS/CHWR headers and DN25/DN32 branches into every room FCU!
        /// </summary>
        private static void BuildChilledWaterFcuRisersAndFloorPiping(
            Document doc,
            Dictionary<long, Level> levelById,
            List<MepFloorPlanItem> conditionedFloors,
            double roofElevMm,
            ElementId pipeTypeId,
            ElementId chwsSysId,
            ElementId chwrSysId,
            List<PlacedChwFcuNode> fcus,
            double bMinX, double bMaxX, double bMinY, double bMaxY,
            string runTag,
            FullProjectHvacReport report,
            out XYZ chwsRiserRoofPtFt,
            out XYZ chwrRiserRoofPtFt)
        {
            double shaftXMm = Math.Max(bMinX + 1200.0, Math.Min(bMaxX - 1200.0, fcus.Average(f0 => f0.XMm)));
            double shaftYMm = Math.Max(bMinY + 1200.0, Math.Min(bMaxY - 2200.0, fcus.Average(f0 => f0.YMm)));
            double chwsShaftXMm = shaftXMm - 180.0;
            double chwrShaftXMm = shaftXMm + 180.0;

            double roofSupZMm = roofElevMm + 720.0;
            double roofRetZMm = roofElevMm + 980.0;

            chwsRiserRoofPtFt = new XYZ(RevitUnitHelper.MmToFeet(chwsShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(roofSupZMm));
            chwrRiserRoofPtFt = new XYZ(RevitUnitHelper.MmToFeet(chwrShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(roofRetZMm));

            var fcuFloorsAsc = conditionedFloors
                .Where(fp => fcus.Any(f0 => f0.LevelElementId == fp.LevelElementId))
                .OrderBy(fp => fp.ElevationM)
                .ToList();
            if (fcuFloorsAsc.Count == 0) return;

            double cumGpm = 0.0;
            var chwsRiserSegs = new List<Pipe>();
            var chwrRiserSegs = new List<Pipe>();
            Pipe prevSupR = null, prevRetR = null;

            for (int i = 0; i < fcuFloorsAsc.Count; i++)
            {
                var fp = fcuFloorsAsc[i];
                if (!levelById.TryGetValue(fp.LevelElementId, out Level lvl)) continue;
                var flFcus = fcus.Where(f0 => f0.LevelElementId == fp.LevelElementId).ToList();
                double flGpm = flFcus.Sum(f0 => f0.Gpm);
                cumGpm += flGpm;
                double riserDn = Math.Max(32.0, EngineeringCodeCore.GetChilledWaterPipeDnMm(cumGpm));

                double flPipeZMm = flFcus.Average(f0 => f0.PipeZMm);
                double nextSupZMm = (i < fcuFloorsAsc.Count - 1)
                    ? fcus.Where(f0 => f0.LevelElementId == fcuFloorsAsc[i + 1].LevelElementId).Average(f0 => f0.PipeZMm)
                    : roofSupZMm;
                double nextRetZMm = (i < fcuFloorsAsc.Count - 1)
                    ? (nextSupZMm + 140.0)
                    : roofRetZMm;

                double botSupZ = (i == 0) ? (flPipeZMm - 150.0) : (flPipeZMm + 90.0);
                double topSupZ = Math.Max(botSupZ + 300.0, nextSupZMm - 80.0);
                double botRetZ = (i == 0) ? (flPipeZMm - 10.0) : (flPipeZMm + 230.0);
                double topRetZ = Math.Max(botRetZ + 300.0, nextRetZMm - 80.0);

                XYZ sP0 = new XYZ(RevitUnitHelper.MmToFeet(chwsShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(botSupZ));
                XYZ sP1 = new XYZ(RevitUnitHelper.MmToFeet(chwsShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(topSupZ));
                Pipe pSupR = CreateChwPipeSafe(doc, chwsSysId, pipeTypeId, lvl.Id, sP0, sP1, riserDn, runTag, $"CHWS Vertical Riser DN{riserDn:0} ({cumGpm:0} GPM)");
                if (pSupR != null)
                {
                    report.ChwPipesCreated++;
                    chwsRiserSegs.Add(pSupR);
                    if (prevSupR != null) { doc.Regenerate(); if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevSupR, pSupR, sP0)) report.ChwFittingsCreated++; }
                    prevSupR = pSupR;
                }

                XYZ rP0 = new XYZ(RevitUnitHelper.MmToFeet(chwrShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(botRetZ));
                XYZ rP1 = new XYZ(RevitUnitHelper.MmToFeet(chwrShaftXMm), RevitUnitHelper.MmToFeet(shaftYMm), RevitUnitHelper.MmToFeet(topRetZ));
                Pipe pRetR = CreateChwPipeSafe(doc, chwrSysId, pipeTypeId, lvl.Id, rP0, rP1, riserDn, runTag, $"CHWR Vertical Riser DN{riserDn:0} ({cumGpm:0} GPM)");
                if (pRetR != null)
                {
                    report.ChwPipesCreated++;
                    chwrRiserSegs.Add(pRetR);
                    if (prevRetR != null) { doc.Regenerate(); if (MepNetworkConnectivityHelper.TryConnectTransitionAt(doc, prevRetR, pRetR, rP0)) report.ChwFittingsCreated++; }
                    prevRetR = pRetR;
                }

                // Per-floor horizontal CHWS (@ flPipeZMm) and CHWR (@ flPipeZMm + 140mm) headers & orthogonal branches to every FCU!
                BuildFloorChwHeaderToFcus(doc, lvl, pipeTypeId, chwsSysId, chwsShaftXMm, shaftYMm, flPipeZMm, flFcus, isReturn: false, flGpm, runTag, report);
                BuildFloorChwHeaderToFcus(doc, lvl, pipeTypeId, chwrSysId, chwrShaftXMm, shaftYMm, flPipeZMm + 140.0, flFcus, isReturn: true, flGpm, runTag, report);
            }

            report.ChwRisersBuilt += 2; // 1 CHWS + 1 CHWR vertical riser shaft
        }

        private static void BuildFloorChwHeaderToFcus(
            Document doc, Level lvl, ElementId pipeTypeId, ElementId sysId,
            double riserXMm, double riserYMm, double zMm,
            List<PlacedChwFcuNode> flFcus, bool isReturn, double floorGpm, string runTag, FullProjectHvacReport report)
        {
            string lbl = isReturn ? "CHWR" : "CHWS";
            double zFt = RevitUnitHelper.MmToFeet(zMm);
            double headerDn = Math.Max(25.0, EngineeringCodeCore.GetChilledWaterPipeDnMm(floorGpm));

            double minX = Math.Min(riserXMm, flFcus.Min(f0 => f0.XMm));
            double maxX = Math.Max(riserXMm, flFcus.Max(f0 => f0.XMm));
            if (maxX - minX < 250.0) maxX = minX + 400.0;

            var hdrSegs = new List<Pipe>();
            Pipe hdr = CreateChwPipeSafe(doc, sysId, pipeTypeId, lvl.Id,
                new XYZ(RevitUnitHelper.MmToFeet(minX), RevitUnitHelper.MmToFeet(riserYMm), zFt),
                new XYZ(RevitUnitHelper.MmToFeet(maxX), RevitUnitHelper.MmToFeet(riserYMm), zFt),
                headerDn, runTag, $"Floor {lbl} Main Header DN{headerDn:0}");
            if (hdr == null) return;
            report.ChwPipesCreated++;
            hdrSegs.Add(hdr);
            doc.Regenerate();

            foreach (var fcu in flFcus)
            {
                double fcuX = fcu.XMm + (isReturn ? -95.0 : 95.0);
                double fcuY = fcu.YMm;
                double brDn = Math.Max(25.0, Math.Min(headerDn, EngineeringCodeCore.GetChilledWaterPipeDnMm(fcu.Gpm)));

                XYZ hNode = new XYZ(RevitUnitHelper.MmToFeet(fcuX), RevitUnitHelper.MmToFeet(riserYMm), zFt);
                XYZ fTop = new XYZ(RevitUnitHelper.MmToFeet(fcuX), RevitUnitHelper.MmToFeet(fcuY), zFt);
                XYZ fDropBot = new XYZ(RevitUnitHelper.MmToFeet(fcuX), RevitUnitHelper.MmToFeet(fcuY), RevitUnitHelper.MmToFeet(fcu.PipeZMm - 220.0));

                Pipe arm = null;
                if (Math.Abs(fcuY - riserYMm) > 120.0)
                {
                    double sY = fcuY >= riserYMm ? 1.0 : -1.0;
                    arm = CreateChwPipeSafe(doc, sysId, pipeTypeId, lvl.Id,
                        new XYZ(RevitUnitHelper.MmToFeet(fcuX), RevitUnitHelper.MmToFeet(riserYMm + sY * 55.0), zFt),
                        fTop, brDn, runTag, $"{fcu.FcuTag} {lbl} Branch DN{brDn:0}");
                    if (arm != null) report.ChwPipesCreated++;
                }

                Pipe drop = CreateChwPipeSafe(doc, sysId, pipeTypeId, lvl.Id,
                    new XYZ(RevitUnitHelper.MmToFeet(fcuX), RevitUnitHelper.MmToFeet(fcuY), zFt - RevitUnitHelper.MmToFeet(35.0)),
                    fDropBot, brDn, runTag, $"{fcu.FcuTag} {lbl} Drop DN{brDn:0}");
                if (drop != null) report.ChwPipesCreated++;

                doc.Regenerate();
                if (arm != null && drop != null && MepNetworkConnectivityHelper.TryConnectElbowAt(doc, arm, drop, fTop))
                    report.ChwFittingsCreated++;

                Pipe attach = arm ?? drop;
                if (attach != null && OrthogonalRouterHelper.BreakPipeAndConnectTeeInList(doc, hdrSegs, attach, hNode, out _))
                    report.ChwFittingsCreated++;
            }
        }

        // =====================================================================
        // INTELLIGENT AHU & VERTICAL RISER CLUSTERING ENGINE
        // =====================================================================
        private static List<AhuShaftPlan> BuildAhuAndVerticalRiserClusters(
            List<MepRoomModel> centralRooms,
            List<MepFloorPlanItem> conditionedFloors,
            FullProjectHvacOptions opts,
            double bMinX, double bMaxX, double bMinY, double bMaxY)
        {
            var result = new List<AhuShaftPlan>();
            if (centralRooms == null || centralRooms.Count == 0) return result;

            double maxCfm = Math.Max(5000.0, opts.MaxCfmPerAhu);
            int ahuCounter = 1;

            if (opts.AhuStrategy == FullProjectAhuStrategy.DedicatedAhuPerFloor)
            {
                // Mode B: Dedicated AHU on Roof per Floor (AHU-01 -> Floor 1, AHU-02 -> Floor 2, ...)!
                int fIdx = 0;
                foreach (var fp in conditionedFloors.OrderBy(f0 => f0.ElevationM))
                {
                    var flRooms = centralRooms.Where(r0 => r0.LevelElementId == fp.LevelElementId).ToList();
                    if (flRooms.Count == 0) continue;

                    double flCfm = flRooms.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                    int splits = Math.Max(1, (int)Math.Ceiling(flCfm / maxCfm));
                    var orderedX = flRooms.OrderBy(r0 => r0.OuterBoundary.GetCentroid().X).ToList();

                    for (int s = 0; s < splits; s++)
                    {
                        int i0 = (int)Math.Floor(s * (double)orderedX.Count / splits);
                        int i1 = (int)Math.Floor((s + 1) * (double)orderedX.Count / splits);
                        var grp = orderedX.GetRange(i0, Math.Max(0, i1 - i0));
                        if (grp.Count == 0) continue;

                        double cfm = grp.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                        double tr = grp.Sum(r0 => { ComputeRoomCfmSafe(r0, opts, out double t0); return t0; });
                        double sx = grp.Average(r0 => r0.OuterBoundary.GetCentroid().X) + (fIdx * 900.0); // Stagger risers across floors so shafts NEVER collide!
                        double sy = grp.Average(r0 => r0.OuterBoundary.GetCentroid().Y);

                        var plan = new AhuShaftPlan
                        {
                            AhuTag = $"AHU-{ahuCounter:00}",
                            ZoneLabel = splits > 1 ? $"{fp.LevelName} (Part {(char)('A' + s)})" : $"{fp.LevelName} Dedicated",
                            TotalCfm = cfm,
                            TotalTons = tr,
                            ShaftXMm = Math.Max(bMinX + 1200.0, Math.Min(bMaxX - 1200.0, sx)),
                            ShaftYMm = Math.Max(bMinY + 1200.0, Math.Min(bMaxY - 2400.0, sy))
                        };
                        plan.Rooms.AddRange(grp);
                        result.Add(plan);
                        ahuCounter++;
                    }
                    fIdx++;
                }
            }
            else
            {
                // Mode A: Vertical Zone Risers (Left / Center / Right) summed vertically across floors & capped at MaxCfmPerAhu (30k/40k/50k)!
                double totalCentralCfm = centralRooms.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                double spanX = Math.Max(1000.0, bMaxX - bMinX);

                // Separate manual dedicated-floor rooms if any
                var manualPerFloor = centralRooms.Where(r0 => r0.AssignedRiserZone == BuildingRiserZoneKind.DedicatedFloor).ToList();
                var zoneable = centralRooms.Where(r0 => r0.AssignedRiserZone != BuildingRiserZoneKind.DedicatedFloor).ToList();

                // Determine number of vertical zones (Left / Center / Right or more if totalCfm >> maxCfm)
                int zoneCount = Math.Max(1, (int)Math.Ceiling(totalCentralCfm / maxCfm));
                bool anyManualLR = zoneable.Any(r0 => r0.AssignedRiserZone != BuildingRiserZoneKind.Auto);
                if (anyManualLR && zoneCount < 3) zoneCount = 3;
                if (zoneCount == 1 && conditionedFloors.Count >= 2 && spanX > 22000.0 && totalCentralCfm > maxCfm * 0.7)
                    zoneCount = 2;

                var buckets = new Dictionary<string, List<MepRoomModel>>(StringComparer.OrdinalIgnoreCase);
                foreach (var rm in zoneable)
                {
                    string zKey;
                    if (rm.AssignedRiserZone == BuildingRiserZoneKind.Left) zKey = "Left Zone";
                    else if (rm.AssignedRiserZone == BuildingRiserZoneKind.Center) zKey = "Center Zone";
                    else if (rm.AssignedRiserZone == BuildingRiserZoneKind.Right) zKey = "Right Zone";
                    else
                    {
                        double relX = Math.Max(0.0, Math.Min(0.999, (rm.OuterBoundary.GetCentroid().X - bMinX) / spanX));
                        int bIdx = (int)Math.Floor(relX * zoneCount);
                        if (zoneCount == 1) zKey = "Central Riser";
                        else if (zoneCount == 2) zKey = bIdx == 0 ? "Left Zone" : "Right Zone";
                        else if (zoneCount == 3) zKey = bIdx == 0 ? "Left Zone" : (bIdx == 1 ? "Center Zone" : "Right Zone");
                        else zKey = $"Vertical Zone {bIdx + 1}";
                    }

                    if (!buckets.ContainsKey(zKey)) buckets[zKey] = new List<MepRoomModel>();
                    buckets[zKey].Add(rm);
                }

                // Order zones West-to-East (Left -> Center -> Right) & split vertically into Low/High-Rise AHUs if a single zone exceeds maxCfm!
                foreach (var kv in buckets.OrderBy(k0 => k0.Value.Average(r0 => r0.OuterBoundary.GetCentroid().X)))
                {
                    var zoneRooms = kv.Value;
                    double zCfm = zoneRooms.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                    if (zCfm <= maxCfm * 1.08)
                    {
                        double zTr = zoneRooms.Sum(r0 => { ComputeRoomCfmSafe(r0, opts, out double t0); return t0; });
                        var plan = new AhuShaftPlan
                        {
                            AhuTag = $"AHU-{ahuCounter:00}",
                            ZoneLabel = kv.Key,
                            TotalCfm = zCfm,
                            TotalTons = zTr,
                            ShaftXMm = zoneRooms.Average(r0 => r0.OuterBoundary.GetCentroid().X),
                            ShaftYMm = zoneRooms.Average(r0 => r0.OuterBoundary.GetCentroid().Y)
                        };
                        plan.Rooms.AddRange(zoneRooms);
                        result.Add(plan);
                        ahuCounter++;
                    }
                    else
                    {
                        // Split heavy vertical zone into stacked Low-Rise / High-Rise AHUs keeping each AHU <= MaxCfmPerAhu!
                        var flGroups = zoneRooms.GroupBy(r0 => r0.LevelElementId)
                            .OrderBy(g0 => conditionedFloors.FirstOrDefault(f0 => f0.LevelElementId == g0.Key)?.ElevationM ?? 0.0)
                            .ToList();
                        var curChunk = new List<MepRoomModel>();
                        double curChunkCfm = 0.0;
                        int part = 1;
                        foreach (var fg in flGroups)
                        {
                            double fgCfm = fg.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
                            if (curChunk.Count > 0 && (curChunkCfm + fgCfm) > maxCfm)
                            {
                                AddSplitZonePlan(result, ref ahuCounter, $"{kv.Key} (Tier {part})", curChunk, opts, part * 1100.0);
                                curChunk = new List<MepRoomModel>();
                                curChunkCfm = 0.0;
                                part++;
                            }
                            curChunk.AddRange(fg);
                            curChunkCfm += fgCfm;
                        }
                        if (curChunk.Count > 0)
                            AddSplitZonePlan(result, ref ahuCounter, $"{kv.Key} (Tier {part})", curChunk, opts, part * 1100.0);
                    }
                }

                // Process any manually pinned DedicatedFloor rooms
                foreach (var fg in manualPerFloor.GroupBy(r0 => r0.LevelElementId))
                {
                    var grp = fg.ToList();
                    string flName = conditionedFloors.FirstOrDefault(f0 => f0.LevelElementId == fg.Key)?.LevelName ?? "Floor";
                    AddSplitZonePlan(result, ref ahuCounter, $"{flName} Dedicated", grp, opts, 0.0);
                }
            }

            // Guarantee minimum 2.4m separation between any two vertical riser shafts so ducts NEVER collide!
            for (int i = 1; i < result.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    double dx = result[i].ShaftXMm - result[j].ShaftXMm;
                    double dy = result[i].ShaftYMm - result[j].ShaftYMm;
                    if (Math.Sqrt(dx * dx + dy * dy) < 2400.0)
                        result[i].ShaftXMm += 2600.0;
                }
            }

            return result;
        }

        private static void AddSplitZonePlan(
            List<AhuShaftPlan> result, ref int ahuCounter, string label, List<MepRoomModel> rooms, FullProjectHvacOptions opts, double xNudgeMm)
        {
            double cfm = rooms.Sum(r0 => ComputeRoomCfmSafe(r0, opts, out _));
            double tr = rooms.Sum(r0 => { ComputeRoomCfmSafe(r0, opts, out double t0); return t0; });
            var plan = new AhuShaftPlan
            {
                AhuTag = $"AHU-{ahuCounter:00}",
                ZoneLabel = label,
                TotalCfm = cfm,
                TotalTons = tr,
                ShaftXMm = rooms.Average(r0 => r0.OuterBoundary.GetCentroid().X) + xNudgeMm,
                ShaftYMm = rooms.Average(r0 => r0.OuterBoundary.GetCentroid().Y)
            };
            plan.Rooms.AddRange(rooms);
            result.Add(plan);
            ahuCounter++;
        }

        // =====================================================================
        // HELPERS & ROOF LEVEL RESOLUTION
        // =====================================================================
        private static void ResolveRoofAndConditionedFloors(
            Document doc, IList<MepFloorPlanItem> selectedFloors, long requestedRoofId,
            out Level roofLevel, out double roofElevMm, out List<MepFloorPlanItem> conditionedFloors)
        {
            roofLevel = null;
            var allProjectLevelsAsc = new FilteredElementCollector(doc)
                .OfClass(typeof(Level)).Cast<Level>().OrderBy(lv => lv.Elevation).ToList();

            if (requestedRoofId > 0)
                roofLevel = doc.GetElement(RevitUnitHelper.MakeId(requestedRoofId)) as Level;

            if (roofLevel == null)
            {
                roofLevel = allProjectLevelsAsc.LastOrDefault(lv =>
                    lv.Name.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lv.Name.IndexOf("سطح", StringComparison.OrdinalIgnoreCase) >= 0);
            }

            long roofIdVal = roofLevel != null ? RevitUnitHelper.GetIdValue(roofLevel.Id) : -1L;
            conditionedFloors = selectedFloors
                .Where(f0 => f0.LevelElementId != roofIdVal)
                .OrderBy(f0 => f0.ElevationM)
                .ToList();

            if (conditionedFloors.Count == 0 && selectedFloors.Count > 0)
            {
                conditionedFloors = selectedFloors.OrderBy(f0 => f0.ElevationM).ToList();
                roofLevel = null;
            }

            double maxCondElevMm = conditionedFloors.Count > 0 ? (conditionedFloors.Max(f0 => f0.ElevationM) * 1000.0) : 0.0;
            if (roofLevel != null)
            {
                double rElev = RevitUnitHelper.FeetToMm(roofLevel.Elevation);
                roofElevMm = rElev > (maxCondElevMm + 1500.0) ? rElev : (maxCondElevMm + 4200.0);
            }
            else
            {
                Level aboveTop = allProjectLevelsAsc.FirstOrDefault(lv => RevitUnitHelper.FeetToMm(lv.Elevation) > maxCondElevMm + 1800.0);
                if (aboveTop != null)
                {
                    roofLevel = aboveTop;
                    roofElevMm = RevitUnitHelper.FeetToMm(aboveTop.Elevation);
                }
                else
                {
                    roofElevMm = maxCondElevMm + 4200.0;
                }
            }
        }

        private static double ComputeRoomCfmSafe(MepRoomModel rm, FullProjectHvacOptions opts, out double outTr)
        {
            if (opts.LoadSizingMode == HvacLoadSizingMode.ManualAchFromTable)
            {
                double achCfm = (rm.AreaM2 * (rm.CeilingHeightMm / 1000.0) * Math.Max(0.0, rm.SuggestedAch) / 3600.0) * 2118.88;
                outTr = achCfm / 400.0;
                return achCfm;
            }
            if (opts.LoadSizingMode == HvacLoadSizingMode.ManualTrFromTable)
            {
                outTr = Math.Max(0.0, rm.SuggestedTr);
                return outTr * 400.0;
            }
            outTr = rm.SuggestedTr > 0.1
                ? rm.SuggestedTr
                : EngineeringCodeCore.ComputeSuggestedCoolingTr(rm.Activity, rm.AreaM2, 25.0);
            return outTr * 400.0;
        }

        private static Hvac3DOptions BuildSubHvacOptions(FullProjectHvacOptions opts, bool useLinearSlot)
        {
            return new Hvac3DOptions
            {
                UseThreeLevelTreeDistribution = true,
                SubMainSpacingM = 14.0,
                MaxMainVelocityMs = opts.MaxMainVelocityMs,
                MaxDuctHeightMm = opts.MaxDuctHeightMm,
                AutoInsertFsdAtFireWalls = opts.AutoInsertFsdAtFireWalls,
                PlaceVolumeControlDamper = opts.PlaceVolumeControlDamper,
                ReturnMode = opts.ReturnMode,
                DiffuserKind = useLinearSlot ? SupplyDiffuserKind.LinearSlotWithPlenum : SupplyDiffuserKind.Square60x60,
                SlotSizeOption = opts.SlotSizeOption,
                MaxFlexLengthM = opts.MaxFlexLengthM,
                TerminalConnection = TerminalConnectionMode.FlexDuctSide
            };
        }

        private static Pipe CreateChwPipeSafe(
            Document doc, ElementId sysId, ElementId ptId, ElementId lvlId,
            XYZ p1, XYZ p2, double dnMm, string runTag, string comment)
        {
            if (p1.DistanceTo(p2) < RevitUnitHelper.MmToFeet(35.0)) return null;
            try
            {
                Pipe p = Pipe.Create(doc, sysId, ptId, lvlId, p1, p2);
                Parameter d = p.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (d != null && !d.IsReadOnly) d.Set(RevitUnitHelper.MmToFeet(dnMm));
                AutoSheetAndViewManager.StampElementRunTag(p, runTag, comment);
                return p;
            }
            catch { return null; }
        }

        private static PipingSystemType ResolveHydronicSystemType(
            Document doc, MEPSystemClassification cls, params string[] keywords)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().ToList();
            var byCls = all.FirstOrDefault(s0 => s0.SystemClassification == cls);
            if (byCls != null) return byCls;
            foreach (string kw in keywords)
            {
                var hit = all.FirstOrDefault(s0 => s0.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                if (hit != null) return hit;
            }
            return all.FirstOrDefault();
        }

        // =====================================================================
        // FULL PROJECT ENGINEERING COORDINATION & BOQ REPORT (HTML / PRINT PDF)
        // =====================================================================
        public static string ExportFullProjectHtmlReport(FullProjectHvacReport rep, bool openInBrowser = true)
        {
            if (rep == null) return "";
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
                desktop = Path.GetTempPath();

            string filePath = Path.Combine(desktop, $"MEP_AUTO_BIM_FullProject_HVAC_Report_{DateTime.Now:yyyyMMdd_HHmmss}.html");
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='en' dir='ltr'><head><meta charset='utf-8'/>");
            sb.AppendLine("<title>MEP AUTO BIM — Full Project HVAC Coordination Report</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',Tahoma,Arial,sans-serif;background:#f1f5f9;color:#0f172a;margin:0;padding:24px;}");
            sb.AppendLine(".wrap{max-width:1180px;margin:auto;background:#fff;padding:28px 32px;border-radius:10px;box-shadow:0 4px 18px rgba(0,0,0,.08);}");
            sb.AppendLine("h1{margin:0 0 6px;font-size:22px;color:#0f172a;} .sub{color:#475569;font-size:13px;margin-bottom:18px;}");
            sb.AppendLine(".kpis{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin-bottom:22px;}");
            sb.AppendLine(".kpi{background:#f8fafc;border:1px solid #cbd5e1;border-left:4px solid #0284c7;border-radius:6px;padding:12px;}");
            sb.AppendLine(".kpi b{display:block;font-size:19px;color:#0369a1;} .kpi span{font-size:12px;color:#475569;}");
            sb.AppendLine("h2{font-size:16px;color:#0f172a;margin:22px 0 8px;border-bottom:2px solid #e2e8f0;padding-bottom:4px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;margin-bottom:18px;font-size:12.5px;}");
            sb.AppendLine("th{background:#0f172a;color:#fff;padding:8px 6px;border:1px solid #334155;text-align:center;}");
            sb.AppendLine("td{padding:7px 6px;border:1px solid #cbd5e1;text-align:center;} tr:nth-child(even){background:#f8fafc;}");
            sb.AppendLine(".foot{margin-top:24px;padding-top:12px;border-top:1px solid #cbd5e1;font-size:12px;color:#64748b;display:flex;justify-content:space-between;}");
            sb.AppendLine("@media print{body{background:#fff;padding:0;}.wrap{box-shadow:none;}}");
            sb.AppendLine("</style></head><body><div class='wrap'>");
            sb.AppendLine("<h1>Full Project HVAC Coordination & Equipment Schedule (Chiller → Roof AHUs → Risers → Diffusers)</h1>");
            sb.AppendLine($"<div class='sub'>MEP AUTO BIM for Revit v{LicenseConfig.CurrentVersion} | {LicenseConfig.PreparedByCredit} | Run: {Esc(rep.RunTag)} | Roof: {Esc(rep.RoofLevelName)} | Generated: {DateTime.Now:yyyy-MM-dd HH:mm}</div>");

            sb.AppendLine("<div class='kpis'>");
            sb.AppendLine($"<div class='kpi'><b>{rep.TotalBuildingTons:0.0} TR</b><span>Total Building Cooling Load ({rep.TotalBuildingCfm:0} CFM)</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{rep.ActiveChillersCount} + {rep.StandbyChillersCount} N+1</b><span>Roof Chillers ({rep.TonsPerChiller:0} TR ea | {rep.TotalChwGpm:0} GPM | DN{rep.MainChwHeaderDnMm:0})</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{rep.RoofAhusPlaced} AHUs / {rep.VerticalRisersBuilt} Risers</b><span>Central Roof AHUs & Coordinated Vertical Shafts</span></div>");
            sb.AppendLine($"<div class='kpi'><b>{rep.RoofOutdoorUnitsPlaced} ODUs on Roof</b><span>CHW FCUs: {rep.ChwFcuUnitsPlaced} | Ducted: {rep.DuctedSplitIndoorUnits} | Wall Split: {rep.WallSplitIndoorUnits}</span></div>");
            sb.AppendLine("</div>");

            if (rep.AhuClusters.Count > 0)
            {
                sb.AppendLine("<h2>1. Roof AHU, Vertical Riser & Chilled Water Schedule</h2>");
                sb.AppendLine("<table><thead><tr><th>AHU Tag</th><th>Zone / Strategy</th><th>Floors Served</th><th>Rooms</th><th>Total CFM</th><th>Cooling (TR)</th><th>CHW Flow (GPM)</th><th>CHW Branch DN</th><th>Supply Riser (mm)</th><th>Return Riser (mm)</th></tr></thead><tbody>");
                foreach (var a in rep.AhuClusters)
                {
                    sb.AppendLine($"<tr><td><b>{Esc(a.AhuTag)}</b></td><td>{Esc(a.ZoneLabel)}</td><td>{Esc(a.FloorsServedText)}</td><td>{a.RoomsServed}</td><td><b>{a.TotalCfm:0}</b></td><td>{a.TotalTons:0.1}</td><td>{a.ChilledWaterGpm:0}</td><td>DN{a.ChwBranchPipeDnMm:0}</td><td>{a.SupplyRiserWMm:0}x{a.SupplyRiserHMm:0}</td><td>{a.ReturnRiserWMm:0}x{a.ReturnRiserHMm:0}</td></tr>");
                }
                sb.AppendLine("</tbody></table>");
            }

            sb.AppendLine("<h2>2. Master Room-by-Room HVAC Schedule (All Floors)</h2>");
            sb.AppendLine("<table><thead><tr><th>Floor</th><th>Room</th><th>Area (m²)</th><th>Occupancy</th><th>System Type</th><th>Load (TR)</th><th>Airflow (CFM)</th><th>Diffuser Type</th><th>Sup / Ret Qty</th><th>Units</th><th>Assigned AHU / Riser / Equipment</th></tr></thead><tbody>");
            foreach (var r in rep.RoomSchedule)
            {
                sb.AppendLine($"<tr><td>{Esc(r.LevelName)}</td><td><b>{Esc(r.RoomName)}</b></td><td>{r.AreaM2:0.1}</td><td>{Esc(r.ActivityName)}</td><td>{r.SystemKind}</td><td>{r.CoolingTons:0.1}</td><td>{r.DesignCfm:0}</td><td>{Esc(r.DiffuserTypeLabel)}</td><td>{r.SupplyDiffuserQty} / {r.ReturnGrilleQty}</td><td>{r.RoomUnitsQty}</td><td>{Esc(r.AssignedEquipmentOrRiser)}</td></tr>");
            }
            sb.AppendLine("</tbody></table>");

            sb.AppendLine($"<div class='foot'><span>{LicenseConfig.PreparedByCredit} — {LicenseConfig.DeveloperTitle}</span><span>Email: {LicenseConfig.OwnerEmail}</span></div>");
            sb.AppendLine("</div></body></html>");

            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
            if (openInBrowser)
            {
                try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); } catch { }
            }
            return filePath;
        }

        public static FullProjectHvacReport BuildSchedulePreviewOnly(
            IList<MepRoomModel> roomsSnapshot, FullProjectHvacOptions opts)
        {
            var rep = new FullProjectHvacReport { RunTag = "PREVIEW", RoofLevelName = "Roof Plant" };
            if (roomsSnapshot == null) return rep;
            if (opts == null) opts = new FullProjectHvacOptions();

            foreach (var rm in roomsSnapshot.Where(r0 => r0 != null && r0.AssignedHvacSystem != RoomHvacSystemKind.Unconditioned))
            {
                double cfm = ComputeRoomCfmSafe(rm, opts, out double tr);
                int supQty = rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit ? 0 : Math.Max(1, (int)Math.Ceiling(cfm / 450.0));
                int retQty = rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit ? 0 : Math.Max(1, (int)Math.Ceiling(cfm / 560.0));
                int units = 0;
                if (rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit)
                    EngineeringCodeCore.SplitWallAcLoad(Math.Max(1.0, tr), 3.0, out units, out _);
                else if (rm.AssignedHvacSystem == RoomHvacSystemKind.DuctedSplit)
                    units = rm.UserEditedUnitCount ? rm.DuctedSplitUnitCount : Math.Max(1, (int)Math.Ceiling(tr / Math.Max(2.5, opts.MaxTrPerDuctedSplitUnit)));

                rep.TotalBuildingTons += tr;
                rep.TotalBuildingCfm += cfm;
                if (rm.AssignedHvacSystem == RoomHvacSystemKind.CentralAHU) rep.TotalAhuTons += tr;
                else if (rm.AssignedHvacSystem == RoomHvacSystemKind.ChilledWaterFCU) { rep.TotalChwFcuTons += tr; rep.ChwFcuUnitsPlaced += units; }
                else rep.RoofOutdoorUnitsPlaced += units;

                rep.RoomSchedule.Add(new FullProjectRoomScheduleRow
                {
                    LevelName = rm.LevelName, RoomName = rm.RoomName, AreaM2 = rm.AreaM2,
                    ActivityName = rm.Activity.ToString(), SystemKind = rm.AssignedHvacSystem,
                    CoolingTons = tr, DesignCfm = cfm,
                    DiffuserTypeLabel = rm.AssignedHvacSystem == RoomHvacSystemKind.WallSplit ? "Wall Split" : rm.AssignedDiffuserStyle.ToString(),
                    SupplyDiffuserQty = supQty, ReturnGrilleQty = retQty, RoomUnitsQty = units,
                    AssignedEquipmentOrRiser = rm.AssignedHvacSystem == RoomHvacSystemKind.CentralAHU ? $"Zone: {rm.AssignedRiserZone}" : "Room Unit + Roof ODU"
                });
            }

            if (rep.TotalChillerPlantTons > 1.0)
            {
                EngineeringCodeCore.SizeChillerPlant(rep.TotalChillerPlantTons, opts.MaxTonsPerChiller, opts.IncludeStandbyChillerAndPumpN1,
                    out int ac, out int sc, out double tpc);
                rep.ActiveChillersCount = ac; rep.StandbyChillersCount = sc; rep.TonsPerChiller = tpc;
                rep.TotalChwGpm = EngineeringCodeCore.GetChilledWaterGpm(rep.TotalChillerPlantTons);
                rep.MainChwHeaderDnMm = EngineeringCodeCore.GetChilledWaterPipeDnMm(rep.TotalChwGpm);
                rep.RoofAhusPlaced = Math.Max(1, (int)Math.Ceiling((rep.TotalAhuTons * 400.0) / Math.Max(5000.0, opts.MaxCfmPerAhu)));
                rep.VerticalRisersBuilt = rep.RoofAhusPlaced;
            }
            return rep;
        }

        private static string Esc(string s) =>
            (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
