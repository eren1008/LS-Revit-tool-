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
        public bool AutoOpen3DAndZoomExtents { get; set; } = true;
        public bool AutoSaveStandaloneRvt { get; set; } = true;
        public string SaveRvtFilePath { get; set; } = "";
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
        public ElementId Preview3DViewId { get; set; } = ElementId.InvalidElementId;
        public string SavedRvtFilePath { get; set; } = "";
        public List<ElementId> CreatedArchElementIds { get; } = new List<ElementId>();
        public List<string> CreatedLevelNames { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();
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

                // 1) Create or reuse Level at exact F.F.L. elevation
                Level lvl = FindOrCreateLevelAtElevation(doc, elevFt, spec.LevelName, out bool createdLvl);
                if (lvl == null) continue;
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
                if (floorOutlineMm != null && floorOutlineMm.Count >= 3 && concreteSlabType != null)
                {
                    if (CreateConcreteFloorSlab(doc, floorOutlineMm, concreteSlabType, lvl))
                        report.SlabsCreated++;
                    lastOuterBoundaryMm = floorOutlineMm;
                }

                doc.Regenerate();

                // 8) Create Native Revit Rooms inside all enclosed wall loops & stamp EXACT Room Names from CAD Text!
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

                curElevM += fflM;
                lastFloorHeightM = fflM;
            }

            // 10) Create Top Roof Level + 250 mm (25 cm) Concrete Roof Slab!
            MepStatusStrip.Report("Arch from CAD: Creating Roof Level & 25cm Concrete Roof Slab...", 90);
            if (opts.CreateRoofLevelAndSlab && report.FloorsCreated > 0)
            {
                double roofElevFt = RevitUnitHelper.MmToFeet(curElevM * 1000.0);
                Level roofLvl = FindOrCreateLevelAtElevation(doc, roofElevFt, "Roof", out bool createdRoof);
                if (roofLvl != null)
                {
                    if (createdRoof) report.LevelsCreated++;
                    FindOrCreateFloorPlanForLevel(doc, roofLvl, floorPlanVft);
                    report.CreatedLevelNames.Add($"{roofLvl.Name} ({curElevM:0.00} m)");

                    if (lastOuterBoundaryMm != null && lastOuterBoundaryMm.Count >= 3 && concreteSlabType != null)
                    {
                        if (CreateConcreteFloorSlab(doc, lastOuterBoundaryMm, concreteSlabType, roofLvl))
                            report.SlabsCreated++;
                    }
                }
            }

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
        private static Level FindOrCreateLevelAtElevation(Document doc, double elevFt, string desiredName, out bool created)
        {
            created = false;
            var existingLevels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            Level match = existingLevels.FirstOrDefault(lv => Math.Abs(lv.Elevation - elevFt) < RevitUnitHelper.MmToFeet(50.0));
            if (match != null) return match;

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

        private static bool CreateConcreteFloorSlab(Document doc, List<MepPt2D> loopMm, FloorType floorType, Level lvl)
        {
            if (loopMm == null || loopMm.Count < 3 || floorType == null || lvl == null) return false;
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
                Floor created = Floor.Create(doc, new List<CurveLoop> { cl }, floorType.Id, lvl.Id);
                return created != null;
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
                Floor created = doc.Create.NewFloor(ca, floorType, lvl, true);
                return created != null;
#endif
            }
            catch { return false; }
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
