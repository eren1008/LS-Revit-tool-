using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Mapping;

namespace MepAutoBim.Revit.Engines
{
    public class ArchFromCadOptions
    {
        public CadUnitKind CadUnits { get; set; } = CadUnitKind.Millimeters;
        public double ConcreteSlabThicknessMm { get; set; } = 250.0; // 25 cm concrete slab for ALL floors
        public double DefaultWallThicknessMm { get; set; } = 200.0;
        public bool CreateRoofLevelAndSlab { get; set; } = true;
        public bool PlaceDoorsFromArcs { get; set; } = true;
        public bool CreateRoomsFromEnclosedWalls { get; set; } = true;
        public bool RemoveRawCadImportAfterBuild { get; set; } = false; // If false, hides CAD cleanly instead of deleting
        public bool CreateCleanNewProject { get; set; } = true; // Creates a brand-new clean .rvt file completely isolated from any open Revit project!
        public bool CleanUnusedTemplateLevels { get; set; } = true; // Removes leftover default template levels (e.g., Level 2) so only CAD floors + Roof remain
        public bool AutoOpen3DAndZoomExtents { get; set; } = true;
        public bool AutoSaveStandaloneRvt { get; set; } = true;
        public string SaveRvtFilePath { get; set; } = "";
        public bool CreateStairsAndOpenings { get; set; } = true;
        public bool CreateElevatorsAndShafts { get; set; } = true;
        public bool CreateVehicleRampsAndOpenings { get; set; } = true;
        public bool CreateCarEntries { get; set; } = true;
    }

    public class PendingNativeStairSpec
    {
        public ElementId BaseLevelId { get; set; }
        public ElementId TopLevelId { get; set; }
        public double MinXMm { get; set; }
        public double MinYMm { get; set; }
        public double MaxXMm { get; set; }
        public double MaxYMm { get; set; }
        public double BaseElevFt { get; set; }
        public double TopElevFt { get; set; }
        public bool RunAlongX { get; set; }
        public bool IsSwitchback { get; set; }
        public string Label { get; set; } = "Stair";
    }

    public class ArchFromCadReport
    {
        public int FloorsCreated { get; set; }
        public int LevelsCreated { get; set; }
        public int WallsCreated { get; set; }
        public int SlabsCreated { get; set; }
        public int DoorsPlaced { get; set; }
        public int RoomsCreated { get; set; }
        public int RoomsNamedFromCad { get; set; }
        public int StairsCreated { get; set; }
        public int StairOpeningsCut { get; set; }
        public int ElevatorsCreated { get; set; }
        public int ElevatorShaftOpeningsCut { get; set; }
        public int RampsCreated { get; set; }
        public int RampOpeningsCut { get; set; }
        public int CarEntriesCreated { get; set; }
        public ElementId Preview3DViewId { get; set; } = ElementId.InvalidElementId;
        public string SavedRvtFilePath { get; set; } = "";
        public List<PendingNativeStairSpec> PendingNativeStairs { get; } = new List<PendingNativeStairSpec>();
        public List<ElementId> CreatedArchElementIds { get; } = new List<ElementId>();
        public List<string> CreatedLevelNames { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();
    }

    internal struct ArchRectZoneMm
    {
        public double MinX;
        public double MinY;
        public double MaxX;
        public double MaxY;
        public bool PrimaryAlongX;
        public bool IsSwitchback;
        public string Label;

        public double WidthX => Math.Max(0.0, MaxX - MinX);
        public double HeightY => Math.Max(0.0, MaxY - MinY);
        public double CenterX => (MinX + MaxX) * 0.5;
        public double CenterY => (MinY + MaxY) * 0.5;

        public bool OverlapsOrNear(ArchRectZoneMm other, double padMm)
        {
            return !(MaxX + padMm < other.MinX || other.MaxX + padMm < MinX ||
                     MaxY + padMm < other.MinY || other.MaxY + padMm < MinY);
        }
    }

    internal class BuiltFloorContext
    {
        public int FloorIndex { get; set; }
        public Level Level { get; set; }
        public ViewPlan PlanView { get; set; }
        public double ElevFt { get; set; }
        public double FflM { get; set; }
        public double ClearWallHeightM { get; set; }
        public Floor SlabFloor { get; set; }
        public List<Wall> Walls { get; } = new List<Wall>();
        public List<Room> Rooms { get; } = new List<Room>();
        public List<CadSeg2D> Segs { get; } = new List<CadSeg2D>();
        public List<CadText2D> Texts { get; } = new List<CadText2D>();
        public List<MepPt2D> OuterBoundaryMm { get; set; }
    }

    internal struct CadSeg2D
    {
        public MepPt2D A;
        public MepPt2D B;
        public string Layer;
        public double LengthMm => A.DistanceTo(B);
    }

    internal struct CadArc2D
    {
        public MepPt2D Center;
        public double RadiusMm;
        public string Layer;
    }

    internal struct CadText2D
    {
        public MepPt2D PtMm;
        public string Text;
        public string Layer;
    }

    /// <summary>
    /// Converts multi-floor AutoCAD plans (.dwg / .dxf — one CAD file per floor) into a real native 3D Revit Architectural Model:
    /// • Creates a Revit Level + FloorPlan View per CAD file using exact user-entered F.F.L. heights
    /// • Builds native Revit Walls (from double-line parallel pairs or wall-layer lines), Doors (from swing arcs),
    ///   250 mm (25 cm) Concrete Slabs for EVERY floor + Roof Slab, and Revit Rooms named directly from CAD Text/MText!
    /// </summary>
    public static class AutoArchFromCadEngine
    {
        public static ArchFromCadReport BuildRevitArchitectureFromCadFloors(
            Document doc,
            IList<CadFloorImportSpec> floorSpecs,
            ArchFromCadOptions opts)
        {
            if (opts == null) opts = new ArchFromCadOptions();
            var report = new ArchFromCadReport();
            if (doc == null || floorSpecs == null || floorSpecs.Count == 0)
            {
                report.Notes.Add("No CAD floor files added.");
                return report;
            }

            ViewFamilyType floorPlanVft = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);

            WallType wallType = ResolveBestArchitecturalWallType(doc, opts.DefaultWallThicknessMm);
            FloorType concreteSlabType = EnsureConcreteSlabFloorType(doc, opts.ConcreteSlabThicknessMm);
            FamilySymbol doorSym = ResolveDefaultDoorSymbol(doc);
            Phase lastPhase = doc.Phases.Size > 0 ? doc.Phases.get_Item(doc.Phases.Size - 1) : null;

            double curElevM = 0.0;
            double lastFloorHeightM = 3.6;
            List<MepPt2D> lastOuterBoundaryMm = null;
            var builtFloors = new List<BuiltFloorContext>();
            var usedLevelIds = new HashSet<ElementId>();
            Level createdRoofLevel = null;
            Floor createdRoofSlab = null;

            for (int f = 0; f < floorSpecs.Count; f++)
            {
                var spec = floorSpecs[f];
                MepStatusStrip.ReportRange($"Arch from CAD: Building {(spec != null ? spec.LevelName : "Floor")} ({f + 1}/{floorSpecs.Count})...", f, floorSpecs.Count, 8, 86);
                if (spec == null || string.IsNullOrWhiteSpace(spec.CadFilePath) || !File.Exists(spec.CadFilePath))
                {
                    report.Notes.Add($"Skipped floor #{f + 1}: CAD file not found.");
                    continue;
                }

                double fflM = Math.Max(2.4, spec.FloorToFloorHeightM);
                double slabMm = spec.SlabThicknessMm > 100.0 ? spec.SlabThicknessMm : opts.ConcreteSlabThicknessMm;
                double elevFt = RevitUnitHelper.MmToFeet(curElevM * 1000.0);

                // 1) Create or reuse Level at exact F.F.L. elevation (rename reused template level when building clean new project!)
                Level lvl = FindOrCreateLevelAtElevation(doc, elevFt, spec.LevelName, out bool createdLvl, renameIfReused: opts.CleanUnusedTemplateLevels);
                if (lvl == null) continue;
                usedLevelIds.Add(lvl.Id);
                if (createdLvl) report.LevelsCreated++;
                report.FloorsCreated++;
                report.CreatedLevelNames.Add($"{lvl.Name} ({curElevM:0.00} m)");

                // 2) Ensure dedicated FloorPlan View for this Level
                ViewPlan flView = FindOrCreateFloorPlanForLevel(doc, lvl, floorPlanVft);
                if (flView == null) continue;

                // 3) Import CAD file into this FloorPlan using exact user-selected CAD Units (mm or m)
                ElementId importId = ElementId.InvalidElementId;
                var dwgOpts = new DWGImportOptions
                {
                    Unit = opts.CadUnits == CadUnitKind.Meters ? ImportUnit.Meter : ImportUnit.Millimeter,
                    Placement = ImportPlacement.Origin,
                    ThisViewOnly = false,
                    OrientToView = true,
                    VisibleLayersOnly = true
                };

                bool importedOk = false;
                try { importedOk = doc.Import(spec.CadFilePath, dwgOpts, flView, out importId); }
                catch { importedOk = false; }

                var segs = new List<CadSeg2D>();
                var arcs = new List<CadArc2D>();
                var cadTexts = new List<CadText2D>();

                if (importedOk && importId != ElementId.InvalidElementId && doc.GetElement(importId) is ImportInstance impInst)
                {
                    ExtractGeometryFromImportInstance(doc, impInst, segs, arcs);
                }

                // 4) Parse DXF TEXT/MTEXT (and lines if DXF) for exact Room Names!
                string ext = Path.GetExtension(spec.CadFilePath)?.ToLowerInvariant() ?? "";
                string dxfPath = ext == ".dxf" ? spec.CadFilePath : Path.ChangeExtension(spec.CadFilePath, ".dxf");
                if (File.Exists(dxfPath))
                {
                    double unitToMm = opts.CadUnits == CadUnitKind.Meters ? 1000.0 : 1.0;
                    ParseDxfRoomTextsAndFallbackGeometry(dxfPath, unitToMm, cadTexts, segs.Count == 0 ? segs : null, arcs.Count == 0 ? arcs : null);
                }

                if (segs.Count == 0)
                {
                    report.Notes.Add($"{lvl.Name}: No 2D line geometry found in {spec.CadFileName}.");
                    curElevM += fflM;
                    lastFloorHeightM = fflM;
                    continue;
                }

                // 5) Build Native Revit Architectural Walls from CAD double-line pairs (or wall-layer lines)
                double clearWallHeightM = Math.Max(2.0, fflM - (slabMm / 1000.0));
                double wallHeightFt = RevitUnitHelper.MmToFeet(clearWallHeightM * 1000.0);

                var wallCenterlines = DetectWallCenterlinesFromCadSegments(segs);
                var createdWalls = new List<Wall>();
                if (wallType != null)
                {
                    foreach (var wl in wallCenterlines)
                    {
                        if (wl.LengthMm < 180.0) continue;
                        try
                        {
                            Line lCurve = Line.CreateBound(
                                new XYZ(RevitUnitHelper.MmToFeet(wl.A.X), RevitUnitHelper.MmToFeet(wl.A.Y), elevFt),
                                new XYZ(RevitUnitHelper.MmToFeet(wl.B.X), RevitUnitHelper.MmToFeet(wl.B.Y), elevFt));
                            Wall w = Wall.Create(doc, lCurve, wallType.Id, lvl.Id, wallHeightFt, 0.0, false, false);
                            if (w != null)
                            {
                                createdWalls.Add(w);
                                report.WallsCreated++;
                                report.CreatedArchElementIds.Add(w.Id);
                            }
                        }
                        catch { }
                    }
                }

                doc.Regenerate();

                // 6) Place Native Revit Doors from CAD door-swing arcs!
                if (opts.PlaceDoorsFromArcs && doorSym != null && createdWalls.Count > 0 && arcs.Count > 0)
                {
                    if (!doorSym.IsActive) doorSym.Activate();
                    var placedDoorPts = new List<MepPt2D>();
                    foreach (var arc in arcs)
                    {
                        if (arc.RadiusMm < 600.0 || arc.RadiusMm > 1350.0) continue;
                        if (placedDoorPts.Any(p0 => p0.DistanceTo(arc.Center) < 900.0)) continue;

                        if (TryFindNearestWallForPoint(createdWalls, arc.Center, 1300.0, out Wall hostWall, out XYZ doorPtOnWall))
                        {
                            try
                            {
                                FamilyInstance doorFi = doc.Create.NewFamilyInstance(doorPtOnWall, doorSym, hostWall, lvl, StructuralType.NonStructural);
                                if (doorFi != null)
                                {
                                    report.DoorsPlaced++;
                                    placedDoorPts.Add(arc.Center);
                                }
                            }
                            catch { }
                        }
                    }
                }

                // 7) Build 250 mm (25 cm) Concrete Structural Floor Slab for this level!
                var floorOutlineMm = ComputeOuterSlabEnvelopeMm(wallCenterlines, segs);
                Floor createdFloorSlab = null;
                if (floorOutlineMm != null && floorOutlineMm.Count >= 3 && concreteSlabType != null)
                {
                    createdFloorSlab = CreateConcreteFloorSlabElement(doc, floorOutlineMm, concreteSlabType, lvl);
                    if (createdFloorSlab != null)
                    {
                        report.SlabsCreated++;
                        report.CreatedArchElementIds.Add(createdFloorSlab.Id);
                    }
                    lastOuterBoundaryMm = floorOutlineMm;
                }

                doc.Regenerate();

                // 8) Create Native Revit Rooms inside all enclosed wall loops & stamp EXACT Room Names from CAD Text!
                var createdRoomsForFloor = new List<Room>();
                if (opts.CreateRoomsFromEnclosedWalls && lastPhase != null && createdWalls.Count >= 3)
                {
                    try
                    {
                        ICollection<ElementId> newRoomIds = doc.Create.NewRooms2(lvl, lastPhase);
                        if (newRoomIds != null && newRoomIds.Count > 0)
                        {
                            doc.Regenerate();
                            var createdRooms = newRoomIds
                                .Select(id0 => doc.GetElement(id0) as Room)
                                .Where(r0 => r0 != null && r0.Area > 0.5)
                                .ToList();

                            createdRoomsForFloor.AddRange(createdRooms);
                            report.RoomsCreated += createdRooms.Count;
                            int unnamedCounter = 1;

                            foreach (var rm in createdRooms)
                            {
                                string matchedName = MatchCadTextToRevitRoom(rm, cadTexts, elevFt);
                                if (!string.IsNullOrWhiteSpace(matchedName))
                                {
                                    try { rm.Name = matchedName; report.RoomsNamedFromCad++; } catch { }
                                }
                                else
                                {
                                    try { rm.Name = $"Room {f + 1}{unnamedCounter:00}"; } catch { }
                                    unnamedCounter++;
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 9) Cleanly remove or hide the raw CAD import so the Revit model stays crystal-clear
                if (importId != ElementId.InvalidElementId)
                {
                    if (opts.RemoveRawCadImportAfterBuild)
                    {
                        try { doc.Delete(importId); } catch { }
                    }
                    else
                    {
                        try { flView.HideElements(new List<ElementId> { importId }); } catch { }
                    }
                }

                var flCtx = new BuiltFloorContext
                {
                    FloorIndex = builtFloors.Count,
                    Level = lvl,
                    PlanView = flView,
                    ElevFt = elevFt,
                    FflM = fflM,
                    ClearWallHeightM = clearWallHeightM,
                    SlabFloor = createdFloorSlab,
                    OuterBoundaryMm = floorOutlineMm
                };
                flCtx.Walls.AddRange(createdWalls);
                flCtx.Rooms.AddRange(createdRoomsForFloor);
                flCtx.Segs.AddRange(segs);
                flCtx.Texts.AddRange(cadTexts);
                builtFloors.Add(flCtx);

                curElevM += fflM;
                lastFloorHeightM = fflM;
            }

            // 10) Create Top Roof Level + 250 mm (25 cm) Concrete Roof Slab!
            MepStatusStrip.Report("Arch from CAD: Creating Roof Level & 25cm Concrete Roof Slab...", 90);
            if (opts.CreateRoofLevelAndSlab && report.FloorsCreated > 0)
            {
                double roofElevFt = RevitUnitHelper.MmToFeet(curElevM * 1000.0);
                Level roofLvl = FindOrCreateLevelAtElevation(doc, roofElevFt, "Roof", out bool createdRoof, renameIfReused: opts.CleanUnusedTemplateLevels);
                if (roofLvl != null)
                {
                    usedLevelIds.Add(roofLvl.Id);
                    if (createdRoof) report.LevelsCreated++;
                    FindOrCreateFloorPlanForLevel(doc, roofLvl, floorPlanVft);
                    report.CreatedLevelNames.Add($"{roofLvl.Name} ({curElevM:0.00} m)");

                    createdRoofLevel = roofLvl;
                    if (lastOuterBoundaryMm != null && lastOuterBoundaryMm.Count >= 3 && concreteSlabType != null)
                    {
                        createdRoofSlab = CreateConcreteFloorSlabElement(doc, lastOuterBoundaryMm, concreteSlabType, roofLvl);
                        if (createdRoofSlab != null)
                        {
                            report.SlabsCreated++;
                            report.CreatedArchElementIds.Add(createdRoofSlab.Id);
                        }
                    }
                }
            }

            // 10A-10D) Auto-detect & build Stairs, Elevators & Shafts, Sloped Vehicle Ramps, Car Entries & Slab Openings
            //          (Completely additive — ZERO modification to extracted CAD Walls or Doors!)
            if (builtFloors.Count > 0)
            {
                doc.Regenerate();
                BuildVerticalCirculationAndVehicleAccess(
                    doc, builtFloors, createdRoofLevel, createdRoofSlab,
                    wallType, concreteSlabType, opts, report);
            }

            // 10E) Remove leftover default template levels (e.g. Level 2 @ 4.0m) when creating a brand-new clean project
            if (opts.CleanUnusedTemplateLevels && usedLevelIds.Count > 0)
                RemoveUnusedDefaultTemplateLevels(doc, usedLevelIds);

            // 11) Prepare clean Architectural 3D Preview View ("3D - Arch from CAD") with Section Box off!
            if (opts.AutoOpen3DAndZoomExtents && report.FloorsCreated > 0)
            {
                View3D v3d = EnsureArchPreview3DView(doc);
                if (v3d != null) report.Preview3DViewId = v3d.Id;
            }

            return report;
        }

        /// <summary>
        /// Finds or creates a clean Isometric 3D View ("3D - Arch from CAD") configured with Fine detail,
        /// Shaded with Edges, and no Section Box clipping so the full multi-floor building is immediately visible.
        /// </summary>
        private static View3D EnsureArchPreview3DView(Document doc)
        {
            if (doc == null) return null;
            const string targetName = "3D - Arch from CAD";

            try
            {
                var existing3Ds = new FilteredElementCollector(doc)
                    .OfClass(typeof(View3D))
                    .Cast<View3D>()
                    .Where(v => !v.IsTemplate && !v.IsPerspective)
                    .ToList();

                View3D v3d = existing3Ds.FirstOrDefault(v => string.Equals(v.Name, targetName, StringComparison.OrdinalIgnoreCase));
                if (v3d == null)
                {
                    ViewFamilyType vft3D = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);

                    if (vft3D != null)
                    {
                        v3d = View3D.CreateIsometric(doc, vft3D.Id);
                        if (v3d != null)
                        {
                            try { v3d.Name = targetName; } catch { }
                        }
                    }
                }

                if (v3d == null)
                    v3d = existing3Ds.FirstOrDefault(v => string.Equals(v.Name, "{3D}", StringComparison.OrdinalIgnoreCase)) ?? existing3Ds.FirstOrDefault();

                if (v3d != null)
                {
                    try { v3d.ViewTemplateId = ElementId.InvalidElementId; } catch { }
                    try { v3d.DetailLevel = ViewDetailLevel.Fine; } catch { }
                    try { v3d.DisplayStyle = DisplayStyle.ShadingWithEdges; } catch { }
                    try { v3d.Discipline = ViewDiscipline.Architectural; } catch { }
                    try { if (v3d.IsSectionBoxActive) v3d.IsSectionBoxActive = false; } catch { }

                    // Hide imported CAD categories inside 3D preview so the pure Revit architecture shines
                    try
                    {
                        foreach (Category cat in doc.Settings.Categories)
                        {
                            if (cat != null && cat.CategoryType == CategoryType.Model &&
                                (cat.Name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) ||
                                 cat.Name.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (v3d.CanCategoryBeHidden(cat.Id))
                                    v3d.SetCategoryHidden(cat.Id, true);
                            }
                        }
                    }
                    catch { }
                }

                return v3d;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Activates the Architectural 3D View and performs Zoom Extents (ZoomToFit) — MUST be called OUTSIDE any Transaction!
        /// </summary>
        public static bool Activate3DViewAndZoomExtents(
            UIDocument uidoc, ElementId target3DViewId, IList<ElementId> fallbackElementIds = null)
        {
            if (uidoc == null || uidoc.Document == null) return false;
            Document doc = uidoc.Document;

            try
            {
                View3D v3d = (target3DViewId != null && target3DViewId != ElementId.InvalidElementId)
                    ? doc.GetElement(target3DViewId) as View3D
                    : null;

                if (v3d == null)
                {
                    var all3D = new FilteredElementCollector(doc)
                        .OfClass(typeof(View3D))
                        .Cast<View3D>()
                        .Where(v => !v.IsTemplate && !v.IsPerspective)
                        .ToList();
                    v3d = all3D.FirstOrDefault(v => string.Equals(v.Name, "3D - Arch from CAD", StringComparison.OrdinalIgnoreCase))
                        ?? all3D.FirstOrDefault(v => string.Equals(v.Name, "{3D}", StringComparison.OrdinalIgnoreCase))
                        ?? all3D.FirstOrDefault();
                }

                if (v3d == null) return false;

                // Activate synchronously so GetOpenUIViews() immediately includes this 3D view for ZoomToFit()
                bool activatedSync = false;
                try
                {
                    uidoc.ActiveView = v3d;
                    activatedSync = true;
                }
                catch
                {
                    try { uidoc.RequestViewChange(v3d); } catch { }
                }

                if (activatedSync)
                {
                    try
                    {
                        var openUiViews = uidoc.GetOpenUIViews();
                        UIView targetUiView = openUiViews.FirstOrDefault(uv => uv.ViewId == v3d.Id);
                        if (targetUiView != null)
                        {
                            targetUiView.ZoomToFit();
                        }
                        else if (fallbackElementIds != null && fallbackElementIds.Count > 0)
                        {
                            uidoc.ShowElements(fallbackElementIds);
                        }
                        uidoc.RefreshActiveView();
                    }
                    catch { }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Creates a 100% BRAND-NEW, CLEAN Revit Project (.rvt) from an installed Architectural/Metric .rte template
        /// (completely isolated from any currently open Revit project!), saves it to requestedSavePath, closes the
        /// background document, and opens it visibly in Revit via OpenAndActivateDocument so DWG import, StairsEditScope,
        /// Rooms, and 3D Zoom Extents all execute cleanly on the brand-new file!
        /// MUST be called OUTSIDE any Transaction!
        /// </summary>
        public static bool CreateAndOpenCleanProjectForCad(
            UIApplication uiApp,
            string requestedSavePath,
            out UIDocument newUiDoc,
            out string actualSavedPath,
            out string errorMsg)
        {
            newUiDoc = null;
            actualSavedPath = "";
            errorMsg = "";

            if (uiApp == null || uiApp.Application == null)
            {
                errorMsg = "Revit UIApplication is not available.";
                return false;
            }

            Autodesk.Revit.ApplicationServices.Application app = uiApp.Application;
            Document freshDoc = null;
            try
            {
                string tplPath = FindBestArchitecturalTemplateRte(app);
                if (!string.IsNullOrEmpty(tplPath) && File.Exists(tplPath))
                {
                    try { freshDoc = app.NewProjectDocument(tplPath); }
                    catch { freshDoc = null; }
                }

                if (freshDoc == null)
                    freshDoc = app.NewProjectDocument(UnitSystem.Metric);

                if (freshDoc == null)
                {
                    errorMsg = "Revit could not initialize a new clean project document.";
                    return false;
                }

                // Save the brand-new clean document to the requested .rvt file path first
                if (!TrySaveStandaloneRvtFile(freshDoc, requestedSavePath, out actualSavedPath, out string saveErr))
                {
                    try { freshDoc.Close(false); } catch { }
                    errorMsg = $"Could not save new clean .rvt file: {saveErr}";
                    return false;
                }

                // Close background document handle BEFORE opening it visibly in Revit UI
                try { freshDoc.Close(false); } catch { }
                freshDoc = null;

                // Open and activate the brand-new clean .rvt project (old open project stays 100% untouched!)
                newUiDoc = uiApp.OpenAndActivateDocument(actualSavedPath);
                if (newUiDoc == null || newUiDoc.Document == null)
                {
                    errorMsg = "Created clean .rvt file, but failed to activate it in Revit.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                try { freshDoc?.Close(false); } catch { }
                errorMsg = ex.Message;
                return false;
            }
        }

        private static string FindBestArchitecturalTemplateRte(Autodesk.Revit.ApplicationServices.Application app)
        {
            var roots = new List<string>();
            try
            {
                if (!string.IsNullOrWhiteSpace(app.DefaultProjectTemplate) && File.Exists(app.DefaultProjectTemplate))
                {
                    string lowDef = app.DefaultProjectTemplate.ToLowerInvariant();
                    if (lowDef.Contains("arch") || lowDef.Contains("defaultmetric") || lowDef.Contains("default_m"))
                        return app.DefaultProjectTemplate;
                }
            }
            catch { }

            string ver = app?.VersionNumber ?? "";
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrEmpty(ver))
                roots.Add(Path.Combine(progData, "Autodesk", $"RVT {ver}", "Templates"));

            string[] years = { "2027", "2026", "2025", "2024", "2023", "2022", "2021", "2020" };
            foreach (string y in years)
                roots.Add(Path.Combine(progData, "Autodesk", $"RVT {y}", "Templates"));

            string[] preferredGlobs =
            {
                "*DefaultMetric*.rte",
                "*Architectural*Default*Metric*.rte",
                "*Metric*Architectural*.rte",
                "*Default-Metric*.rte",
                "*Default_M*.rte",
                "*Architectural*.rte",
                "default.rte",
                "*.rte"
            };

            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                foreach (string g in preferredGlobs)
                {
                    try
                    {
                        var hits = Directory.GetFiles(root, g, SearchOption.AllDirectories)
                            .Where(p =>
                            {
                                string fn = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                                return !fn.Contains("struct") && !fn.Contains("plumb") && !fn.Contains("electr") && !fn.Contains("mech") && !fn.Contains("system");
                            })
                            .OrderByDescending(p => p.IndexOf("metric", StringComparison.OrdinalIgnoreCase) >= 0)
                            .ThenByDescending(p => p.IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0)
                            .ToList();
                        if (hits.Count > 0) return hits[0];
                    }
                    catch { }
                }
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(app.DefaultProjectTemplate) && File.Exists(app.DefaultProjectTemplate))
                    return app.DefaultProjectTemplate;
            }
            catch { }

            return "";
        }

        private static void RemoveUnusedDefaultTemplateLevels(Document doc, HashSet<ElementId> usedLevelIds)
        {
            if (doc == null || usedLevelIds == null || usedLevelIds.Count == 0) return;
            try
            {
                var unusedLevels = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .Where(lv => !usedLevelIds.Contains(lv.Id))
                    .Select(lv => lv.Id)
                    .ToList();

                foreach (ElementId lid in unusedLevels)
                {
                    try { doc.Delete(lid); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Saves the built Architectural Revit Model as a standalone .rvt project file — MUST be called OUTSIDE any Transaction!
        /// </summary>
        public static bool TrySaveStandaloneRvtFile(
            Document doc, string requestedPath, out string actualSavedPath, out string errorMsg)
        {
            actualSavedPath = "";
            errorMsg = "";
            if (doc == null)
            {
                errorMsg = "No active Revit document.";
                return false;
            }

            try
            {
                string finalPath = (requestedPath ?? "").Trim();
                if (string.IsNullOrWhiteSpace(finalPath))
                {
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
                        desktop = Path.GetTempPath();
                    finalPath = Path.Combine(desktop, $"Arch_From_CAD_{DateTime.Now:yyyyMMdd_HHmm}.rvt");
                }

                if (!finalPath.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
                    finalPath += ".rvt";

                string parentDir = Path.GetDirectoryName(finalPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                    Directory.CreateDirectory(parentDir);

                var saveOpts = new SaveAsOptions
                {
                    OverwriteExistingFile = true,
                    Compact = true,
                    MaximumBackups = 1
                };

                if (doc.IsWorkshared)
                {
                    saveOpts.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
                }

                try
                {
                    doc.SaveAs(finalPath, saveOpts);
                    actualSavedPath = finalPath;
                    return true;
                }
                catch (Exception firstEx)
                {
                    // Fallback if target file is locked by another Revit session: save with timestamp suffix
                    string dir = Path.GetDirectoryName(finalPath) ?? Path.GetTempPath();
                    string baseName = Path.GetFileNameWithoutExtension(finalPath);
                    string altPath = Path.Combine(dir, $"{baseName}_{DateTime.Now:HHmmss}.rvt");
                    try
                    {
                        doc.SaveAs(altPath, saveOpts);
                        actualSavedPath = altPath;
                        return true;
                    }
                    catch
                    {
                        errorMsg = firstEx.Message;
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        // =====================================================================
        // CAD GEOMETRY EXTRACTION (Revit ImportInstance + Pure C# DXF Parser)
        // =====================================================================
        private static void ExtractGeometryFromImportInstance(
            Document doc, ImportInstance impInst, List<CadSeg2D> segs, List<CadArc2D> arcs)
        {
            var gOpts = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
            GeometryElement rootGeo = impInst.get_Geometry(gOpts);
            if (rootGeo == null) return;
            ExtractGeoRecursive(doc, rootGeo, Transform.Identity, segs, arcs);
        }

        private static void ExtractGeoRecursive(
            Document doc, GeometryElement geoEl, Transform tr, List<CadSeg2D> segs, List<CadArc2D> arcs)
        {
            foreach (GeometryObject obj in geoEl)
            {
                if (obj is GeometryInstance gi)
                {
                    GeometryElement symGeo = gi.GetSymbolGeometry();
                    if (symGeo != null)
                        ExtractGeoRecursive(doc, symGeo, tr.Multiply(gi.Transform), segs, arcs);
                }
                else if (obj is Line ln)
                {
                    string layer = GetGraphicsStyleLayerName(doc, ln.GraphicsStyleId);
                    XYZ a = tr.OfPoint(ln.GetEndPoint(0));
                    XYZ b = tr.OfPoint(ln.GetEndPoint(1));
                    var s = new CadSeg2D
                    {
                        A = new MepPt2D(RevitUnitHelper.FeetToMm(a.X), RevitUnitHelper.FeetToMm(a.Y)),
                        B = new MepPt2D(RevitUnitHelper.FeetToMm(b.X), RevitUnitHelper.FeetToMm(b.Y)),
                        Layer = layer
                    };
                    if (s.LengthMm >= 80.0 && s.LengthMm <= 120000.0) segs.Add(s);
                }
                else if (obj is PolyLine pl)
                {
                    string layer = GetGraphicsStyleLayerName(doc, pl.GraphicsStyleId);
                    IList<XYZ> coords = pl.GetCoordinates();
                    for (int i = 0; i < coords.Count - 1; i++)
                    {
                        XYZ a = tr.OfPoint(coords[i]);
                        XYZ b = tr.OfPoint(coords[i + 1]);
                        var s = new CadSeg2D
                        {
                            A = new MepPt2D(RevitUnitHelper.FeetToMm(a.X), RevitUnitHelper.FeetToMm(a.Y)),
                            B = new MepPt2D(RevitUnitHelper.FeetToMm(b.X), RevitUnitHelper.FeetToMm(b.Y)),
                            Layer = layer
                        };
                        if (s.LengthMm >= 80.0 && s.LengthMm <= 120000.0) segs.Add(s);
                    }
                }
                else if (obj is Arc arc)
                {
                    string layer = GetGraphicsStyleLayerName(doc, arc.GraphicsStyleId);
                    XYZ ctr = tr.OfPoint(arc.Center);
                    double radMm = RevitUnitHelper.FeetToMm(arc.Radius);
                    if (radMm >= 550.0 && radMm <= 1450.0)
                    {
                        arcs.Add(new CadArc2D
                        {
                            Center = new MepPt2D(RevitUnitHelper.FeetToMm(ctr.X), RevitUnitHelper.FeetToMm(ctr.Y)),
                            RadiusMm = radMm,
                            Layer = layer
                        });
                    }
                }
            }
        }

        private static string GetGraphicsStyleLayerName(Document doc, ElementId styleId)
        {
            if (styleId == null || styleId == ElementId.InvalidElementId) return "";
            try
            {
                if (doc.GetElement(styleId) is GraphicsStyle gs && gs.GraphicsStyleCategory != null)
                    return gs.GraphicsStyleCategory.Name ?? "";
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Pure C# DXF Parser: extracts TEXT & MTEXT (exact CAD room names & XY locations) + optional fallback LINEs/ARCs!
        /// </summary>
        private static void ParseDxfRoomTextsAndFallbackGeometry(
            string dxfPath, double unitToMm, List<CadText2D> texts, List<CadSeg2D> fallbackSegs, List<CadArc2D> fallbackArcs)
        {
            try
            {
                string[] lines = File.ReadAllLines(dxfPath);
                bool inEntities = false;
                string curType = "";
                string curLayer = "";
                double x1 = 0, y1 = 0, x2 = 0, y2 = 0, rad = 0;
                string textBuf = "";

                Action flushEntity = () =>
                {
                    if ((curType == "TEXT" || curType == "MTEXT") && !string.IsNullOrWhiteSpace(textBuf))
                    {
                        string clean = CleanCadMtextFormatting(textBuf);
                        if (!string.IsNullOrWhiteSpace(clean) && clean.Length <= 64)
                        {
                            texts.Add(new CadText2D
                            {
                                PtMm = new MepPt2D(x1 * unitToMm, y1 * unitToMm),
                                Text = clean,
                                Layer = curLayer
                            });
                        }
                    }
                    else if (curType == "LINE" && fallbackSegs != null)
                    {
                        var seg = new CadSeg2D
                        {
                            A = new MepPt2D(x1 * unitToMm, y1 * unitToMm),
                            B = new MepPt2D(x2 * unitToMm, y2 * unitToMm),
                            Layer = curLayer
                        };
                        if (seg.LengthMm >= 80.0 && seg.LengthMm <= 120000.0) fallbackSegs.Add(seg);
                    }
                    else if (curType == "ARC" && fallbackArcs != null)
                    {
                        double rMm = rad * unitToMm;
                        if (rMm >= 550.0 && rMm <= 1450.0)
                            fallbackArcs.Add(new CadArc2D { Center = new MepPt2D(x1 * unitToMm, y1 * unitToMm), RadiusMm = rMm, Layer = curLayer });
                    }
                };

                for (int i = 0; i + 1 < lines.Length; i += 2)
                {
                    string code = lines[i].Trim();
                    string val = lines[i + 1].Trim();

                    if (code == "2" && val == "ENTITIES") { inEntities = true; continue; }
                    if (inEntities && code == "0" && val == "ENDSEC") { flushEntity(); break; }
                    if (!inEntities) continue;

                    if (code == "0")
                    {
                        flushEntity();
                        curType = val.ToUpperInvariant();
                        curLayer = "";
                        x1 = y1 = x2 = y2 = rad = 0;
                        textBuf = "";
                        continue;
                    }

                    if (code == "8") curLayer = val;
                    else if (code == "10") double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out x1);
                    else if (code == "20") double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out y1);
                    else if (code == "11") double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out x2);
                    else if (code == "21") double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out y2);
                    else if (code == "40") double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out rad);
                    else if (code == "3" || code == "1") textBuf += val;
                }
            }
            catch { }
        }

        private static string CleanCadMtextFormatting(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Replace("\\P", " ").Replace("\\p", " ");
            s = Regex.Replace(s, @"\\[A-Za-z][^;]*;", "");
            s = s.Replace("{", "").Replace("}", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            // Ignore pure numeric dimensions like "3.50" or "4200"
            if (double.TryParse(s.Replace("m", "").Replace("mm", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                return "";
            return s;
        }

        // =====================================================================
        // WALL CENTERLINE DETECTION (Parallel Double-Line Pairs + Layer Filter)
        // =====================================================================
        private static List<CadSeg2D> DetectWallCenterlinesFromCadSegments(List<CadSeg2D> allSegs)
        {
            // Prefer segments on wall/arch layers if present, otherwise evaluate all architectural segments
            var wallLayerSegs = allSegs.Where(s0 =>
            {
                string l = (s0.Layer ?? "").ToLowerInvariant();
                return l.Contains("wall") || l.Contains("arch") || l.Contains("part") || l.Contains("mur") || l.Contains("جدار");
            }).ToList();

            var pool = wallLayerSegs.Count >= 6 ? wallLayerSegs : allSegs.Where(s0 =>
            {
                string l = (s0.Layer ?? "").ToLowerInvariant();
                return !l.Contains("dim") && !l.Contains("grid") && !l.Contains("axis") && !l.Contains("furn") && !l.Contains("hatch") && !l.Contains("text");
            }).ToList();
            if (pool.Count < 4) pool = allSegs;

            var centerlines = new List<CadSeg2D>();
            var used = new bool[pool.Count];

            // 1) Pair parallel double-line wall faces spaced 85 mm – 420 mm apart
            for (int i = 0; i < pool.Count; i++)
            {
                if (used[i] || pool[i].LengthMm < 250.0) continue;
                var s1 = pool[i];
                double len1 = s1.LengthMm;
                double ux = (s1.B.X - s1.A.X) / len1;
                double uy = (s1.B.Y - s1.A.Y) / len1;
                double nx = -uy, ny = ux;

                int bestJ = -1;
                double bestScore = double.MaxValue;
                double bestOvMin = 0, bestOvMax = 0, bestSignedDist = 0;

                for (int j = i + 1; j < pool.Count; j++)
                {
                    if (used[j] || pool[j].LengthMm < 250.0) continue;
                    var s2 = pool[j];
                    double len2 = s2.LengthMm;
                    double vx = (s2.B.X - s2.A.X) / len2;
                    double vy = (s2.B.Y - s2.A.Y) / len2;

                    // Parallel within ~3 degrees
                    if (Math.Abs(ux * vx + uy * vy) < 0.998) continue;

                    double signedD = (s2.A.X - s1.A.X) * nx + (s2.A.Y - s1.A.Y) * ny;
                    double absD = Math.Abs(signedD);
                    if (absD < 85.0 || absD > 420.0) continue;

                    double t2a = (s2.A.X - s1.A.X) * ux + (s2.A.Y - s1.A.Y) * uy;
                    double t2b = (s2.B.X - s1.A.X) * ux + (s2.B.Y - s1.A.Y) * uy;
                    double min2 = Math.Min(t2a, t2b);
                    double max2 = Math.Max(t2a, t2b);
                    double ovMin = Math.Max(0.0, min2);
                    double ovMax = Math.Min(len1, max2);
                    double ovLen = ovMax - ovMin;
                    if (ovLen < 220.0) continue;

                    double score = absD - (ovLen * 0.02);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestJ = j;
                        bestOvMin = Math.Min(0.0, min2);
                        bestOvMax = Math.Max(len1, max2);
                        bestSignedDist = signedD;
                    }
                }

                if (bestJ >= 0)
                {
                    used[i] = true;
                    used[bestJ] = true;
                    double halfOff = bestSignedDist * 0.5;
                    var ca = new MepPt2D(s1.A.X + ux * bestOvMin + nx * halfOff, s1.A.Y + uy * bestOvMin + ny * halfOff);
                    var cb = new MepPt2D(s1.A.X + ux * bestOvMax + nx * halfOff, s1.A.Y + uy * bestOvMax + ny * halfOff);
                    centerlines.Add(new CadSeg2D { A = ca, B = cb, Layer = s1.Layer });
                }
            }

            // 2) Fallback: if CAD used single-line walls on wall layers (fewer than 4 paired walls), use wall-layer segments directly!
            if (centerlines.Count < 4)
            {
                centerlines.Clear();
                foreach (var s in pool)
                {
                    if (s.LengthMm >= 300.0) centerlines.Add(s);
                }
            }

            // 3) Deduplicate nearly identical centerlines
            var dedup = new List<CadSeg2D>();
            foreach (var c in centerlines)
            {
                var mid = new MepPt2D((c.A.X + c.B.X) * 0.5, (c.A.Y + c.B.Y) * 0.5);
                bool dup = dedup.Any(e0 =>
                {
                    var em = new MepPt2D((e0.A.X + e0.B.X) * 0.5, (e0.A.Y + e0.B.Y) * 0.5);
                    return em.DistanceTo(mid) < 140.0 && Math.Abs(e0.LengthMm - c.LengthMm) < 250.0;
                });
                if (!dup) dedup.Add(c);
            }
            return dedup;
        }

        private static bool TryFindNearestWallForPoint(
            List<Wall> walls, MepPt2D ptMm, double maxDistMm, out Wall bestWall, out XYZ bestPtOnWall)
        {
            bestWall = null;
            bestPtOnWall = XYZ.Zero;
            double bestDistFt = RevitUnitHelper.MmToFeet(maxDistMm);

            foreach (var w in walls)
            {
                LocationCurve lc = w.Location as LocationCurve;
                if (lc == null || lc.Curve == null) continue;
                double zFt = lc.Curve.GetEndPoint(0).Z;
                XYZ q = new XYZ(RevitUnitHelper.MmToFeet(ptMm.X), RevitUnitHelper.MmToFeet(ptMm.Y), zFt);
                IntersectionResult ir = lc.Curve.Project(q);
                if (ir == null) continue;
                double d = ir.XYZPoint.DistanceTo(q);
                if (d < bestDistFt)
                {
                    bestDistFt = d;
                    bestWall = w;
                    bestPtOnWall = ir.XYZPoint;
                }
            }
            return bestWall != null;
        }

        private static List<MepPt2D> ComputeOuterSlabEnvelopeMm(List<CadSeg2D> wallSegs, List<CadSeg2D> allSegs)
        {
            var src = wallSegs.Count >= 3 ? wallSegs : allSegs;
            if (src.Count == 0) return null;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var s in src)
            {
                if (s.A.X < minX) minX = s.A.X; if (s.B.X < minX) minX = s.B.X;
                if (s.A.Y < minY) minY = s.A.Y; if (s.B.Y < minY) minY = s.B.Y;
                if (s.A.X > maxX) maxX = s.A.X; if (s.B.X > maxX) maxX = s.B.X;
                if (s.A.Y > maxY) maxY = s.A.Y; if (s.B.Y > maxY) maxY = s.B.Y;
            }
            if (maxX - minX < 500.0 || maxY - minY < 500.0) return null;

            // Pad outer slab edge 120mm to support exterior walls cleanly
            double pad = 120.0;
            return new List<MepPt2D>
            {
                new MepPt2D(minX - pad, minY - pad),
                new MepPt2D(maxX + pad, minY - pad),
                new MepPt2D(maxX + pad, maxY + pad),
                new MepPt2D(minX - pad, maxY + pad)
            };
        }

        private static string MatchCadTextToRevitRoom(Room rm, List<CadText2D> cadTexts, double elevFt)
        {
            if (rm == null || cadTexts == null || cadTexts.Count == 0) return "";
            double testZFt = elevFt + RevitUnitHelper.MmToFeet(1000.0);

            foreach (var ct in cadTexts)
            {
                XYZ p = new XYZ(RevitUnitHelper.MmToFeet(ct.PtMm.X), RevitUnitHelper.MmToFeet(ct.PtMm.Y), testZFt);
                try
                {
                    if (rm.IsPointInRoom(p))
                        return ct.Text;
                }
                catch { }
            }

            // Fallback: closest CAD text within room's 2D bounding box
            BoundingBoxXYZ bb = rm.get_BoundingBox(null);
            if (bb != null)
            {
                double x1 = RevitUnitHelper.FeetToMm(bb.Min.X), y1 = RevitUnitHelper.FeetToMm(bb.Min.Y);
                double x2 = RevitUnitHelper.FeetToMm(bb.Max.X), y2 = RevitUnitHelper.FeetToMm(bb.Max.Y);
                var ctr = new MepPt2D((x1 + x2) * 0.5, (y1 + y2) * 0.5);
                var hit = cadTexts
                    .Where(t0 => t0.PtMm.X >= x1 && t0.PtMm.X <= x2 && t0.PtMm.Y >= y1 && t0.PtMm.Y <= y2)
                    .OrderBy(t0 => t0.PtMm.DistanceTo(ctr))
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(hit.Text)) return hit.Text;
            }
            return "";
        }

        // =====================================================================
        // NATIVE REVIT LEVEL / VIEW / SLAB (250mm) / WALL / DOOR HELPERS
        // =====================================================================
        private static Level FindOrCreateLevelAtElevation(
            Document doc, double elevFt, string desiredName, out bool created, bool renameIfReused = false)
        {
            created = false;
            var existingLevels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            Level match = existingLevels.FirstOrDefault(lv => Math.Abs(lv.Elevation - elevFt) < RevitUnitHelper.MmToFeet(50.0));
            if (match != null)
            {
                if (renameIfReused && !string.IsNullOrWhiteSpace(desiredName) &&
                    !string.Equals(match.Name, desiredName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        bool nameTaken = existingLevels.Any(x => x.Id != match.Id && string.Equals(x.Name, desiredName.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (!nameTaken) match.Name = desiredName.Trim();
                    }
                    catch { }
                }
                return match;
            }

            try
            {
                Level nl = Level.Create(doc, elevFt);
                if (nl != null)
                {
                    created = true;
                    string clean = string.IsNullOrWhiteSpace(desiredName) ? $"Level {existingLevels.Count + 1}" : desiredName.Trim();
                    var usedNames = new HashSet<string>(existingLevels.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
                    string finalName = clean;
                    int idx = 2;
                    while (usedNames.Contains(finalName)) { finalName = $"{clean} ({idx++})"; }
                    try { nl.Name = finalName; } catch { }
                    return nl;
                }
            }
            catch { }
            return existingLevels.FirstOrDefault();
        }

        private static ViewPlan FindOrCreateFloorPlanForLevel(Document doc, Level lvl, ViewFamilyType floorPlanVft)
        {
            var existing = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .FirstOrDefault(v0 => !v0.IsTemplate && v0.ViewType == ViewType.FloorPlan && v0.GenLevel != null && v0.GenLevel.Id == lvl.Id);
            if (existing != null) return existing;

            if (floorPlanVft == null) return null;
            try { return ViewPlan.Create(doc, floorPlanVft.Id, lvl.Id); }
            catch { return null; }
        }

        private static FloorType EnsureConcreteSlabFloorType(Document doc, double thicknessMm)
        {
            string targetName = $"MEP AUTO BIM - Concrete Slab {thicknessMm:0}mm";
            var allFloors = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>()
                .Where(ft => !ft.IsFoundationSlab)
                .ToList();

            FloorType existing = allFloors.FirstOrDefault(ft => string.Equals(ft.Name, targetName, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            FloorType baseFt = allFloors.FirstOrDefault(ft => ft.Name.IndexOf("concrete", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? allFloors.FirstOrDefault(ft => ft.Name.IndexOf("generic", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? allFloors.FirstOrDefault();
            if (baseFt == null) return null;

            try
            {
                FloorType dup = baseFt.Duplicate(targetName) as FloorType;
                if (dup != null)
                {
                    CompoundStructure cs = dup.GetCompoundStructure();
                    if (cs != null && cs.LayerCount > 0)
                    {
                        double targetFt = RevitUnitHelper.MmToFeet(thicknessMm);
                        IList<CompoundStructureLayer> layers = cs.GetLayers();
                        // Set primary structural layer to exact 250 mm (25 cm) & keep total thickness = 250 mm
                        ElementId matId = layers[0].MaterialId;
                        var singleLayer = new List<CompoundStructureLayer>
                        {
                            new CompoundStructureLayer(targetFt, MaterialFunctionAssignment.Structure, matId)
                        };
                        cs.SetLayers(singleLayer);
                        dup.SetCompoundStructure(cs);
                    }
                    return dup;
                }
            }
            catch { }
            return baseFt;
        }

        private static Floor CreateConcreteFloorSlabElement(Document doc, List<MepPt2D> loopMm, FloorType floorType, Level lvl)
        {
            if (loopMm == null || loopMm.Count < 3 || floorType == null || lvl == null) return null;
            try
            {
                double zFt = lvl.Elevation;
#if REVIT2022_OR_GREATER
                var cl = new CurveLoop();
                for (int i = 0; i < loopMm.Count; i++)
                {
                    var a = loopMm[i];
                    var b = loopMm[(i + 1) % loopMm.Count];
                    cl.Append(Line.CreateBound(
                        new XYZ(RevitUnitHelper.MmToFeet(a.X), RevitUnitHelper.MmToFeet(a.Y), zFt),
                        new XYZ(RevitUnitHelper.MmToFeet(b.X), RevitUnitHelper.MmToFeet(b.Y), zFt)));
                }
                return Floor.Create(doc, new List<CurveLoop> { cl }, floorType.Id, lvl.Id);
#else
                var ca = new CurveArray();
                for (int i = 0; i < loopMm.Count; i++)
                {
                    var a = loopMm[i];
                    var b = loopMm[(i + 1) % loopMm.Count];
                    ca.Append(Line.CreateBound(
                        new XYZ(RevitUnitHelper.MmToFeet(a.X), RevitUnitHelper.MmToFeet(a.Y), zFt),
                        new XYZ(RevitUnitHelper.MmToFeet(b.X), RevitUnitHelper.MmToFeet(b.Y), zFt)));
                }
                return doc.Create.NewFloor(ca, floorType, lvl, true);
#endif
            }
            catch { return null; }
        }

        // =====================================================================
        // STAIRS, ELEVATORS & SHAFTS, VEHICLE RAMPS, CAR ENTRIES & SLAB OPENINGS (v3.5.0)
        // =====================================================================
        private static void BuildVerticalCirculationAndVehicleAccess(
            Document doc,
            List<BuiltFloorContext> builtFloors,
            Level roofLevel,
            Floor roofSlab,
            WallType wallType,
            FloorType concreteSlabType,
            ArchFromCadOptions opts,
            ArchFromCadReport report)
        {
            var allElevatorShaftsAcrossBuilding = new List<ArchRectZoneMm>();

            for (int i = 0; i < builtFloors.Count; i++)
            {
                var fl = builtFloors[i];
                bool hasNextFloor = (i + 1) < builtFloors.Count;
                Level upperLevel = hasNextFloor ? builtFloors[i + 1].Level : roofLevel;
                Floor upperSlab = hasNextFloor ? builtFloors[i + 1].SlabFloor : roofSlab;

                // 1) DETECT STAIRS (Parallel tread clusters + STAIR layers + STAIR text/rooms)
                var floorStairs = opts.CreateStairsAndOpenings
                    ? DetectStairZonesOnFloor(fl)
                    : new List<ArchRectZoneMm>();

                if (opts.CreateStairsAndOpenings && floorStairs.Count > 0 && upperLevel != null)
                {
                    foreach (var st in floorStairs)
                    {
                        // Queue native Revit Stair to be created cleanly via StairsEditScope immediately after tx.Commit()
                        report.PendingNativeStairs.Add(new PendingNativeStairSpec
                        {
                            BaseLevelId = fl.Level.Id,
                            TopLevelId = upperLevel.Id,
                            MinXMm = st.MinX,
                            MinYMm = st.MinY,
                            MaxXMm = st.MaxX,
                            MaxYMm = st.MaxY,
                            BaseElevFt = fl.Level.Elevation,
                            TopElevFt = upperLevel.Elevation,
                            RunAlongX = st.PrimaryAlongX,
                            IsSwitchback = st.IsSwitchback,
                            Label = $"{st.Label} ({fl.Level.Name} -> {upperLevel.Name})"
                        });

                        // Cut real Stairwell Opening in the upper floor's 25cm concrete slab!
                        if (upperSlab != null && CutFloorSlabOpening(doc, upperSlab, st.MinX, st.MinY, st.MaxX, st.MaxY))
                            report.StairOpeningsCut++;
                    }
                }

                // 2) DETECT ELEVATORS & ELEVATOR SHAFTS (CAD "X" cross-diagonals + ELEV/LIFT layers + text/rooms)
                if (opts.CreateElevatorsAndShafts)
                {
                    var floorElevs = DetectElevatorShaftsOnFloor(fl, floorStairs);
                    foreach (var ev in floorElevs)
                    {
                        if (!allElevatorShaftsAcrossBuilding.Any(e0 => e0.OverlapsOrNear(ev, 700.0)))
                            allElevatorShaftsAcrossBuilding.Add(ev);
                    }
                }

                // 3) DETECT & BUILD VEHICLE RAMPS (25cm Sloped Concrete Slab + Upper Floor Slab Opening!)
                var floorRamps = opts.CreateVehicleRampsAndOpenings
                    ? DetectVehicleRampsOnFloor(fl, floorStairs, allElevatorShaftsAcrossBuilding)
                    : new List<ArchRectZoneMm>();

                if (opts.CreateVehicleRampsAndOpenings && floorRamps.Count > 0 && upperLevel != null && concreteSlabType != null)
                {
                    foreach (var rm in floorRamps)
                    {
                        Floor rampSlab = CreateSlopedConcreteRampSlab(doc, rm, concreteSlabType, fl.Level, upperLevel);
                        if (rampSlab != null)
                        {
                            report.RampsCreated++;
                            report.CreatedArchElementIds.Add(rampSlab.Id);

                            // Cut Ramp Opening in the upper floor slab so cars drive smoothly between levels!
                            if (upperSlab != null && CutFloorSlabOpening(doc, upperSlab, rm.MinX, rm.MinY, rm.MaxX, rm.MaxY))
                                report.RampOpeningsCut++;
                        }
                    }
                }

                // 4) DETECT & BUILD CAR ENTRIES / GARAGE OPENINGS (Text/Layer + Ramp Perimeter Entry + Wide Garage Gaps)
                if (opts.CreateCarEntries)
                {
                    var carEntries = DetectCarEntriesOnFloor(fl, floorRamps);
                    foreach (var ce in carEntries)
                    {
                        if (BuildCarEntryOpeningAndGate(doc, fl, ce, report))
                            report.CarEntriesCreated++;
                    }
                }
            }

            // 5) BUILD UNIFIED MULTI-FLOOR ELEVATOR SHAFTS, INTERMEDIATE SLAB OPENINGS, GUIDE RAILS & 3D ELEVATOR CABS!
            if (opts.CreateElevatorsAndShafts && allElevatorShaftsAcrossBuilding.Count > 0)
            {
                double topShaftZFt = roofLevel != null
                    ? roofLevel.Elevation
                    : (builtFloors[builtFloors.Count - 1].ElevFt + RevitUnitHelper.MmToFeet(builtFloors[builtFloors.Count - 1].FflM * 1000.0));

                for (int eIdx = 0; eIdx < allElevatorShaftsAcrossBuilding.Count; eIdx++)
                {
                    var shaft = allElevatorShaftsAcrossBuilding[eIdx];
                    var baseFl = builtFloors[0];

                    // Cut real Elevator Shaft Opening in EVERY intermediate floor slab above the pit floor!
                    for (int fi = 1; fi < builtFloors.Count; fi++)
                    {
                        var fl = builtFloors[fi];
                        if (fl.SlabFloor != null && CutFloorSlabOpening(doc, fl.SlabFloor, shaft.MinX, shaft.MinY, shaft.MaxX, shaft.MaxY))
                            report.ElevatorShaftOpeningsCut++;
                    }

                    // Ensure shaft enclosure walls exist on floors that don't already have walls around the shaft (never duplicates existing walls!)
                    if (wallType != null)
                    {
                        foreach (var fl in builtFloors)
                            EnsureMissingElevatorShaftWalls(doc, fl, shaft, wallType, report);
                    }

                    // Place realistic 3D Elevator Cab on lowest floor inside shaft + vertical guide rails running full building height!
                    XYZ cabPt = new XYZ(
                        RevitUnitHelper.MmToFeet(shaft.CenterX),
                        RevitUnitHelper.MmToFeet(shaft.CenterY),
                        baseFl.ElevFt);
                    Element cabEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                        doc, baseFl.PlanView, StandardMepFamilyKind.ElevatorCab, "",
                        cabPt, baseFl.Level, 0.0, $"ELEV-{eIdx + 1:00}",
                        $"Auto Elevator Shaft ({shaft.WidthX:0}x{shaft.HeightY:0}mm)", "ARCH-CAD",
                        overrideWidthMm: Math.Max(1100.0, shaft.WidthX - 240.0),
                        overrideDepthMm: Math.Max(1100.0, shaft.HeightY - 240.0),
                        draw2DSymbol: false);

                    if (cabEl != null)
                    {
                        report.ElevatorsCreated++;
                        report.CreatedArchElementIds.Add(cabEl.Id);
                    }

                    CreateElevatorShaftGuideRails3D(doc, shaft, baseFl.ElevFt, topShaftZFt);
                }
            }
        }

        // ---------------------------------------------------------------------
        // A) STAIR DETECTION (Parallel Treads + STAIR Layer + STAIR Text/Rooms)
        // ---------------------------------------------------------------------
        private static List<ArchRectZoneMm> DetectStairZonesOnFloor(BuiltFloorContext fl)
        {
            var zones = new List<ArchRectZoneMm>();

            // 1) Parallel tread-line clustering (works directly on .dwg & .dxf without needing any text!)
            var treadCands = fl.Segs
                .Where(s => s.LengthMm >= 800.0 && s.LengthMm <= 2600.0)
                .ToList();

            var used = new bool[treadCands.Count];
            for (int i = 0; i < treadCands.Count; i++)
            {
                if (used[i]) continue;
                var s0 = treadCands[i];
                double len0 = s0.LengthMm;
                double ux = (s0.B.X - s0.A.X) / len0;
                double uy = (s0.B.Y - s0.A.Y) / len0;
                double nx = -uy, ny = ux;
                double mid0X = (s0.A.X + s0.B.X) * 0.5;
                double mid0Y = (s0.A.Y + s0.B.Y) * 0.5;

                // Gather parallel segments of similar length aligned along the perpendicular run axis (normal n)
                var clusterIdx = new List<int> { i };
                var projN = new List<(int Idx, double NPos)> { (i, 0.0) };

                for (int j = i + 1; j < treadCands.Count; j++)
                {
                    if (used[j]) continue;
                    var sj = treadCands[j];
                    double lenJ = sj.LengthMm;
                    if (Math.Abs(lenJ - len0) > Math.Max(220.0, len0 * 0.25)) continue;

                    double vx = (sj.B.X - sj.A.X) / lenJ;
                    double vy = (sj.B.Y - sj.A.Y) / lenJ;
                    if (Math.Abs(ux * vx + uy * vy) < 0.994) continue; // parallel within ~6 deg

                    double midJX = (sj.A.X + sj.B.X) * 0.5;
                    double midJY = (sj.A.Y + sj.B.Y) * 0.5;
                    double du = Math.Abs((midJX - mid0X) * ux + (midJY - mid0Y) * uy);
                    double dn = (midJX - mid0X) * nx + (midJY - mid0Y) * ny;

                    if (du <= 280.0 && Math.Abs(dn) <= 6200.0)
                        projN.Add((j, dn));
                }

                if (projN.Count < 5) continue;

                projN.Sort((a, b) => a.NPos.CompareTo(b.NPos));
                // Extract longest contiguous chain with uniform tread spacing 200mm..390mm!
                int bestStart = 0, bestCount = 1;
                int curStart = 0, curCount = 1;
                for (int k = 1; k < projN.Count; k++)
                {
                    double gap = projN[k].NPos - projN[k - 1].NPos;
                    if (gap >= 190.0 && gap <= 400.0)
                    {
                        curCount++;
                        if (curCount > bestCount) { bestCount = curCount; bestStart = curStart; }
                    }
                    else if (gap > 400.0)
                    {
                        curStart = k;
                        curCount = 1;
                    }
                }

                if (bestCount >= 5)
                {
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    for (int k = bestStart; k < bestStart + bestCount; k++)
                    {
                        int idx = projN[k].Idx;
                        used[idx] = true;
                        var seg = treadCands[idx];
                        if (seg.A.X < minX) minX = seg.A.X; if (seg.B.X < minX) minX = seg.B.X;
                        if (seg.A.Y < minY) minY = seg.A.Y; if (seg.B.Y < minY) minY = seg.B.Y;
                        if (seg.A.X > maxX) maxX = seg.A.X; if (seg.B.X > maxX) maxX = seg.B.X;
                        if (seg.A.Y > maxY) maxY = seg.A.Y; if (seg.B.Y > maxY) maxY = seg.B.Y;
                    }

                    bool runAlongX = Math.Abs(nx) >= Math.Abs(ny);
                    // Pad landing space 900mm at run ends so full stair shaft opening is captured cleanly
                    double padX = runAlongX ? 900.0 : 120.0;
                    double padY = runAlongX ? 120.0 : 900.0;
                    zones.Add(new ArchRectZoneMm
                    {
                        MinX = minX - padX, MinY = minY - padY,
                        MaxX = maxX + padX, MaxY = maxY + padY,
                        PrimaryAlongX = runAlongX,
                        IsSwitchback = false,
                        Label = "Stair"
                    });
                }
            }

            // Merge adjacent parallel flights (e.g., U-shaped 2-flight switchback stairwell!)
            zones = MergeNearbyRectZones(zones, 950.0, markMergedAsSwitchback: true);

            // 2) Stair Layer fallback
            var stairLayerSegs = fl.Segs.Where(s =>
            {
                string l = (s.Layer ?? "").ToLowerInvariant();
                return l.Contains("stair") || l.Contains("سلم") || l.Contains("درج");
            }).ToList();
            if (stairLayerSegs.Count >= 4)
            {
                var layerBoxes = ClusterSegmentsIntoBoxes(stairLayerSegs, 1400.0, 1500.0, 9500.0, "Stair");
                foreach (var lb in layerBoxes)
                {
                    if (!zones.Any(z0 => z0.OverlapsOrNear(lb, 1200.0)))
                        zones.Add(lb);
                }
            }

            // 3) Stair Rooms or CAD Text fallback ("STAIR" / "سلم" / "درج")
            foreach (var rm in fl.Rooms)
            {
                string rn = (rm.Name ?? "").ToLowerInvariant();
                if (!(rn.Contains("stair") || rn.Contains("سلم") || rn.Contains("درج"))) continue;
                BoundingBoxXYZ bb = rm.get_BoundingBox(null);
                if (bb == null) continue;
                var z = new ArchRectZoneMm
                {
                    MinX = RevitUnitHelper.FeetToMm(bb.Min.X), MinY = RevitUnitHelper.FeetToMm(bb.Min.Y),
                    MaxX = RevitUnitHelper.FeetToMm(bb.Max.X), MaxY = RevitUnitHelper.FeetToMm(bb.Max.Y),
                    PrimaryAlongX = (bb.Max.X - bb.Min.X) >= (bb.Max.Y - bb.Min.Y),
                    IsSwitchback = Math.Min(RevitUnitHelper.FeetToMm(bb.Max.X - bb.Min.X), RevitUnitHelper.FeetToMm(bb.Max.Y - bb.Min.Y)) >= 2150.0,
                    Label = rm.Name
                };
                if (z.WidthX >= 1400.0 && z.HeightY >= 1400.0 && z.WidthX <= 10000.0 && z.HeightY <= 10000.0 &&
                    !zones.Any(z0 => z0.OverlapsOrNear(z, 1000.0)))
                {
                    zones.Add(z);
                }
            }

            foreach (var ct in fl.Texts)
            {
                string tn = (ct.Text ?? "").ToLowerInvariant();
                if (!(tn.Contains("stair") || tn.Contains("سلم") || tn.Contains("درج"))) continue;
                var probe = new ArchRectZoneMm
                {
                    MinX = ct.PtMm.X - 1800.0, MinY = ct.PtMm.Y - 1200.0,
                    MaxX = ct.PtMm.X + 1800.0, MaxY = ct.PtMm.Y + 1200.0,
                    PrimaryAlongX = true, IsSwitchback = true, Label = ct.Text
                };
                if (!zones.Any(z0 => z0.OverlapsOrNear(probe, 1200.0)))
                    zones.Add(probe);
            }

            // Recompute switchback flag accurately from shaft width perpendicular to run axis
            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                double spanAcross = z.PrimaryAlongX ? z.HeightY : z.WidthX;
                z.IsSwitchback = z.IsSwitchback || spanAcross >= 2150.0;
                zones[i] = z;
            }

            return zones;
        }

        // ---------------------------------------------------------------------
        // B) ELEVATOR SHAFT DETECTION (CAD "X" Diagonals + Layer + Text/Rooms)
        // ---------------------------------------------------------------------
        private static List<ArchRectZoneMm> DetectElevatorShaftsOnFloor(BuiltFloorContext fl, List<ArchRectZoneMm> stairZones)
        {
            var elevs = new List<ArchRectZoneMm>();

            // 1) Classic AutoCAD "X" cross-diagonal shaft symbol (works on both .dwg & .dxf!)
            var diagCands = fl.Segs.Where(s =>
            {
                if (s.LengthMm < 1500.0 || s.LengthMm > 5200.0) return false;
                double dx = Math.Abs(s.B.X - s.A.X);
                double dy = Math.Abs(s.B.Y - s.A.Y);
                // Must be diagonal (not purely horizontal or vertical)
                return dx > s.LengthMm * 0.30 && dy > s.LengthMm * 0.30;
            }).ToList();

            var usedD = new bool[diagCands.Count];
            for (int i = 0; i < diagCands.Count; i++)
            {
                if (usedD[i]) continue;
                var a = diagCands[i];
                double amx = (a.A.X + a.B.X) * 0.5, amy = (a.A.Y + a.B.Y) * 0.5;
                double aux = (a.B.X - a.A.X) / a.LengthMm, auy = (a.B.Y - a.A.Y) / a.LengthMm;

                for (int j = i + 1; j < diagCands.Count; j++)
                {
                    if (usedD[j]) continue;
                    var b = diagCands[j];
                    if (Math.Abs(b.LengthMm - a.LengthMm) > Math.Max(300.0, a.LengthMm * 0.20)) continue;

                    double bmx = (b.A.X + b.B.X) * 0.5, bmy = (b.A.Y + b.B.Y) * 0.5;
                    if (Math.Sqrt((amx - bmx) * (amx - bmx) + (amy - bmy) * (amy - bmy)) > 260.0) continue;

                    double bux = (b.B.X - b.A.X) / b.LengthMm, buy = (b.B.Y - b.A.Y) / b.LengthMm;
                    double dot = Math.Abs(aux * bux + auy * buy);
                    if (dot > 0.72) continue; // Crossing angle between ~44° and 136°

                    double minX = Math.Min(Math.Min(a.A.X, a.B.X), Math.Min(b.A.X, b.B.X));
                    double maxX = Math.Max(Math.Max(a.A.X, a.B.X), Math.Max(b.A.X, b.B.X));
                    double minY = Math.Min(Math.Min(a.A.Y, a.B.Y), Math.Min(b.A.Y, b.B.Y));
                    double maxY = Math.Max(Math.Max(a.A.Y, a.B.Y), Math.Max(b.A.Y, b.B.Y));
                    double wx = maxX - minX, hy = maxY - minY;
                    if (wx < 1200.0 || hy < 1200.0 || wx > 4000.0 || hy > 4000.0) continue;

                    var cand = new ArchRectZoneMm { MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY, PrimaryAlongX = wx >= hy, Label = "Elevator" };
                    if (stairZones.Any(sz => sz.OverlapsOrNear(cand, 200.0))) continue;

                    usedD[i] = true;
                    usedD[j] = true;
                    if (!elevs.Any(e0 => e0.OverlapsOrNear(cand, 400.0)))
                        elevs.Add(cand);
                    break;
                }
            }

            // 2) Elevator Layer fallback
            var elevLayerSegs = fl.Segs.Where(s =>
            {
                string l = (s.Layer ?? "").ToLowerInvariant();
                return l.Contains("elev") || l.Contains("lift") || l.Contains("مصعد") || l.Contains("اسانسير") || l.Contains("أسانسير");
            }).ToList();
            if (elevLayerSegs.Count >= 2)
            {
                foreach (var lb in ClusterSegmentsIntoBoxes(elevLayerSegs, 600.0, 1100.0, 4200.0, "Elevator"))
                {
                    if (!elevs.Any(e0 => e0.OverlapsOrNear(lb, 500.0)) && !stairZones.Any(sz => sz.OverlapsOrNear(lb, 200.0)))
                        elevs.Add(lb);
                }
            }

            // 3) Elevator Rooms & CAD Text fallback
            foreach (var rm in fl.Rooms)
            {
                string rn = (rm.Name ?? "").ToLowerInvariant();
                if (!(rn.Contains("elev") || rn.Contains("lift") || rn.Contains("مصعد") || rn.Contains("اسانسير") || rn.Contains("أسانسير"))) continue;
                BoundingBoxXYZ bb = rm.get_BoundingBox(null);
                if (bb == null) continue;
                var z = new ArchRectZoneMm
                {
                    MinX = RevitUnitHelper.FeetToMm(bb.Min.X), MinY = RevitUnitHelper.FeetToMm(bb.Min.Y),
                    MaxX = RevitUnitHelper.FeetToMm(bb.Max.X), MaxY = RevitUnitHelper.FeetToMm(bb.Max.Y),
                    PrimaryAlongX = (bb.Max.X - bb.Min.X) >= (bb.Max.Y - bb.Min.Y),
                    Label = rm.Name
                };
                if (z.WidthX >= 1100.0 && z.HeightY >= 1100.0 && z.WidthX <= 4500.0 && z.HeightY <= 4500.0 &&
                    !elevs.Any(e0 => e0.OverlapsOrNear(z, 500.0)))
                    elevs.Add(z);
            }

            foreach (var ct in fl.Texts)
            {
                string tn = (ct.Text ?? "").ToLowerInvariant();
                if (!(tn.Contains("elev") || tn.Contains("lift") || tn.Contains("مصعد") || tn.Contains("اسانسير") || tn.Contains("أسانسير"))) continue;
                var z = new ArchRectZoneMm
                {
                    MinX = ct.PtMm.X - 950.0, MinY = ct.PtMm.Y - 950.0,
                    MaxX = ct.PtMm.X + 950.0, MaxY = ct.PtMm.Y + 950.0,
                    PrimaryAlongX = true, Label = ct.Text
                };
                if (!elevs.Any(e0 => e0.OverlapsOrNear(z, 500.0)) && !stairZones.Any(sz => sz.OverlapsOrNear(z, 200.0)))
                    elevs.Add(z);
            }

            return elevs;
        }

        // ---------------------------------------------------------------------
        // C) VEHICLE RAMP DETECTION (RAMP Layer/Text/Rooms + Wide Traction Lines)
        // ---------------------------------------------------------------------
        private static List<ArchRectZoneMm> DetectVehicleRampsOnFloor(
            BuiltFloorContext fl, List<ArchRectZoneMm> stairZones, List<ArchRectZoneMm> elevZones)
        {
            var ramps = new List<ArchRectZoneMm>();

            // 1) Ramp Layer segments
            var rampLayerSegs = fl.Segs.Where(s =>
            {
                string l = (s.Layer ?? "").ToLowerInvariant();
                return l.Contains("ramp") || l.Contains("slope") || l.Contains("رامب") || l.Contains("منحدر");
            }).ToList();
            if (rampLayerSegs.Count >= 2)
            {
                foreach (var lb in ClusterSegmentsIntoBoxes(rampLayerSegs, 2000.0, 2400.0, 42000.0, "Vehicle Ramp"))
                {
                    double minSide = Math.Min(lb.WidthX, lb.HeightY);
                    double maxSide = Math.Max(lb.WidthX, lb.HeightY);
                    if (minSide >= 2200.0 && maxSide >= 5000.0 &&
                        !stairZones.Any(sz => sz.OverlapsOrNear(lb, 300.0)) &&
                        !elevZones.Any(ez => ez.OverlapsOrNear(lb, 300.0)))
                    {
                        ramps.Add(lb);
                    }
                }
            }

            // 2) Wide parallel traction-groove lines (width 2.7m..7.5m, >= 6 parallel lines spaced 150..650mm -> classic AutoCAD car ramp!)
            var wideCrossSegs = fl.Segs.Where(s => s.LengthMm >= 2700.0 && s.LengthMm <= 7600.0).ToList();
            var usedW = new bool[wideCrossSegs.Count];
            for (int i = 0; i < wideCrossSegs.Count; i++)
            {
                if (usedW[i]) continue;
                var s0 = wideCrossSegs[i];
                double len0 = s0.LengthMm;
                double ux = (s0.B.X - s0.A.X) / len0, uy = (s0.B.Y - s0.A.Y) / len0;
                double nx = -uy, ny = ux;
                double m0x = (s0.A.X + s0.B.X) * 0.5, m0y = (s0.A.Y + s0.B.Y) * 0.5;

                var projN = new List<(int Idx, double NPos)> { (i, 0.0) };
                for (int j = i + 1; j < wideCrossSegs.Count; j++)
                {
                    if (usedW[j]) continue;
                    var sj = wideCrossSegs[j];
                    if (Math.Abs(sj.LengthMm - len0) > Math.Max(450.0, len0 * 0.22)) continue;
                    double vx = (sj.B.X - sj.A.X) / sj.LengthMm, vy = (sj.B.Y - sj.A.Y) / sj.LengthMm;
                    if (Math.Abs(ux * vx + uy * vy) < 0.994) continue;
                    double mjx = (sj.A.X + sj.B.X) * 0.5, mjy = (sj.A.Y + sj.B.Y) * 0.5;
                    double du = Math.Abs((mjx - m0x) * ux + (mjy - m0y) * uy);
                    double dn = (mjx - m0x) * nx + (mjy - m0y) * ny;
                    if (du <= 450.0 && Math.Abs(dn) <= 28000.0)
                        projN.Add((j, dn));
                }

                if (projN.Count < 6) continue;
                projN.Sort((a, b) => a.NPos.CompareTo(b.NPos));
                int bestStart = 0, bestCount = 1, curStart = 0, curCount = 1;
                for (int k = 1; k < projN.Count; k++)
                {
                    double gap = projN[k].NPos - projN[k - 1].NPos;
                    if (gap >= 140.0 && gap <= 750.0)
                    {
                        curCount++;
                        if (curCount > bestCount) { bestCount = curCount; bestStart = curStart; }
                    }
                    else if (gap > 750.0) { curStart = k; curCount = 1; }
                }

                if (bestCount >= 6)
                {
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    for (int k = bestStart; k < bestStart + bestCount; k++)
                    {
                        int idx = projN[k].Idx;
                        usedW[idx] = true;
                        var seg = wideCrossSegs[idx];
                        if (seg.A.X < minX) minX = seg.A.X; if (seg.B.X < minX) minX = seg.B.X;
                        if (seg.A.Y < minY) minY = seg.A.Y; if (seg.B.Y < minY) minY = seg.B.Y;
                        if (seg.A.X > maxX) maxX = seg.A.X; if (seg.B.X > maxX) maxX = seg.B.X;
                        if (seg.A.Y > maxY) maxY = seg.A.Y; if (seg.B.Y > maxY) maxY = seg.B.Y;
                    }
                    double maxSide = Math.Max(maxX - minX, maxY - minY);
                    if (maxSide >= 5000.0)
                    {
                        var rZone = new ArchRectZoneMm
                        {
                            MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                            PrimaryAlongX = (maxX - minX) >= (maxY - minY),
                            Label = "Vehicle Ramp"
                        };
                        if (!ramps.Any(r0 => r0.OverlapsOrNear(rZone, 1200.0)) &&
                            !stairZones.Any(sz => sz.OverlapsOrNear(rZone, 300.0)))
                            ramps.Add(rZone);
                    }
                }
            }

            // 3) Ramp Rooms & CAD Text fallback ("RAMP" / "SLOPE" / "رامب" / "منحدر")
            foreach (var rm in fl.Rooms)
            {
                string rn = (rm.Name ?? "").ToLowerInvariant();
                if (!(rn.Contains("ramp") || rn.Contains("رامب") || rn.Contains("منحدر"))) continue;
                BoundingBoxXYZ bb = rm.get_BoundingBox(null);
                if (bb == null) continue;
                var z = new ArchRectZoneMm
                {
                    MinX = RevitUnitHelper.FeetToMm(bb.Min.X), MinY = RevitUnitHelper.FeetToMm(bb.Min.Y),
                    MaxX = RevitUnitHelper.FeetToMm(bb.Max.X), MaxY = RevitUnitHelper.FeetToMm(bb.Max.Y),
                    PrimaryAlongX = (bb.Max.X - bb.Min.X) >= (bb.Max.Y - bb.Min.Y),
                    Label = rm.Name
                };
                if (Math.Max(z.WidthX, z.HeightY) >= 4500.0 && Math.Min(z.WidthX, z.HeightY) >= 2200.0 &&
                    !ramps.Any(r0 => r0.OverlapsOrNear(z, 1200.0)))
                    ramps.Add(z);
            }

            foreach (var ct in fl.Texts)
            {
                string tn = (ct.Text ?? "").ToLowerInvariant();
                if (!(tn.Contains("ramp") || tn.Contains("رامب") || tn.Contains("منحدر"))) continue;
                var probe = new ArchRectZoneMm
                {
                    MinX = ct.PtMm.X - 6000.0, MinY = ct.PtMm.Y - 1900.0,
                    MaxX = ct.PtMm.X + 6000.0, MaxY = ct.PtMm.Y + 1900.0,
                    PrimaryAlongX = true, Label = ct.Text
                };
                if (!ramps.Any(r0 => r0.OverlapsOrNear(probe, 1500.0)) &&
                    !stairZones.Any(sz => sz.OverlapsOrNear(probe, 400.0)))
                    ramps.Add(probe);
            }

            return ramps;
        }

        // ---------------------------------------------------------------------
        // D) CAR ENTRY / GARAGE GATE DETECTION (Text + Ramp Perimeter + Wide Gaps)
        // ---------------------------------------------------------------------
        private static List<(MepPt2D PtMm, double WidthMm, double RotRad, string Label)> DetectCarEntriesOnFloor(
            BuiltFloorContext fl, List<ArchRectZoneMm> floorRamps)
        {
            var entries = new List<(MepPt2D PtMm, double WidthMm, double RotRad, string Label)>();
            if (fl.OuterBoundaryMm == null || fl.OuterBoundaryMm.Count < 4) return entries;

            double bMinX = fl.OuterBoundaryMm.Min(p => p.X);
            double bMaxX = fl.OuterBoundaryMm.Max(p => p.X);
            double bMinY = fl.OuterBoundaryMm.Min(p => p.Y);
            double bMaxY = fl.OuterBoundaryMm.Max(p => p.Y);

            // 1) Explicit CAD text for Car Entry / Garage Gate
            foreach (var ct in fl.Texts)
            {
                string tn = (ct.Text ?? "").ToLowerInvariant();
                bool isCarTxt = tn.Contains("car entry") || tn.Contains("car exit") || tn.Contains("vehicle") ||
                                tn.Contains("garage") || tn.Contains("parking entry") || tn.Contains("gate") ||
                                tn.Contains("مدخل سيارات") || tn.Contains("مخرج سيارات") || tn.Contains("بوابة سيارات") ||
                                tn.Contains("دخول سيارات") || tn.Contains("خروج سيارات") || tn.Contains("جراج");
                if (!isCarTxt) continue;
                if (entries.Any(e0 => e0.PtMm.DistanceTo(ct.PtMm) < 3500.0)) continue;

                // Snap orientation to nearest exterior edge / wall
                double rot = Math.Min(Math.Abs(ct.PtMm.Y - bMinY), Math.Abs(bMaxY - ct.PtMm.Y)) <=
                             Math.Min(Math.Abs(ct.PtMm.X - bMinX), Math.Abs(bMaxX - ct.PtMm.X))
                    ? 0.0 : (Math.PI * 0.5);
                entries.Add((ct.PtMm, 4000.0, rot, ct.Text));
            }

            // 2) Ramp end touching building exterior perimeter -> automatic Car Entry Gate!
            foreach (var rm in floorRamps)
            {
                MepPt2D endA = rm.PrimaryAlongX ? new MepPt2D(rm.MinX, rm.CenterY) : new MepPt2D(rm.CenterX, rm.MinY);
                MepPt2D endB = rm.PrimaryAlongX ? new MepPt2D(rm.MaxX, rm.CenterY) : new MepPt2D(rm.CenterX, rm.MaxY);
                double widthMm = Math.Max(3000.0, Math.Min(6000.0, rm.PrimaryAlongX ? rm.HeightY : rm.WidthX));
                double rot = rm.PrimaryAlongX ? (Math.PI * 0.5) : 0.0;

                foreach (var endPt in new[] { endA, endB })
                {
                    double distEdge = Math.Min(
                        Math.Min(Math.Abs(endPt.X - bMinX), Math.Abs(bMaxX - endPt.X)),
                        Math.Min(Math.Abs(endPt.Y - bMinY), Math.Abs(bMaxY - endPt.Y)));
                    if (distEdge <= 1800.0 && !entries.Any(e0 => e0.PtMm.DistanceTo(endPt) < 3500.0))
                        entries.Add((endPt, widthMm, rot, "Car Entry (Ramp)"));
                }
            }

            return entries;
        }

        // ---------------------------------------------------------------------
        // REVIT BUILDERS: Slab Opening, Sloped Ramp Slab, Shaft Walls, Car Entry, Native Stairs!
        // ---------------------------------------------------------------------
        private static bool CutFloorSlabOpening(
            Document doc, Floor hostFloor, double minXMm, double minYMm, double maxXMm, double maxYMm)
        {
            if (doc == null || hostFloor == null) return false;
            if (maxXMm - minXMm < 400.0 || maxYMm - minYMm < 400.0) return false;
            try
            {
                Level hostLvl = doc.GetElement(hostFloor.LevelId) as Level;
                double zFt = hostLvl != null ? hostLvl.Elevation : 0.0;

                // Slight 40mm inset so opening stays strictly inside slab perimeter
                double x1 = RevitUnitHelper.MmToFeet(minXMm + 40.0);
                double y1 = RevitUnitHelper.MmToFeet(minYMm + 40.0);
                double x2 = RevitUnitHelper.MmToFeet(maxXMm - 40.0);
                double y2 = RevitUnitHelper.MmToFeet(maxYMm - 40.0);
                if (x2 <= x1 + 0.3 || y2 <= y1 + 0.3) return false;

                var ca = new CurveArray();
                XYZ p1 = new XYZ(x1, y1, zFt);
                XYZ p2 = new XYZ(x2, y1, zFt);
                XYZ p3 = new XYZ(x2, y2, zFt);
                XYZ p4 = new XYZ(x1, y2, zFt);
                ca.Append(Line.CreateBound(p1, p2));
                ca.Append(Line.CreateBound(p2, p3));
                ca.Append(Line.CreateBound(p3, p4));
                ca.Append(Line.CreateBound(p4, p1));

                Opening op = doc.Create.NewOpening(hostFloor, ca, true);
                return op != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Builds a real 250 mm (25 cm) Sloped Concrete Vehicle Ramp Slab connecting baseLvl up to topLvl!
        /// Uses native Floor.Create(..., slopeArrow, slope) on Revit 2022-2027 and NewSlab on Revit 2020-2021.
        /// </summary>
        private static Floor CreateSlopedConcreteRampSlab(
            Document doc, ArchRectZoneMm ramp, FloorType slabType, Level baseLvl, Level topLvl)
        {
            if (doc == null || slabType == null || baseLvl == null || topLvl == null) return null;
            try
            {
                double riseFt = topLvl.Elevation - baseLvl.Elevation;
                if (riseFt < RevitUnitHelper.MmToFeet(500.0)) return null;

                double zFt = baseLvl.Elevation;
                double x1 = RevitUnitHelper.MmToFeet(ramp.MinX);
                double y1 = RevitUnitHelper.MmToFeet(ramp.MinY);
                double x2 = RevitUnitHelper.MmToFeet(ramp.MaxX);
                double y2 = RevitUnitHelper.MmToFeet(ramp.MaxY);

                XYZ p1 = new XYZ(x1, y1, zFt);
                XYZ p2 = new XYZ(x2, y1, zFt);
                XYZ p3 = new XYZ(x2, y2, zFt);
                XYZ p4 = new XYZ(x1, y2, zFt);

                XYZ lowMid = ramp.PrimaryAlongX ? new XYZ(x1, (y1 + y2) * 0.5, zFt) : new XYZ((x1 + x2) * 0.5, y1, zFt);
                XYZ highMid = ramp.PrimaryAlongX ? new XYZ(x2, (y1 + y2) * 0.5, zFt) : new XYZ((x1 + x2) * 0.5, y2, zFt);
                double runLenFt = lowMid.DistanceTo(highMid);
                if (runLenFt < RevitUnitHelper.MmToFeet(2000.0)) return null;

                Line slopeArrow = Line.CreateBound(lowMid, highMid);
                double slopeVal = Math.Max(0.04, Math.Min(0.40, riseFt / runLenFt));

#if REVIT2022_OR_GREATER
                var cl = new CurveLoop();
                cl.Append(Line.CreateBound(p1, p2));
                cl.Append(Line.CreateBound(p2, p3));
                cl.Append(Line.CreateBound(p3, p4));
                cl.Append(Line.CreateBound(p4, p1));
                Floor rampFl = Floor.Create(doc, new List<CurveLoop> { cl }, slabType.Id, baseLvl.Id, false, slopeArrow, slopeVal);
#else
                var ca = new CurveArray();
                ca.Append(Line.CreateBound(p1, p2));
                ca.Append(Line.CreateBound(p2, p3));
                ca.Append(Line.CreateBound(p3, p4));
                ca.Append(Line.CreateBound(p4, p1));
                Floor rampFl = doc.Create.NewSlab(ca, baseLvl, slopeArrow, slopeVal, true);
                if (rampFl != null)
                {
                    try { rampFl.FloorType = slabType; } catch { }
                }
#endif
                if (rampFl != null)
                {
                    try
                    {
                        Parameter cm = rampFl.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                        if (cm != null && !cm.IsReadOnly)
                            cm.Set($"Auto Vehicle Ramp ({baseLvl.Name} -> {topLvl.Name} | Slope {slopeVal * 100.0:0.0}%)");
                    }
                    catch { }
                }
                return rampFl;
            }
            catch
            {
                return null;
            }
        }

        private static bool BuildCarEntryOpeningAndGate(
            Document doc, BuiltFloorContext fl, (MepPt2D PtMm, double WidthMm, double RotRad, string Label) ce, ArchFromCadReport report)
        {
            try
            {
                double gateW = Math.Max(3000.0, Math.Min(5600.0, ce.WidthMm));
                double gateH = Math.Min(2900.0, Math.Max(2200.0, (fl.ClearWallHeightM * 1000.0) - 220.0));
                XYZ placePt = new XYZ(RevitUnitHelper.MmToFeet(ce.PtMm.X), RevitUnitHelper.MmToFeet(ce.PtMm.Y), fl.ElevFt);
                double rotRad = ce.RotRad;

                // If an existing exterior wall crosses this car entry, cut a clean rectangular Wall Opening (without modifying Wall extraction!)
                if (TryFindNearestWallForPoint(fl.Walls, ce.PtMm, 1600.0, out Wall hostWall, out XYZ ptOnWall))
                {
                    LocationCurve wlc = hostWall.Location as LocationCurve;
                    if (wlc != null && wlc.Curve != null)
                    {
                        XYZ w0 = wlc.Curve.GetEndPoint(0);
                        XYZ w1 = wlc.Curve.GetEndPoint(1);
                        double wLen = w0.DistanceTo(w1);
                        if (wLen > RevitUnitHelper.MmToFeet(2400.0))
                        {
                            XYZ wDir = (w1 - w0).Normalize();
                            rotRad = Math.Atan2(wDir.Y, wDir.X);
                            double tCenter = wDir.DotProduct(ptOnWall - w0);
                            double halfOpenFt = Math.Min((wLen * 0.44), RevitUnitHelper.MmToFeet(gateW * 0.5));
                            double tA = Math.Max(RevitUnitHelper.MmToFeet(200.0), tCenter - halfOpenFt);
                            double tB = Math.Min(wLen - RevitUnitHelper.MmToFeet(200.0), tCenter + halfOpenFt);
                            if (tB > tA + RevitUnitHelper.MmToFeet(1800.0))
                            {
                                XYZ openBotA = new XYZ(w0.X + wDir.X * tA, w0.Y + wDir.Y * tA, fl.ElevFt);
                                XYZ openTopB = new XYZ(w0.X + wDir.X * tB, w0.Y + wDir.Y * tB, fl.ElevFt + RevitUnitHelper.MmToFeet(gateH));
                                try { doc.Create.NewOpening(hostWall, openBotA, openTopB); } catch { }
                                placePt = new XYZ((openBotA.X + openTopB.X) * 0.5, (openBotA.Y + openTopB.Y) * 0.5, fl.ElevFt);
                            }
                        }
                    }
                }

                Element gateEl = BuiltInStandardFamilyEngine.PlaceStandardMepElement(
                    doc, fl.PlanView, StandardMepFamilyKind.CarEntryGate, "",
                    placePt, fl.Level, rotRad, $"CAR-ENTRY-{report.CarEntriesCreated + 1:00}",
                    $"{ce.Label} ({gateW:0}x{gateH:0}mm)", "ARCH-CAD",
                    overrideWidthMm: gateW, overrideDepthMm: 320.0, draw2DSymbol: false);
                if (gateEl != null)
                {
                    report.CreatedArchElementIds.Add(gateEl.Id);
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureMissingElevatorShaftWalls(
            Document doc, BuiltFloorContext fl, ArchRectZoneMm shaft, WallType wallType, ArchFromCadReport report)
        {
            double wallHeightFt = RevitUnitHelper.MmToFeet(fl.ClearWallHeightM * 1000.0);
            // 3 closed sides of the elevator shaft (-Y back, -X left, +X right), leaving +Y open for elevator landing doors!
            var sides = new[]
            {
                (A: new MepPt2D(shaft.MinX, shaft.MinY), B: new MepPt2D(shaft.MaxX, shaft.MinY)),
                (A: new MepPt2D(shaft.MinX, shaft.MinY), B: new MepPt2D(shaft.MinX, shaft.MaxY)),
                (A: new MepPt2D(shaft.MaxX, shaft.MinY), B: new MepPt2D(shaft.MaxX, shaft.MaxY))
            };

            foreach (var sd in sides)
            {
                var mid = new MepPt2D((sd.A.X + sd.B.X) * 0.5, (sd.A.Y + sd.B.Y) * 0.5);
                if (TryFindNearestWallForPoint(fl.Walls, mid, 380.0, out _, out _))
                    continue; // Wall already extracted from CAD -> DO NOT duplicate or touch it!

                try
                {
                    Line wl = Line.CreateBound(
                        new XYZ(RevitUnitHelper.MmToFeet(sd.A.X), RevitUnitHelper.MmToFeet(sd.A.Y), fl.ElevFt),
                        new XYZ(RevitUnitHelper.MmToFeet(sd.B.X), RevitUnitHelper.MmToFeet(sd.B.Y), fl.ElevFt));
                    Wall w = Wall.Create(doc, wl, wallType.Id, fl.Level.Id, wallHeightFt, 0.0, false, false);
                    if (w != null)
                    {
                        fl.Walls.Add(w);
                        report.WallsCreated++;
                        report.CreatedArchElementIds.Add(w.Id);
                    }
                }
                catch { }
            }
        }

        private static void CreateElevatorShaftGuideRails3D(
            Document doc, ArchRectZoneMm shaft, double botZFt, double topZFt)
        {
            if (topZFt <= botZFt + 1.0) return;
            try
            {
                double railH = topZFt - botZFt;
                double halfR = RevitUnitHelper.MmToFeet(45.0);
                double[] railXs = { RevitUnitHelper.MmToFeet(shaft.MinX + 120.0), RevitUnitHelper.MmToFeet(shaft.MaxX - 120.0) };
                double railY = RevitUnitHelper.MmToFeet(shaft.CenterY);

                var solids = new List<GeometryObject>();
                foreach (double rx in railXs)
                {
                    var cl = new CurveLoop();
                    XYZ a = new XYZ(rx - halfR, railY - halfR, botZFt);
                    XYZ b = new XYZ(rx + halfR, railY - halfR, botZFt);
                    XYZ c = new XYZ(rx + halfR, railY + halfR, botZFt);
                    XYZ d = new XYZ(rx - halfR, railY + halfR, botZFt);
                    cl.Append(Line.CreateBound(a, b));
                    cl.Append(Line.CreateBound(b, c));
                    cl.Append(Line.CreateBound(c, d));
                    cl.Append(Line.CreateBound(d, a));
                    Solid s = GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { cl }, XYZ.BasisZ, railH);
                    if (s != null) solids.Add(s);
                }

                if (solids.Count > 0)
                {
                    DirectShape ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
                    ds.SetShape(solids);
                    try { ds.Name = "Elevator Shaft Guide Rails"; } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds REAL NATIVE REVIT STAIRS (OST_Stairs) using StairsEditScope + StairsRun.CreateStraightRun
        /// (+ automatic U-shaped Switchback Landing via StairsLanding.CreateAutomaticLanding for wide stairwells!).
        /// MUST be called OUTSIDE any active Transaction (right after tx.Commit()).
        /// Falls back gracefully to a stepped 3D DirectShape on OST_Stairs if a template lacks a StairsType.
        /// </summary>
        public static void BuildNativeRevitStairsPostTransaction(Document doc, ArchFromCadReport report)
        {
            if (doc == null || report == null || report.PendingNativeStairs.Count == 0) return;

            foreach (var st in report.PendingNativeStairs)
            {
                bool builtNative = TryCreateSingleNativeRevitStair(doc, st, out ElementId createdStairId);
                if (builtNative)
                {
                    report.StairsCreated++;
                    if (createdStairId != null && createdStairId != ElementId.InvalidElementId)
                        report.CreatedArchElementIds.Add(createdStairId);
                }
                else
                {
                    // Reliable fallback: build stepped 3D concrete stair on OST_Stairs so RevitArchScanner & Life Safety still detect it!
                    if (TryCreateSteppedStairFallbackDirectShape(doc, st, out ElementId fbId))
                    {
                        report.StairsCreated++;
                        if (fbId != null && fbId != ElementId.InvalidElementId)
                            report.CreatedArchElementIds.Add(fbId);
                    }
                }
            }
        }

        private static bool TryCreateSingleNativeRevitStair(
            Document doc, PendingNativeStairSpec spec, out ElementId stairId)
        {
            stairId = ElementId.InvalidElementId;
            if (doc == null || spec == null || spec.BaseLevelId == null || spec.TopLevelId == null) return false;
            if (spec.TopElevFt <= spec.BaseElevFt + RevitUnitHelper.MmToFeet(1000.0)) return false;

            StairsEditScope editScope = null;
            try
            {
                editScope = new StairsEditScope(doc, "MEP AUTO BIM — Create Native Stair");
                ElementId newStairsId = editScope.Start(spec.BaseLevelId, spec.TopLevelId);
                if (newStairsId == null || newStairsId == ElementId.InvalidElementId)
                {
                    editScope.Cancel();
                    editScope.Dispose();
                    return false;
                }

                Stairs stairsEl = doc.GetElement(newStairsId) as Stairs;
                int totalRisers = stairsEl != null ? Math.Max(8, stairsEl.DesiredRisersNumber) : 18;
                double treadDepthFt = (stairsEl != null && stairsEl.ActualTreadDepth > 0.4)
                    ? stairsEl.ActualTreadDepth
                    : RevitUnitHelper.MmToFeet(280.0);
                double riserHeightFt = (spec.TopElevFt - spec.BaseElevFt) / totalRisers;

                double minXFt = RevitUnitHelper.MmToFeet(spec.MinXMm);
                double maxXFt = RevitUnitHelper.MmToFeet(spec.MaxXMm);
                double minYFt = RevitUnitHelper.MmToFeet(spec.MinYMm);
                double maxYFt = RevitUnitHelper.MmToFeet(spec.MaxYMm);
                double spanX = Math.Max(RevitUnitHelper.MmToFeet(1200.0), maxXFt - minXFt);
                double spanY = Math.Max(RevitUnitHelper.MmToFeet(1200.0), maxYFt - minYFt);
                double ctrX = (minXFt + maxXFt) * 0.5;
                double ctrY = (minYFt + maxYFt) * 0.5;

                double alongSpan = spec.RunAlongX ? spanX : spanY;
                double acrossSpan = spec.RunAlongX ? spanY : spanX;
                bool doSwitchback = spec.IsSwitchback && acrossSpan >= RevitUnitHelper.MmToFeet(2150.0);

                using (var stTx = new Transaction(doc, "MEP AUTO BIM — Add Stair Run"))
                {
                    stTx.Start();
                    MepNetworkConnectivityHelper.AttachSilentFailureHandler(stTx);

                    if (doSwitchback)
                    {
                        int risers1 = totalRisers / 2;
                        int risers2 = totalRisers - risers1;
                        double run1Len = Math.Max(RevitUnitHelper.MmToFeet(1500.0), (risers1 - 1) * treadDepthFt);
                        double run2Len = Math.Max(RevitUnitHelper.MmToFeet(1500.0), (risers2 - 1) * treadDepthFt);
                        double flightW = Math.Max(RevitUnitHelper.MmToFeet(950.0), Math.Min(RevitUnitHelper.MmToFeet(1600.0), (acrossSpan - RevitUnitHelper.MmToFeet(220.0)) * 0.5));
                        double latOff = (flightW * 0.5) + RevitUnitHelper.MmToFeet(80.0);

                        double halfMaxLen = Math.Max(run1Len, run2Len) * 0.5;
                        Line line1, line2;
                        if (spec.RunAlongX)
                        {
                            double xStart = ctrX - halfMaxLen;
                            line1 = Line.CreateBound(new XYZ(xStart, ctrY - latOff, 0.0), new XYZ(xStart + run1Len, ctrY - latOff, 0.0));
                            line2 = Line.CreateBound(new XYZ(xStart + run1Len, ctrY + latOff, 0.0), new XYZ(xStart + run1Len - run2Len, ctrY + latOff, 0.0));
                        }
                        else
                        {
                            double yStart = ctrY - halfMaxLen;
                            line1 = Line.CreateBound(new XYZ(ctrX - latOff, yStart, 0.0), new XYZ(ctrX - latOff, yStart + run1Len, 0.0));
                            line2 = Line.CreateBound(new XYZ(ctrX + latOff, yStart + run1Len, 0.0), new XYZ(ctrX + latOff, yStart + run1Len - run2Len, 0.0));
                        }

                        StairsRun r1 = StairsRun.CreateStraightRun(doc, newStairsId, line1, StairsRunJustification.Center);
                        if (r1 != null)
                        {
                            r1.ActualRunWidth = flightW;
                            r1.BaseElevation = 0.0;
                        }

                        StairsRun r2 = StairsRun.CreateStraightRun(doc, newStairsId, line2, StairsRunJustification.Center);
                        if (r2 != null)
                        {
                            r2.ActualRunWidth = flightW;
                            r2.BaseElevation = risers1 * riserHeightFt;
                        }

                        if (r1 != null && r2 != null)
                        {
                            try { StairsLanding.CreateAutomaticLanding(doc, r1.Id, r2.Id); } catch { }
                        }
                    }
                    else
                    {
                        double runLen = Math.Max(RevitUnitHelper.MmToFeet(2000.0), (totalRisers - 1) * treadDepthFt);
                        double flightW = Math.Max(RevitUnitHelper.MmToFeet(1000.0), Math.Min(RevitUnitHelper.MmToFeet(2200.0), acrossSpan - RevitUnitHelper.MmToFeet(120.0)));
                        double halfLen = runLen * 0.5;
                        Line line1 = spec.RunAlongX
                            ? Line.CreateBound(new XYZ(ctrX - halfLen, ctrY, 0.0), new XYZ(ctrX + halfLen, ctrY, 0.0))
                            : Line.CreateBound(new XYZ(ctrX, ctrY - halfLen, 0.0), new XYZ(ctrX, ctrY + halfLen, 0.0));

                        StairsRun r1 = StairsRun.CreateStraightRun(doc, newStairsId, line1, StairsRunJustification.Center);
                        if (r1 != null)
                        {
                            r1.ActualRunWidth = flightW;
                            r1.BaseElevation = 0.0;
                        }
                    }

                    stTx.Commit();
                }

                editScope.Commit(new MepSilentFailurePreprocessor());
                editScope.Dispose();
                editScope = null;
                stairId = newStairsId;
                return doc.GetElement(newStairsId) != null;
            }
            catch
            {
                try
                {
                    if (editScope != null)
                    {
                        if (editScope.IsActive) editScope.Cancel();
                        editScope.Dispose();
                    }
                }
                catch { }
                return false;
            }
        }

        private static bool TryCreateSteppedStairFallbackDirectShape(
            Document doc, PendingNativeStairSpec spec, out ElementId dsId)
        {
            dsId = ElementId.InvalidElementId;
            try
            {
                using (var tx = new Transaction(doc, "MEP AUTO BIM — Stepped Stair 3D"))
                {
                    tx.Start();
                    MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);

                    int steps = 16;
                    double totalH = spec.TopElevFt - spec.BaseElevFt;
                    double stepH = totalH / steps;
                    double x1 = RevitUnitHelper.MmToFeet(spec.MinXMm + 80.0);
                    double x2 = RevitUnitHelper.MmToFeet(spec.MaxXMm - 80.0);
                    double y1 = RevitUnitHelper.MmToFeet(spec.MinYMm + 80.0);
                    double y2 = RevitUnitHelper.MmToFeet(spec.MaxYMm - 80.0);
                    if (x2 <= x1 + 1.0 || y2 <= y1 + 1.0) { tx.RollBack(); return false; }

                    var solids = new List<GeometryObject>();
                    for (int s = 0; s < steps; s++)
                    {
                        double zBot = spec.BaseElevFt + s * stepH;
                        double sx1 = spec.RunAlongX ? (x1 + (x2 - x1) * (s / (double)steps)) : x1;
                        double sx2 = spec.RunAlongX ? (x1 + (x2 - x1) * ((s + 1) / (double)steps)) : x2;
                        double sy1 = spec.RunAlongX ? y1 : (y1 + (y2 - y1) * (s / (double)steps));
                        double sy2 = spec.RunAlongX ? y2 : (y1 + (y2 - y1) * ((s + 1) / (double)steps));

                        var cl = new CurveLoop();
                        cl.Append(Line.CreateBound(new XYZ(sx1, sy1, zBot), new XYZ(sx2, sy1, zBot)));
                        cl.Append(Line.CreateBound(new XYZ(sx2, sy1, zBot), new XYZ(sx2, sy2, zBot)));
                        cl.Append(Line.CreateBound(new XYZ(sx2, sy2, zBot), new XYZ(sx1, sy2, zBot)));
                        cl.Append(Line.CreateBound(new XYZ(sx1, sy2, zBot), new XYZ(sx1, sy1, zBot)));
                        Solid solid = GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { cl }, XYZ.BasisZ, stepH);
                        if (solid != null) solids.Add(solid);
                    }

                    if (solids.Count > 0)
                    {
                        DirectShape ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_Stairs));
                        ds.SetShape(solids);
                        try { ds.Name = spec.Label; } catch { }
                        dsId = ds.Id;
                        tx.Commit();
                        return true;
                    }
                    tx.RollBack();
                }
            }
            catch { }
            return false;
        }

        private static List<ArchRectZoneMm> MergeNearbyRectZones(
            List<ArchRectZoneMm> input, double padMm, bool markMergedAsSwitchback)
        {
            var merged = new List<ArchRectZoneMm>(input);
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < merged.Count; i++)
                {
                    for (int j = i + 1; j < merged.Count; j++)
                    {
                        if (merged[i].OverlapsOrNear(merged[j], padMm))
                        {
                            var a = merged[i];
                            var b = merged[j];
                            double minX = Math.Min(a.MinX, b.MinX), minY = Math.Min(a.MinY, b.MinY);
                            double maxX = Math.Max(a.MaxX, b.MaxX), maxY = Math.Max(a.MaxY, b.MaxY);
                            merged[i] = new ArchRectZoneMm
                            {
                                MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                                PrimaryAlongX = (maxX - minX) >= (maxY - minY),
                                IsSwitchback = markMergedAsSwitchback || a.IsSwitchback || b.IsSwitchback,
                                Label = a.Label
                            };
                            merged.RemoveAt(j);
                            changed = true;
                            break;
                        }
                    }
                    if (changed) break;
                }
            }
            return merged;
        }

        private static List<ArchRectZoneMm> ClusterSegmentsIntoBoxes(
            List<CadSeg2D> segs, double clusterDistMm, double minSpanMm, double maxSpanMm, string label)
        {
            var boxes = new List<ArchRectZoneMm>();
            var visited = new bool[segs.Count];
            for (int i = 0; i < segs.Count; i++)
            {
                if (visited[i]) continue;
                var queue = new Queue<int>();
                queue.Enqueue(i);
                visited[i] = true;
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    var s = segs[cur];
                    if (s.A.X < minX) minX = s.A.X; if (s.B.X < minX) minX = s.B.X;
                    if (s.A.Y < minY) minY = s.A.Y; if (s.B.Y < minY) minY = s.B.Y;
                    if (s.A.X > maxX) maxX = s.A.X; if (s.B.X > maxX) maxX = s.B.X;
                    if (s.A.Y > maxY) maxY = s.A.Y; if (s.B.Y > maxY) maxY = s.B.Y;

                    var sm = new MepPt2D((s.A.X + s.B.X) * 0.5, (s.A.Y + s.B.Y) * 0.5);
                    for (int j = 0; j < segs.Count; j++)
                    {
                        if (visited[j]) continue;
                        var om = new MepPt2D((segs[j].A.X + segs[j].B.X) * 0.5, (segs[j].A.Y + segs[j].B.Y) * 0.5);
                        if (sm.DistanceTo(om) <= clusterDistMm)
                        {
                            visited[j] = true;
                            queue.Enqueue(j);
                        }
                    }
                }

                double wx = maxX - minX, hy = maxY - minY;
                if (Math.Max(wx, hy) >= minSpanMm && Math.Max(wx, hy) <= maxSpanMm)
                {
                    boxes.Add(new ArchRectZoneMm
                    {
                        MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                        PrimaryAlongX = wx >= hy,
                        Label = label
                    });
                }
            }
            return boxes;
        }

        private static WallType ResolveBestArchitecturalWallType(Document doc, double targetThicknessMm)
        {
            var walls = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>()
                .Where(wt => wt.Kind == WallKind.Basic)
                .ToList();
            if (walls.Count == 0) return null;

            double targetFt = RevitUnitHelper.MmToFeet(targetThicknessMm);
            return walls.OrderBy(wt => Math.Abs(wt.Width - targetFt)).FirstOrDefault();
        }

        private static FamilySymbol ResolveDefaultDoorSymbol(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Doors)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault();
        }
    }
}
