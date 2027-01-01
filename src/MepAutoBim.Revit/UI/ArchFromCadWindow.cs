using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Engines;
using MepAutoBim.Revit.Helpers;
using MepAutoBim.Revit.Licensing;
using MepAutoBim.Revit.Mapping;
using MepAutoBim.Revit.Threading;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfGrid = System.Windows.Controls.Grid;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace MepAutoBim.Revit.UI
{
    /// <summary>
    /// Dedicated Top-Ribbon Tool: "Arch Revit Create from CAD" (v3.1.0)
    /// Converts multi-floor AutoCAD drawings (.dwg / .dxf — one CAD file per floor) into native 3D Revit Architecture:
    /// Levels (exact F.F.L. spacing), 25 cm (250 mm) Concrete Slabs, Walls, Doors, and CAD-Named Rooms!
    /// </summary>
    public class ArchFromCadWindow : Window
    {
        private static ArchFromCadWindow _activeInstance;

        private readonly ObservableCollection<CadFloorImportSpec> _cadFloors = new ObservableCollection<CadFloorImportSpec>();
        private readonly DataGrid _dgCadFloors;
        private readonly TextBlock _lblStatus;

        public static void ShowOrActivate()
        {
            if (_activeInstance != null && _activeInstance.IsLoaded)
            {
                try { _activeInstance.Activate(); return; }
                catch { _activeInstance = null; }
            }
            _activeInstance = new ArchFromCadWindow();
            _activeInstance.Closed += (s, e) => _activeInstance = null;
            _activeInstance.Show();
        }

        public ArchFromCadWindow()
        {
            Title = $"MEP AUTO BIM — Arch Revit Create from CAD (v{LicenseConfig.CurrentVersion})";
            try { var ic = RibbonIconHelper.LoadIcon32("archcad"); if (ic != null) Icon = ic; } catch { }
            Width = 930;
            Height = 755;
            MinWidth = 760;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new DockPanel { LastChildFill = true };

            // Header Banner
            var header = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 28, 42)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(42, 138, 128)),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(14, 10, 14, 10)
            };
            var hStack = new StackPanel();
            hStack.Children.Add(new TextBlock
            {
                Text = "ARCH REVIT — CREATE MULTI-FLOOR ARCHITECTURE FROM CAD (.DWG / .DXF)",
                FontSize = 14.2, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(102, 224, 200))
            });
            hStack.Children.Add(new TextBlock
            {
                Text = "Load one CAD drawing per floor • Choose mm or m • Enter exact F.F.L. heights • Auto-builds 25 cm Concrete Slabs, Walls, Doors & CAD-Named Rooms",
                FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(184, 206, 224))
            });
            header.Child = hStack;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Footer Status
            var footer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(52, 66, 86)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 6, 12, 6)
            };
            _lblStatus = new TextBlock
            {
                Text = "Add CAD floor drawings below (Ground -> Floor 1 -> Floor 2 ...), verify F.F.L. heights & units, then click Create.",
                FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 232, 180)),
                TextWrapping = TextWrapping.Wrap
            };
            footer.Child = _lblStatus;
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            // Main Body
            var body = new DockPanel { LastChildFill = true, Margin = new Thickness(12) };

            // Top Controls Card (CAD Units + Concrete Slab 250mm + Wall Thickness)
            var topCard = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(64, 82, 106)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8)
            };
            var cfgGrid = new WpfGrid();
            cfgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            cfgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cfgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            cfgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cfgGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var unitPanel = new StackPanel();
            unitPanel.Children.Add(new TextBlock { Text = "CAD Drawing Units:", FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 206, 228)), Margin = new Thickness(0, 0, 0, 3) });
            var cmbUnits = new WpfComboBox { Height = 26 };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbUnits);
            cmbUnits.Items.Add("Millimeters (mm)");
            cmbUnits.Items.Add("Meters (m)");
            cmbUnits.SelectedIndex = 0;
            unitPanel.Children.Add(cmbUnits);
            WpfGrid.SetColumn(unitPanel, 0);
            cfgGrid.Children.Add(unitPanel);

            var slabPanel = new StackPanel();
            slabPanel.Children.Add(new TextBlock { Text = "Concrete Slab Thickness (mm | 250 = 25cm):", FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 206, 228)), Margin = new Thickness(0, 0, 0, 3) });
            var txtSlabMm = MakeBox("250");
            slabPanel.Children.Add(txtSlabMm);
            WpfGrid.SetColumn(slabPanel, 2);
            cfgGrid.Children.Add(slabPanel);

            var wallPanel = new StackPanel();
            wallPanel.Children.Add(new TextBlock { Text = "Default Wall Thickness (mm):", FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 206, 228)), Margin = new Thickness(0, 0, 0, 3) });
            var txtWallMm = MakeBox("200");
            wallPanel.Children.Add(txtWallMm);
            WpfGrid.SetColumn(wallPanel, 4);
            cfgGrid.Children.Add(wallPanel);

            topCard.Child = cfgGrid;
            DockPanel.SetDock(topCard, Dock.Top);
            body.Children.Add(topCard);

            // Floor Stack Toolbar
            var toolRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            toolRow.Children.Add(MakeBtn("+ Add CAD Floor (.dwg / .dxf)", WpfColor.FromRgb(32, 145, 118), () => AddCadFloorsDialog(ParsePos(txtSlabMm.Text, 250.0))));
            toolRow.Children.Add(MakeBtn("▲ Move Up", WpfColor.FromRgb(58, 78, 108), () => MoveSelectedFloor(-1)));
            toolRow.Children.Add(MakeBtn("▼ Move Down", WpfColor.FromRgb(58, 78, 108), () => MoveSelectedFloor(+1)));
            toolRow.Children.Add(MakeBtn("✕ Remove Selected", WpfColor.FromRgb(158, 52, 52), RemoveSelectedFloor));
            toolRow.Children.Add(MakeBtn("Clear All", WpfColor.FromRgb(82, 88, 98), () => { _cadFloors.Clear(); RecalculateElevations(); }));
            DockPanel.SetDock(toolRow, Dock.Top);
            body.Children.Add(toolRow);

            // Bottom Options + Standalone .rvt Export Card + Create Button
            var bottomPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var optWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            var chkRoof = MakeCheck("Create Roof Level & 25cm Concrete Roof Slab", true);
            var chkDoors = MakeCheck("Auto-place Doors from CAD Arcs", true);
            var chkRooms = MakeCheck("Auto-create Revit Rooms & match CAD Room Names", true);
            var chkStairs = MakeCheck("Auto-build Stairs + Stairwell Slab Openings", true);
            var chkElevs = MakeCheck("Auto-build Elevators + Shafts & Slab Openings", true);
            var chkRamps = MakeCheck("Auto-build Vehicle Ramps (25cm Sloped) + Slab Openings", true);
            var chkCarEntry = MakeCheck("Auto-build Car Entries / Garage Openings", true);
            var chkDelCad = MakeCheck("Delete raw CAD import after build (unchecked = hide underlay)", false);
            optWrap.Children.Add(chkRoof);
            optWrap.Children.Add(chkDoors);
            optWrap.Children.Add(chkRooms);
            optWrap.Children.Add(chkStairs);
            optWrap.Children.Add(chkElevs);
            optWrap.Children.Add(chkRamps);
            optWrap.Children.Add(chkCarEntry);
            optWrap.Children.Add(chkDelCad);
            bottomPanel.Children.Add(optWrap);

            // Output Standalone .rvt File & 3D Preview Card
            string defaultDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(defaultDesktop) || !Directory.Exists(defaultDesktop))
                defaultDesktop = Path.GetTempPath();
            string defaultRvtPath = Path.Combine(defaultDesktop, "Arch_From_CAD.rvt");

            var outputCard = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 33, 44)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(56, 98, 118)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8)
            };
            var outStack = new StackPanel();
            var outCheckRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
            var chkAutoSaveRvt = MakeCheck("Create Brand-New Clean .rvt Project (Isolated — never mixes with open project!)", true);
            var chkOpen3DZoom = MakeCheck("Auto-open 3D View & Zoom Extents after build", true);
            outCheckRow.Children.Add(chkAutoSaveRvt);
            outCheckRow.Children.Add(chkOpen3DZoom);
            outStack.Children.Add(outCheckRow);

            var pathGrid = new WpfGrid();
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lblOut = new TextBlock
            {
                Text = "Save .rvt Path:  ", FontSize = 10.8,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 206, 228)),
                VerticalAlignment = VerticalAlignment.Center
            };
            var txtSaveRvtPath = new WpfTextBox
            {
                Text = defaultRvtPath, Height = 26, Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 24, 32)),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(145, 232, 190)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 118)),
                FontSize = 10.8, VerticalContentAlignment = VerticalAlignment.Center
            };
            var btnBrowseRvt = MakeBtn("Browse...", WpfColor.FromRgb(42, 112, 168), () =>
            {
                var sfd = new SaveFileDialog
                {
                    Title = "Choose Folder & Filename for Standalone Revit Architectural Model (.rvt)",
                    Filter = "Revit Project (*.rvt)|*.rvt",
                    DefaultExt = ".rvt",
                    AddExtension = true,
                    OverwritePrompt = false,
                    FileName = Path.GetFileName(string.IsNullOrWhiteSpace(txtSaveRvtPath.Text) ? defaultRvtPath : txtSaveRvtPath.Text)
                };
                try
                {
                    string curDir = Path.GetDirectoryName(txtSaveRvtPath.Text);
                    if (!string.IsNullOrEmpty(curDir) && Directory.Exists(curDir))
                        sfd.InitialDirectory = curDir;
                }
                catch { }
                if (sfd.ShowDialog() == true)
                {
                    txtSaveRvtPath.Text = sfd.FileName;
                    chkAutoSaveRvt.IsChecked = true;
                }
            });
            btnBrowseRvt.Height = 26;
            btnBrowseRvt.Margin = new Thickness(0);

            var btnOpenOutFolder = MakeBtn("📂 Open Folder", WpfColor.FromRgb(58, 78, 108), () =>
            {
                try
                {
                    string p = (txtSaveRvtPath.Text ?? "").Trim();
                    if (File.Exists(p))
                        Process.Start("explorer.exe", $"/select,\"{p}\"");
                    else
                    {
                        string dir = Path.GetDirectoryName(p);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            Process.Start("explorer.exe", $"\"{dir}\"");
                    }
                }
                catch { }
            });
            btnOpenOutFolder.Height = 26;
            btnOpenOutFolder.Margin = new Thickness(0);

            chkAutoSaveRvt.Checked += (s, e) => { txtSaveRvtPath.IsEnabled = true; btnBrowseRvt.IsEnabled = true; };
            chkAutoSaveRvt.Unchecked += (s, e) => { txtSaveRvtPath.IsEnabled = false; btnBrowseRvt.IsEnabled = false; };

            WpfGrid.SetColumn(lblOut, 0);
            WpfGrid.SetColumn(txtSaveRvtPath, 1);
            WpfGrid.SetColumn(btnBrowseRvt, 3);
            WpfGrid.SetColumn(btnOpenOutFolder, 5);
            pathGrid.Children.Add(lblOut);
            pathGrid.Children.Add(txtSaveRvtPath);
            pathGrid.Children.Add(btnBrowseRvt);
            pathGrid.Children.Add(btnOpenOutFolder);
            outStack.Children.Add(pathGrid);
            outputCard.Child = outStack;
            bottomPanel.Children.Add(outputCard);

            bottomPanel.Children.Add(new TextBlock
            {
                Text = "Tip: For automatic exact Room Naming from CAD text, import .DXF files (or place a .DXF copy next to your .DWG file). Each CAD file builds a dedicated Revit Floor Level.",
                FontSize = 10.4, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(165, 195, 220)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
            });

            var btnCreate = new Button
            {
                Content = "🏗️ Create Multi-Floor Revit Architecture from CAD (Levels + 25cm Slabs + 3D + Save .rvt)",
                Height = 38, FontSize = 12.2, FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 138, 128)),
                BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand
            };
            btnCreate.Click += (s, e) =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                if (_cadFloors.Count == 0) { SetStatus("⚠️ Please add at least one CAD floor file (.dwg or .dxf) first."); return; }

                RecalculateElevations();
                double slabMm = ParsePos(txtSlabMm.Text, 250.0);
                foreach (var fl in _cadFloors) fl.SlabThicknessMm = slabMm;

                bool createCleanNew = chkAutoSaveRvt.IsChecked == true;
                var opts = new ArchFromCadOptions
                {
                    CadUnits = cmbUnits.SelectedIndex == 1 ? CadUnitKind.Meters : CadUnitKind.Millimeters,
                    ConcreteSlabThicknessMm = slabMm,
                    DefaultWallThicknessMm = ParsePos(txtWallMm.Text, 200.0),
                    CreateRoofLevelAndSlab = chkRoof.IsChecked == true,
                    PlaceDoorsFromArcs = chkDoors.IsChecked == true,
                    CreateRoomsFromEnclosedWalls = chkRooms.IsChecked == true,
                    CreateStairsAndOpenings = chkStairs.IsChecked == true,
                    CreateElevatorsAndShafts = chkElevs.IsChecked == true,
                    CreateVehicleRampsAndOpenings = chkRamps.IsChecked == true,
                    CreateCarEntries = chkCarEntry.IsChecked == true,
                    RemoveRawCadImportAfterBuild = chkDelCad.IsChecked == true,
                    CreateCleanNewProject = createCleanNew,
                    CleanUnusedTemplateLevels = createCleanNew,
                    AutoOpen3DAndZoomExtents = chkOpen3DZoom.IsChecked == true,
                    AutoSaveStandaloneRvt = createCleanNew,
                    SaveRvtFilePath = (txtSaveRvtPath.Text ?? "").Trim()
                };
                var floorsSnap = _cadFloors.ToList();

                DismissWindowForWork();
                RevitExternalEventDispatcher.Enqueue(
                    "Arch Revit Create from CAD",
                    (app, activeDoc) =>
                    {
                        bool runFailed = false;
                        MepStatusStrip.Start($"Arch from CAD: Creating clean Revit project for {floorsSnap.Count} floor(s)...");
                        try
                        {
                            // Prebuild 3D Elevator Cab & Car Entry Gate families outside Transaction
                            BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                                StandardMepFamilyKind.ElevatorCab, StandardMepFamilyKind.CarEntryGate);

                            UIDocument targetUiDoc = app.ActiveUIDocument;
                            Document targetDoc = activeDoc;
                            string cleanSavedPath = "";

                            if (opts.CreateCleanNewProject)
                            {
                                // Create a 100% BRAND-NEW clean empty .rvt project — NEVER touches or mixes with the user's open project!
                                MepStatusStrip.Report("Arch from CAD: Initializing brand-new clean Revit project...", 5);
                                if (!AutoArchFromCadEngine.CreateAndOpenCleanProjectForCad(
                                    app, opts.SaveRvtFilePath, out UIDocument newUiDoc, out cleanSavedPath, out string initErr))
                                {
                                    throw new InvalidOperationException(initErr);
                                }
                                targetUiDoc = newUiDoc;
                                targetDoc = newUiDoc.Document;
                            }
                            else if (targetDoc == null || targetDoc.IsFamilyDocument)
                            {
                                throw new InvalidOperationException("No active Revit project is open. Enable 'Create Brand-New Clean .rvt Project' to generate a new file.");
                            }

                            ArchFromCadReport rep = null;
                            using (var tx = new Transaction(targetDoc, "MEP AUTO BIM — Arch Revit Create from CAD"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                rep = AutoArchFromCadEngine.BuildRevitArchitectureFromCadFloors(targetDoc, floorsSnap, opts);
                                tx.Commit();
                            }

                            // Build native Revit Stairs via StairsEditScope cleanly OUTSIDE any open Transaction!
                            if (opts.CreateStairsAndOpenings && rep != null && rep.PendingNativeStairs.Count > 0)
                            {
                                MepStatusStrip.Report($"Arch from CAD: Building {rep.PendingNativeStairs.Count} native Revit stair(s)...", 89);
                                AutoArchFromCadEngine.BuildNativeRevitStairsPostTransaction(targetDoc, rep);
                            }

                            MepStatusStrip.Report("Arch from CAD: Syncing new floors & rooms...", 92);
                            MepProjectStateManager.SyncFloorPlansFromDocument(targetDoc);
                            FullProjectWorkspaceWindow.NotifyFloorsUpdated();

                            // Open dedicated 3D View & Zoom Extents automatically on the clean new project
                            if (opts.AutoOpen3DAndZoomExtents && targetUiDoc != null)
                            {
                                MepStatusStrip.Report("Arch from CAD: Opening 3D View & Zoom Extents...", 95);
                                AutoArchFromCadEngine.Activate3DViewAndZoomExtents(
                                    targetUiDoc,
                                    rep != null ? rep.Preview3DViewId : ElementId.InvalidElementId,
                                    rep != null ? rep.CreatedArchElementIds : null);
                            }

                            // Final Save of the brand-new clean .rvt file on disk with all walls, slabs, stairs, elevators, ramps & 3D view!
                            if (opts.CreateCleanNewProject)
                            {
                                MepStatusStrip.Report("Arch from CAD: Saving final clean .rvt file...", 98);
                                try { targetDoc.Save(); } catch { }
                                if (rep != null) rep.SavedRvtFilePath = cleanSavedPath;
                            }
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Arch from CAD failed" : "Clean Arch .rvt Created & Saved!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message),
                    allowNoDocument: createCleanNew);
            };
            bottomPanel.Children.Add(btnCreate);

            DockPanel.SetDock(bottomPanel, Dock.Bottom);
            body.Children.Add(bottomPanel);

            // Center Editable CAD Floors DataGrid
            _dgCadFloors = BuildCadFloorsGrid();
            body.Children.Add(_dgCadFloors);

            root.Children.Add(body);
            Content = root;
        }

        private DataGrid BuildCadFloorsGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _cadFloors, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, SelectionMode = DataGridSelectionMode.Single,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, FontSize = 11.4
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Revit Floor / Level Name", Binding = new System.Windows.Data.Binding("LevelName") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 160, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "CAD Drawing File (.dwg / .dxf)", Binding = new System.Windows.Data.Binding("CadFileName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "F.F.L. Height (m)", Binding = new System.Windows.Data.Binding("FloorToFloorHeightM") { StringFormat = "0.00", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 115, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Elevation (m)", Binding = new System.Windows.Data.Binding("ComputedElevationM") { StringFormat = "+0.00;-0.00;0.00" }, Width = 98, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Slab (mm)", Binding = new System.Windows.Data.Binding("SlabThicknessMm") { StringFormat = "0" }, Width = 76, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            return dg;
        }

        private void AddCadFloorsDialog(double defaultSlabMm)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select AutoCAD Floor Drawings (.dwg / .dxf) — One File per Floor",
                Filter = "AutoCAD Drawings (*.dwg;*.dxf)|*.dwg;*.dxf|DXF Files (*.dxf)|*.dxf|DWG Files (*.dwg)|*.dwg",
                Multiselect = true
            };
            if (dlg.ShowDialog() != true) return;

            foreach (string file in dlg.FileNames)
            {
                int idx = _cadFloors.Count;
                string autoLvl = idx == 0 ? "Ground Floor" : $"Floor {idx}";
                double autoFfl = idx == 0 ? 4.00 : 3.50;

                var item = new CadFloorImportSpec
                {
                    CadFilePath = file,
                    LevelName = autoLvl,
                    FloorToFloorHeightM = autoFfl,
                    SlabThicknessMm = defaultSlabMm
                };
                item.PropertyChanged += OnCadFloorItemChanged;
                _cadFloors.Add(item);
            }
            RecalculateElevations();
            SetStatus($"Added {dlg.FileNames.Length} CAD floor file(s). Edit F.F.L. heights as needed.");
        }

        private void OnCadFloorItemChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CadFloorImportSpec.FloorToFloorHeightM))
                RecalculateElevations();
        }

        private void MoveSelectedFloor(int delta)
        {
            int idx = _dgCadFloors.SelectedIndex;
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _cadFloors.Count) return;
            _cadFloors.Move(idx, target);
            _dgCadFloors.SelectedIndex = target;
            RecalculateElevations();
        }

        private void RemoveSelectedFloor()
        {
            int idx = _dgCadFloors.SelectedIndex;
            if (idx < 0 || idx >= _cadFloors.Count) return;
            _cadFloors.RemoveAt(idx);
            RecalculateElevations();
        }

        private void RecalculateElevations()
        {
            double curM = 0.0;
            foreach (var fl in _cadFloors)
            {
                fl.ComputedElevationM = curM;
                curM += fl.FloorToFloorHeightM;
            }
            _dgCadFloors?.Items.Refresh();
        }

        private void DismissWindowForWork()
        {
            try { if (IsLoaded) Close(); } catch { }
        }

        private void SetStatus(string msg)
        {
            if (!IsLoaded) return;
            try
            {
                Dispatcher.Invoke(() =>
                {
                    if (IsLoaded && _lblStatus != null)
                        _lblStatus.Text = msg ?? "";
                });
            }
            catch { }
        }

        private static WpfTextBox MakeBox(string def) => new WpfTextBox
        {
            Text = def, Height = 26,
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 28, 36)),
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 230, 175)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 118)),
            FontWeight = FontWeights.Bold, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        private static Button MakeBtn(string text, WpfColor bg, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 27, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4),
                FontSize = 11.0, FontWeight = FontWeights.SemiBold, Foreground = WpfBrushes.White,
                Background = new WpfSolidColorBrush(bg), BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private static CheckBox MakeCheck(string text, bool def) => new CheckBox
        {
            Content = text, IsChecked = def, Foreground = WpfBrushes.White,
            FontSize = 11.0, Margin = new Thickness(0, 2, 16, 4)
        };

        private static double ParsePos(string txt, double def) =>
            double.TryParse((txt ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v > 0.0 ? v : def;
    }
}
