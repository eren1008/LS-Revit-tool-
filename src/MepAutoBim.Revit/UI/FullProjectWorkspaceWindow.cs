using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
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
    /// Dedicated Top-Ribbon Workspace for Full-Building Coordinated Design (v3.1.0):
    /// Tab 1: Full HVAC (Roof Chiller -> Pumps -> CHWS/CHWR Piping -> Roof AHUs & CHW FCU Risers + Ducted/Wall Splits + Roof ODUs)
    /// Tab 2: Full Fire (Per-Room Sprinklers/Gas/None + Auto/Client Aligned Multi-Floor Riser + Corridor FHC 30m & Extinguishers 22m)
    /// </summary>
    public class FullProjectWorkspaceWindow : Window
    {
        private static FullProjectWorkspaceWindow _activeInstance;

        private readonly ObservableCollection<MepFloorPlanItem> _floors;
        private readonly ObservableCollection<MepRoomModel> _rooms;
        private readonly WrapPanel _floorCheckWrap;
        private readonly TextBlock _lblStatus;
        private readonly DataGrid _dgHvacMaster;
        private readonly DataGrid _dgFireMaster;
        private readonly WpfComboBox _cmbRoofLevel;

        public static void ShowOrActivate()
        {
            if (_activeInstance != null && _activeInstance.IsLoaded)
            {
                try
                {
                    _activeInstance.RefreshFromRevit();
                    _activeInstance.Activate();
                    return;
                }
                catch { _activeInstance = null; }
            }

            _activeInstance = new FullProjectWorkspaceWindow();
            _activeInstance.Closed += (s, e) => _activeInstance = null;
            _activeInstance.Show();
            _activeInstance.RefreshFromRevit();
        }

        public static void NotifyFloorsUpdated()
        {
            try
            {
                if (_activeInstance != null && _activeInstance.IsLoaded)
                    _activeInstance.Dispatcher.Invoke(() => _activeInstance.RebuildFloorStripAndRoofCombo());
            }
            catch { }
        }

        public FullProjectWorkspaceWindow()
        {
            Title = $"MEP AUTO BIM — Full Project Coordinated Designer (v{LicenseConfig.CurrentVersion})";
            try { var ic = RibbonIconHelper.LoadIcon32("fullproject"); if (ic != null) Icon = ic; } catch { }
            Width = 1040;
            Height = 760;
            MinWidth = 820;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            _floors = MepProjectStateManager.Floors;
            _rooms = MepProjectStateManager.Rooms;

            var root = new DockPanel { LastChildFill = true };

            // Top Banner
            var header = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(14, 24, 38)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(42, 95, 148)),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(14, 10, 14, 10)
            };
            var hGrid = new WpfGrid();
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hTitles = new StackPanel();
            hTitles.Children.Add(new TextBlock
            {
                Text = "FULL PROJECT COORDINATED SUITE — CHILLER → ROOF PLANT → RISERS → ALL FLOORS",
                FontSize = 14.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(95, 195, 255))
            });
            hTitles.Children.Add(new TextBlock
            {
                Text = $"{LicenseConfig.PreparedByCredit}  |  v{LicenseConfig.CurrentVersion}  |  Multi-Floor HVAC (AHU + CHW FCU + Ducted + Wall Split) & Full Building Fire",
                FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(178, 196, 218))
            });
            WpfGrid.SetColumn(hTitles, 0);
            hGrid.Children.Add(hTitles);

            var topBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            topBtns.Children.Add(MakeSmallBtn("All Floors", WpfColor.FromRgb(48, 118, 178), () => SetAllFloors(true)));
            topBtns.Children.Add(MakeSmallBtn("None", WpfColor.FromRgb(80, 88, 102), () => SetAllFloors(false)));
            topBtns.Children.Add(MakeSmallBtn("Create Spaces", WpfColor.FromRgb(38, 132, 104), () => MepProjectStateManager.RunAutoCreateSpacesForCheckedFloors()));
            topBtns.Children.Add(MakeSmallBtn("🔄 Refresh Revit", WpfColor.FromRgb(56, 78, 110), RefreshFromRevit));
            WpfGrid.SetColumn(topBtns, 1);
            hGrid.Children.Add(topBtns);

            header.Child = hGrid;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Floor Strip Bar
            var floorBar = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 34, 44)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(52, 66, 86)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 6, 12, 6)
            };
            _floorCheckWrap = new WrapPanel();
            floorBar.Child = _floorCheckWrap;
            DockPanel.SetDock(floorBar, Dock.Top);
            root.Children.Add(floorBar);

            // Status Footer
            var footer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(52, 66, 86)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 6, 12, 6)
            };
            _lblStatus = new TextBlock
            {
                Text = "Ready — Check all building floors above, customize per-room HVAC or Fire systems below, then click Generate.",
                FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 232, 180)),
                TextWrapping = TextWrapping.Wrap
            };
            footer.Child = _lblStatus;
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            // Main Sub-Tabs: 1) Full HVAC  |  2) Full Fire
            _cmbRoofLevel = new WpfComboBox { Height = 26 };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(_cmbRoofLevel);
            _dgHvacMaster = BuildHvacMasterGrid();
            _dgFireMaster = BuildFireMasterGrid();

            var tabs = new TabControl
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(6)
            };
            tabs.Items.Add(MakeTab("❄️ 1. Full Building HVAC (Chiller → AHU / CHW FCU / Ducted / Wall Split)", BuildFullHvacTab()));
            tabs.Items.Add(MakeTab("🔥 2. Full Building Fire (Sprinklers / Gas / Corridor FHC & Extinguishers)", BuildFullFireTab()));
            root.Children.Add(tabs);

            Content = root;
            RebuildFloorStripAndRoofCombo();
        }

        private void RefreshFromRevit()
        {
            SetStatus("Syncing levels and rooms from active Revit project...");
            RevitExternalEventDispatcher.Enqueue(
                "Sync Full Project Floors & Rooms",
                (app, doc) =>
                {
                    MepProjectStateManager.SyncFloorPlansFromDocument(doc);
                    Dispatcher.Invoke(() =>
                    {
                        RebuildFloorStripAndRoofCombo();
                        _dgHvacMaster.Items.Refresh();
                        _dgFireMaster.Items.Refresh();
                        SetStatus($"✅ Synced {_floors.Count} floor(s) and {_rooms.Count} room(s) from Revit.");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ " + ex.Message));
        }

        private void SetAllFloors(bool check)
        {
            foreach (var f in _floors) f.IsSelected = check;
            RebuildFloorStripAndRoofCombo();
            MepProjectStateManager.TriggerAutoScanForCheckedFloors();
        }

        private void RebuildFloorStripAndRoofCombo()
        {
            _floorCheckWrap.Children.Clear();
            _floorCheckWrap.Children.Add(new TextBlock
            {
                Text = "Building Floors:  ",
                FontWeight = FontWeights.Bold, FontSize = 11.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 200, 255)),
                VerticalAlignment = VerticalAlignment.Center
            });

            if (_floors.Count == 0)
            {
                _floorCheckWrap.Children.Add(new TextBlock
                {
                    Text = "(Click 'Refresh Revit' to load project Floor Plans)",
                    FontSize = 11.0, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 205, 115)),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else
            {
                foreach (var fp in _floors)
                {
                    var captured = fp;
                    var cb = new CheckBox
                    {
                        Content = $"{fp.LevelName} ({fp.ElevationM:0.0}m)",
                        IsChecked = fp.IsSelected,
                        Foreground = WpfBrushes.White,
                        FontSize = 11.0,
                        Margin = new Thickness(0, 2, 14, 2),
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    cb.Checked += (s, e) => { captured.IsSelected = true; MepProjectStateManager.TriggerAutoScanForCheckedFloors(); };
                    cb.Unchecked += (s, e) => { captured.IsSelected = false; MepProjectStateManager.TriggerAutoScanForCheckedFloors(); };
                    _floorCheckWrap.Children.Add(cb);
                }
            }

            // Refresh Roof Level combo
            _cmbRoofLevel.Items.Clear();
            _cmbRoofLevel.Items.Add("Roof Level: Auto-Detect (Roof / Topmost + 4.2m)");
            int bestIdx = 0;
            for (int i = 0; i < _floors.Count; i++)
            {
                var fl = _floors[i];
                _cmbRoofLevel.Items.Add($"Roof Level: {fl.LevelName} ({fl.ElevationM:+0.00;-0.00;0.00} m)");
                if (fl.LevelName.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0) bestIdx = i + 1;
            }
            _cmbRoofLevel.SelectedIndex = bestIdx;
        }

        // =====================================================================
        // TAB 1: FULL BUILDING HVAC (Chiller -> AHU + CHW FCU + Ducted + Wall Split)
        // =====================================================================
        private UIElement BuildFullHvacTab()
        {
            var outer = new WpfGrid { Margin = new Thickness(8) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            // LEFT SIDE: Batch toolbar + Master Room Schedule Grid
            var left = new DockPanel { LastChildFill = true };
            var batchPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            batchPanel.Children.Add(new TextBlock
            {
                Text = "Select rows (Shift/Ctrl+Click) to batch-assign HVAC System or Diffuser across floors:",
                FontSize = 11.0, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 208, 232)),
                Margin = new Thickness(0, 0, 0, 5)
            });

            Action<Action<MepRoomModel>> applySelected = act =>
            {
                var targets = _dgHvacMaster.SelectedItems.Cast<MepRoomModel>().ToList();
                if (targets.Count == 0) targets = _rooms.ToList();
                foreach (var rm in targets) act(rm);
                _dgHvacMaster.Items.Refresh();
            };

            var chipBar = new WrapPanel();
            chipBar.Children.Add(MakeSmallBtn("Central AHU", WpfColor.FromRgb(25, 118, 175), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.CentralAHU)));
            chipBar.Children.Add(MakeSmallBtn("CHW FCU (Water)", WpfColor.FromRgb(14, 140, 185), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.ChilledWaterFCU)));
            chipBar.Children.Add(MakeSmallBtn("Ducted Split", WpfColor.FromRgb(32, 145, 118), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.DuctedSplit)));
            chipBar.Children.Add(MakeSmallBtn("Wall Split", WpfColor.FromRgb(172, 108, 30), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.WallSplit)));
            chipBar.Children.Add(MakeSmallBtn("Unconditioned", WpfColor.FromRgb(85, 92, 104), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.Unconditioned)));
            chipBar.Children.Add(MakeSmallBtn("Linear Slot", WpfColor.FromRgb(65, 95, 145), () => applySelected(r => r.AssignedDiffuserStyle = RoomDiffuserPreference.LinearSlot)));
            chipBar.Children.Add(MakeSmallBtn("Square 600x600", WpfColor.FromRgb(82, 82, 130), () => applySelected(r => r.AssignedDiffuserStyle = RoomDiffuserPreference.Square60x60)));
            batchPanel.Children.Add(chipBar);

            DockPanel.SetDock(batchPanel, Dock.Top);
            left.Children.Add(batchPanel);
            left.Children.Add(_dgHvacMaster);
            WpfGrid.SetColumn(left, 0);
            outer.Children.Add(left);

            // RIGHT SIDE: Roof Plant, Riser Strategy & Generation Controls
            var right = new StackPanel();
            right.Children.Add(MakeSectionTitle("Roof Plant & Riser Configuration"));
            _cmbRoofLevel.Margin = new Thickness(0, 0, 0, 5);
            right.Children.Add(_cmbRoofLevel);

            var cmbStrategy = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbStrategy);
            cmbStrategy.Items.Add("AHU Strategy: Vertical Zone Risers (Left/Center/Right)");
            cmbStrategy.Items.Add("AHU Strategy: Dedicated AHU per Floor (AHU-1→L1, AHU-2→L2...)");
            cmbStrategy.SelectedIndex = 0;
            right.Children.Add(cmbStrategy);

            var cmbRetMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbRetMode);
            cmbRetMode.Items.Add("Return Air: Ducted Ceiling Return + Return Risers");
            cmbRetMode.Items.Add("Return Air: Low-Level Return (@ 350mm) + Return Risers");
            cmbRetMode.Items.Add("Return Air: Free Ceiling Return (No Return Ducts)");
            cmbRetMode.SelectedIndex = 0;
            right.Children.Add(cmbRetMode);

            var pg = MakeParamGrid();
            var txtMaxAhuCfm = MakeParamBox("40000");
            var txtMaxChillerTr = MakeParamBox("150");
            var txtMaxDuctedTr = MakeParamBox("10.0");
            var txtMaxFlexM = MakeParamBox("1.5");
            AddParamRow(pg, 0, "Max CFM per Roof AHU (30k-50k):", txtMaxAhuCfm);
            AddParamRow(pg, 1, "Max Capacity per Chiller (TR):", txtMaxChillerTr);
            AddParamRow(pg, 2, "Max TR per Ducted / CHW FCU:", txtMaxDuctedTr);
            AddParamRow(pg, 3, "Max Flex Duct Length (m <=1.8):", txtMaxFlexM);
            right.Children.Add(WrapCard(pg));

            var chkStandby = MakeCheck("Include N+1 Standby Chiller & CHW Pump on Roof", true);
            var chkChwPipes = MakeCheck("Build CHWS/CHWR Piping (Roof AHUs + CHW FCU Risers)", true);
            var chkRoofOdus = MakeCheck("Place All Split & Ducted Outdoor Units (ODU Farm) on Roof", true);
            var chkVcdFsd = MakeCheck("Include Inline VCDs + Fire/Smoke Dampers (FSD)", true);
            var chkHtmlRep = MakeCheck("Export Full Project Coordination & BOQ Report (HTML/PDF)", true);
            var chkSheets = MakeCheck("Export Dedicated Print Sheets per Floor", true);
            var chkReplace = MakeCheck("Delete previous Full Project HVAC run first", false);
            right.Children.Add(chkStandby);
            right.Children.Add(chkChwPipes);
            right.Children.Add(chkRoofOdus);
            right.Children.Add(chkVcdFsd);
            right.Children.Add(chkHtmlRep);
            right.Children.Add(chkSheets);
            right.Children.Add(chkReplace);

            Func<FullProjectHvacOptions> buildHvacOpts = () =>
            {
                long roofId = -1L;
                int idx = _cmbRoofLevel.SelectedIndex;
                if (idx > 0 && (idx - 1) < _floors.Count) roofId = _floors[idx - 1].LevelElementId;
                HvacReturnMode rm = cmbRetMode.SelectedIndex == 1
                    ? HvacReturnMode.LowReturnDucted
                    : (cmbRetMode.SelectedIndex == 2 ? HvacReturnMode.FreeCeilingReturnNoDuct : HvacReturnMode.CeilingReturnDucted);

                return new FullProjectHvacOptions
                {
                    RoofLevelElementId = roofId,
                    AhuStrategy = cmbStrategy.SelectedIndex == 1 ? FullProjectAhuStrategy.DedicatedAhuPerFloor : FullProjectAhuStrategy.VerticalZoneRisers,
                    MaxCfmPerAhu = Math.Max(5000.0, ParsePos(txtMaxAhuCfm.Text, 40000.0)),
                    MaxTonsPerChiller = Math.Max(30.0, ParsePos(txtMaxChillerTr.Text, 150.0)),
                    MaxTrPerDuctedSplitUnit = Math.Max(2.5, ParsePos(txtMaxDuctedTr.Text, 10.0)),
                    MaxFlexLengthM = Math.Max(0.8, Math.Min(1.8, ParsePos(txtMaxFlexM.Text, 1.5))),
                    ReturnMode = rm,
                    IncludeStandbyChillerAndPumpN1 = chkStandby.IsChecked == true,
                    BuildRoofChilledWaterPiping = chkChwPipes.IsChecked == true,
                    PlaceOutdoorUnitsOnRoof = chkRoofOdus.IsChecked == true,
                    PlaceVolumeControlDamper = chkVcdFsd.IsChecked == true,
                    AutoInsertFsdAtFireWalls = chkVcdFsd.IsChecked == true,
                    ExportHtmlReport = chkHtmlRep.IsChecked == true
                };
            };

            right.Children.Add(MakeActionBtn("🏗️ Generate Full Building HVAC (Chiller → All Floors)", WpfColor.FromRgb(18, 128, 188), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Check at least one floor at the top first."); return; }

                var opts = buildHvacOpts();
                bool createSheet = chkSheets.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;
                var editedRoomsSnap = _rooms.ToList();

                DismissWindowForWork();
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Building HVAC",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.SupplyDiffuser, StandardMepFamilyKind.ReturnGrille,
                            StandardMepFamilyKind.LowReturnGrille, StandardMepFamilyKind.DuctedSplitUnit,
                            StandardMepFamilyKind.VolumeDamperVcd, StandardMepFamilyKind.FireSmokeDamperFsd,
                            StandardMepFamilyKind.WallSplitIndoorUnit, StandardMepFamilyKind.WallSplitOutdoorUnit,
                            StandardMepFamilyKind.LinearSlotDiffuserPlenum,
                            StandardMepFamilyKind.RoofChillerUnit, StandardMepFamilyKind.ChilledWaterPump,
                            StandardMepFamilyKind.RoofAirHandlingUnit, StandardMepFamilyKind.ChilledWaterFcu);
                        BuiltInStandardFamilyEngine.PrebuildLinearSlotDiffuserVariants(app.Application);
                        BuiltInStandardFamilyEngine.PrebuildBeveled45TakeoffVariants(app.Application);
                        if (opts.PlaceVolumeControlDamper) BuiltInStandardFamilyEngine.PrebuildExactSizedVcdVariants(app.Application);

                        bool runFailed = false;
                        MepStatusStrip.Start("Full Project HVAC: Scanning all building floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Full Project HVAC: Preparing per-floor 2D/3D views & sheets...", 8);
                            DedicatedRunSession session = null;
                            FullProjectHvacReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Full Project HVAC"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);

                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(
                                    doc, checkedFloors, MepSystemSheetKind.FullBuildingHvac,
                                    new DedicatedOutputOptions
                                    {
                                        CreateDedicatedFloorPlanAndTemplate = true,
                                        CreatePerFloor3DViews = true,
                                        CreatePrintSheet = createSheet,
                                        IsolateFromBaseArchPlan = true,
                                        OpenEditablePlanFirst = false,
                                        DeletePreviousRunsOfSameSystem = replaceOld
                                    }, scan);

                                rep = AutoFullProjectHvacEngine.BuildFullBuildingCoordinatedHvac(doc, checkedFloors, editedRoomsSnap, scan, opts, session);
                                MepStatusStrip.Report("Full Project HVAC: Finalizing sheets & viewports...", 96);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null)
                            {
                                View tv = (View)session.CombinedMultiFloor3DView ?? (View)session.FirstDedicated3D ?? (View)session.FirstDedicatedPlan;
                                if (tv != null) { try { uidoc.RequestViewChange(tv); } catch { } }
                            }

                            if (rep != null)
                                SetStatus($"✅ Full HVAC ({rep.RunTag}): {rep.ActiveChillersCount}+{rep.StandbyChillersCount} Chillers ({rep.TonsPerChiller:0}TR) | {rep.RoofAhusPlaced} AHUs | {rep.ChwFcuUnitsPlaced} CHW FCUs | {rep.RoofOutdoorUnitsPlaced} Roof ODUs | {rep.TotalBuildingTons:0.#} TR.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Full Project HVAC failed" : "Full Project HVAC Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            right.Children.Add(MakeActionBtn("📊 Export HVAC Schedule Report Only (HTML/PDF)", WpfColor.FromRgb(40, 132, 118), () =>
            {
                var snap = _rooms.ToList();
                if (snap.Count == 0) { SetStatus("⚠️ No rooms scanned yet."); return; }
                var preview = AutoFullProjectHvacEngine.BuildSchedulePreviewOnly(snap, buildHvacOpts());
                string p = AutoFullProjectHvacEngine.ExportFullProjectHtmlReport(preview, openInBrowser: true);
                SetStatus($"✅ HVAC Schedule exported to Desktop: {System.IO.Path.GetFileName(p)}");
            }));

            right.Children.Add(BuildQuick2D3DRow(MepSystemSheetKind.FullBuildingHvac));

            var rScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = right };
            WpfGrid.SetColumn(rScroll, 2);
            outer.Children.Add(rScroll);
            return outer;
        }

        // =====================================================================
        // TAB 2: FULL BUILDING FIRE (Sprinklers / Gas / None + Corridor FHC & FE)
        // =====================================================================
        private UIElement BuildFullFireTab()
        {
            var outer = new WpfGrid { Margin = new Thickness(8) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            // LEFT SIDE: Fire Room Schedule Table (shows blank in Label column when Protection == None!)
            var left = new DockPanel { LastChildFill = true };
            var batchPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            batchPanel.Children.Add(new TextBlock
            {
                Text = "Select rooms (Shift/Ctrl+Click) to assign Fire Protection (None = no sprinklers, stays blank):",
                FontSize = 11.0, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(238, 195, 195)),
                Margin = new Thickness(0, 0, 0, 5)
            });

            Action<RoomFireProtectionKind> applyFireSel = kind =>
            {
                var targets = _dgFireMaster.SelectedItems.Cast<MepRoomModel>().ToList();
                if (targets.Count == 0) targets = _rooms.ToList();
                foreach (var rm in targets) rm.RoomFireProtection = kind;
                _dgFireMaster.Items.Refresh();
            };

            var chipBar = new WrapPanel();
            chipBar.Children.Add(MakeSmallBtn("Sprinklers (NFPA 13)", WpfColor.FromRgb(185, 42, 42), () => applyFireSel(RoomFireProtectionKind.Sprinklers)));
            chipBar.Children.Add(MakeSmallBtn("CO2 (NFPA 12)", WpfColor.FromRgb(138, 46, 155), () => applyFireSel(RoomFireProtectionKind.CO2)));
            chipBar.Children.Add(MakeSmallBtn("FM-200", WpfColor.FromRgb(118, 52, 165), () => applyFireSel(RoomFireProtectionKind.FM200)));
            chipBar.Children.Add(MakeSmallBtn("Novec 1230", WpfColor.FromRgb(90, 68, 175), () => applyFireSel(RoomFireProtectionKind.Novec1230)));
            chipBar.Children.Add(MakeSmallBtn("None (No Sprinkler)", WpfColor.FromRgb(82, 88, 98), () => applyFireSel(RoomFireProtectionKind.None)));
            batchPanel.Children.Add(chipBar);

            DockPanel.SetDock(batchPanel, Dock.Top);
            left.Children.Add(batchPanel);
            left.Children.Add(_dgFireMaster);
            WpfGrid.SetColumn(left, 0);
            outer.Children.Add(left);

            // RIGHT SIDE: Multi-Floor Fire Riser, Corridor FHC & Extinguishers Controls
            var right = new StackPanel();
            right.Children.Add(MakeSectionTitle("Multi-Floor Fire Riser & Corridor Equipment"));

            var cmbRiserMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbRiserMode);
            cmbRiserMode.Items.Add("Fire Riser Entry: Auto-Detect Aligned Vertical Shaft (All Floors)");
            cmbRiserMode.Items.Add("Fire Riser Entry: Client Pick Riser Point in Revit View");
            cmbRiserMode.SelectedIndex = 0;
            right.Children.Add(cmbRiserMode);

            var cmbHazard = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbHazard);
            cmbHazard.Items.Add("Light Hazard — 20.9 m² (4.6m x 4.5m)");
            cmbHazard.Items.Add("Ordinary Hazard — 12.1 m² (3.6m x 3.3m)");
            cmbHazard.Items.Add("Extra Hazard — 9.3 m² (3.0m x 3.0m)");
            cmbHazard.SelectedIndex = 1;
            right.Children.Add(cmbHazard);

            var cmbFhcPipe = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbFhcPipe);
            cmbFhcPipe.Items.Add("FHC Branch Size (100 GPM): 2 inch (50 mm — Default)");
            cmbFhcPipe.Items.Add("FHC Branch Size (100 GPM): 1.5 inch (40 mm)");
            cmbFhcPipe.SelectedIndex = 0;
            right.Children.Add(cmbFhcPipe);

            var pg = MakeParamGrid();
            var txtFeedDn = MakeParamBox("150");
            var txtSubSp = MakeParamBox("20.0");
            var txtCeilLvl = MakeParamBox("2.80");
            var txtMainLvl = MakeParamBox("3.50");
            AddParamRow(pg, 0, "Main Riser / Feed Main (mm | 150=6\"):", txtFeedDn);
            AddParamRow(pg, 1, "Sub-Main Spacing (m):", txtSubSp);
            AddParamRow(pg, 2, "Sprinkler Ceiling Level (m | 0=Auto):", txtCeilLvl);
            AddParamRow(pg, 3, "Main 6\" Pipe Level (m | 0=Auto):", txtMainLvl);
            right.Children.Add(WrapCard(pg));

            var chkFhc = MakeCheck("Auto-detect Corridors on ALL Floors & place FHCs (30m, 5cm proud)", true);
            var chkExt = MakeCheck("Auto-place Fire Extinguishers (22m corridors + rooms > 22m)", true);
            var chkGas = MakeCheck("Auto-build 3D CO2 / FM-200 / Novec rooms (Cylinders Outside Door)", true);
            var chkRep = MakeCheck("Export Multi-Floor Fire Protection Schedule (HTML / PDF)", true);
            var chkSheets = MakeCheck("Export Dedicated Print Sheets per Floor", true);
            var chkReplace = MakeCheck("Delete previous Fire run before regenerating", false);
            right.Children.Add(chkFhc);
            right.Children.Add(chkExt);
            right.Children.Add(chkGas);
            right.Children.Add(chkRep);
            right.Children.Add(chkSheets);
            right.Children.Add(chkReplace);

            right.Children.Add(MakeActionBtn("🔥 Generate Full Building Fire Protection (All Floors)", WpfColor.FromRgb(192, 42, 42), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Check at least one floor at the top first."); return; }

                bool autoRiser = cmbRiserMode.SelectedIndex == 0;
                var opts = new FullProjectFireOptions
                {
                    AutoDetectRiserLocation = autoRiser,
                    HazardClass = (FireHazardClass)Math.Max(0, cmbHazard.SelectedIndex),
                    FeedMainDnMm = ParsePos(txtFeedDn.Text, 150.0),
                    SubMainSpacingM = ParsePos(txtSubSp.Text, 20.0),
                    OverrideSprinklerCeilingLevelM = ParseNonNeg(txtCeilLvl.Text, 2.80),
                    OverrideMainPipeLevelM = ParseNonNeg(txtMainLvl.Text, 3.50),
                    GenerateCorridorFhc = chkFhc.IsChecked == true,
                    FhcBranchDnMm = cmbFhcPipe.SelectedIndex == 1 ? 40.0 : 50.0,
                    GenerateExtinguishers = chkExt.IsChecked == true,
                    GenerateCleanAgentRooms = chkGas.IsChecked == true,
                    ExportHtmlReport = chkRep.IsChecked == true
                };
                bool createSheet = chkSheets.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;
                var editedRoomsSnap = _rooms.ToList();

                DismissWindowForWork();
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Building Fire Protection",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.PendentSprinkler, StandardMepFamilyKind.FireHoseCabinet,
                            StandardMepFamilyKind.FireExtinguisher, StandardMepFamilyKind.TestDrainValve,
                            StandardMepFamilyKind.PressureReducingValve, StandardMepFamilyKind.GasCylinderBank,
                            StandardMepFamilyKind.GasDischargeNozzle, StandardMepFamilyKind.GasReleasingPanel,
                            StandardMepFamilyKind.ManualReleaseAbort, StandardMepFamilyKind.SmokeDetector,
                            StandardMepFamilyKind.HeatDetector, StandardMepFamilyKind.HornStrobeSiren);
                        BuiltInStandardFamilyEngine.PrebuildPipeCrossFittingRfa(app.Application);

                        XYZ pickedRiser = autoRiser
                            ? null
                            : uidoc.Selection.PickPoint("Pick Aligned Multi-Floor Fire Riser Location");

                        bool runFailed = false;
                        MepStatusStrip.Start("Full Building Fire: Scanning all floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Full Building Fire: Preparing dedicated 2D/3D views...", 10);
                            DedicatedRunSession session = null;
                            FullProjectFireReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Full Building Fire Protection"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);

                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(
                                    doc, checkedFloors, MepSystemSheetKind.FireFighting,
                                    new DedicatedOutputOptions
                                    {
                                        CreateDedicatedFloorPlanAndTemplate = true,
                                        CreatePerFloor3DViews = true,
                                        CreatePrintSheet = createSheet,
                                        IsolateFromBaseArchPlan = true,
                                        OpenEditablePlanFirst = false,
                                        DeletePreviousRunsOfSameSystem = replaceOld,
                                        MinTopClipOverrideMm = opts.OverrideMainPipeLevelM > 1.5 ? (opts.OverrideMainPipeLevelM * 1000.0 + 600.0) : 0.0
                                    }, scan);

                                rep = AutoFullProjectFireEngine.BuildFullBuildingFireProtection(
                                    doc, pickedRiser, checkedFloors, editedRoomsSnap, scan, opts, session);

                                MepStatusStrip.Report("Full Building Fire: Finalizing sheets & viewports...", 96);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null)
                            {
                                View tv = (View)session.CombinedMultiFloor3DView ?? (View)session.FirstDedicated3D ?? (View)session.FirstDedicatedPlan;
                                if (tv != null) { try { uidoc.RequestViewChange(tv); } catch { } }
                            }

                            if (rep != null)
                            {
                                int spk = rep.WaterFireReport?.SprinklersPlaced ?? 0;
                                int fhc = rep.WaterFireReport?.FhcPlaced ?? 0;
                                int fe = rep.WaterFireReport?.ExtinguishersPlaced ?? 0;
                                int cyl = rep.CleanAgentReport?.CylindersPlaced ?? 0;
                                SetStatus($"✅ Full Fire ({rep.RunTag}): {spk} Sprinklers | {fhc} Corridor FHC | {fe} Extinguishers | {cyl} Gas Cylinders ({rep.RiserModeLabel}).");
                            }
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Full Building Fire failed" : "Full Building Fire Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            right.Children.Add(BuildQuick2D3DRow(MepSystemSheetKind.FireFighting));

            var rScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = right };
            WpfGrid.SetColumn(rScroll, 2);
            outer.Children.Add(rScroll);
            return outer;
        }

        private DataGrid BuildHvacMasterGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, SelectionMode = DataGridSelectionMode.Extended,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, FontSize = 11.0
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 54, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "HVAC System", ItemsSource = Enum.GetValues(typeof(RoomHvacSystemKind)), SelectedItemBinding = new System.Windows.Data.Binding("AssignedHvacSystem") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 104 });
            dg.Columns.Add(new DataGridTextColumn { Header = "TR", Binding = new System.Windows.Data.Binding("SuggestedTr") { StringFormat = "0.0", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 42, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "CFM", Binding = new System.Windows.Data.Binding("CalculatedCfm") { StringFormat = "0" }, Width = 52, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "Diffuser", ItemsSource = Enum.GetValues(typeof(RoomDiffuserPreference)), SelectedItemBinding = new System.Windows.Data.Binding("AssignedDiffuserStyle") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 80 });
            dg.Columns.Add(new DataGridTextColumn { Header = "Qty", Binding = new System.Windows.Data.Binding("EstimatedDiffuserCount"), Width = 34, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "Riser Zone", ItemsSource = Enum.GetValues(typeof(BuildingRiserZoneKind)), SelectedItemBinding = new System.Windows.Data.Binding("AssignedRiserZone") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 72 });
            return dg;
        }

        private DataGrid BuildFireMasterGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, SelectionMode = DataGridSelectionMode.Extended,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, FontSize = 11.0
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 58, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 48, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Occupancy", Binding = new System.Windows.Data.Binding("Activity"), Width = 82, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "H(m)", Binding = new System.Windows.Data.Binding("CustomRoomHeightM") { StringFormat = "0.00", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 48, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "Protection", ItemsSource = Enum.GetValues(typeof(RoomFireProtectionKind)), SelectedItemBinding = new System.Windows.Data.Binding("RoomFireProtection") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 92 });
            dg.Columns.Add(new DataGridTextColumn { Header = "System Label", Binding = new System.Windows.Data.Binding("FireProtectionDisplay"), Width = 120, IsReadOnly = true, ElementStyle = txtStyle });
            return dg;
        }

        private UIElement BuildQuick2D3DRow(MepSystemSheetKind kind)
        {
            string pfx = AutoSheetAndViewManager.GetSystemPrefix(kind);
            var g = new WpfGrid { Margin = new Thickness(0, 4, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var b2 = MakeActionBtn($"🗺️ Open 2D ({pfx})", WpfColor.FromRgb(32, 132, 96), () => QuickOpen(kind, false));
            var b3 = MakeActionBtn($"🧊 Open 3D ({pfx})", WpfColor.FromRgb(26, 114, 168), () => QuickOpen(kind, true));
            WpfGrid.SetColumn(b2, 0); WpfGrid.SetColumn(b3, 2);
            g.Children.Add(b2); g.Children.Add(b3);
            return g;
        }

        private void QuickOpen(MepSystemSheetKind kind, bool open3D)
        {
            var fl = _floors.FirstOrDefault(f0 => f0.IsSelected) ?? _floors.FirstOrDefault();
            var snap = _floors.Where(f0 => f0.IsSelected).ToList();
            RevitExternalEventDispatcher.Enqueue(
                $"Open {(open3D ? "3D" : "2D")} ({kind})",
                (app, doc) =>
                {
                    var uidoc = app.ActiveUIDocument;
                    if (uidoc == null) return;
                    var scan = snap.Count > 0 ? RevitArchScanner.ScanSelectedLevels(doc, snap) : null;
                    string msg;
                    if (open3D) AutoSheetAndViewManager.OpenOrCreateIsolatedSystem3DView(uidoc, kind, fl, scan, out msg);
                    else AutoSheetAndViewManager.OpenOrCreateIsolatedSystem2DView(uidoc, kind, fl, scan, out msg);
                    SetStatus(msg);
                }, wrapInTransaction: false);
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

        private static TabItem MakeTab(string header, UIElement content) => new TabItem
        {
            Header = new TextBlock { Text = header, FontSize = 11.8, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 3, 6, 3) },
            Content = content
        };

        private static TextBlock MakeSectionTitle(string t) => new TextBlock
        {
            Text = t, FontSize = 12.2, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 200, 255)),
            Margin = new Thickness(0, 0, 0, 6)
        };

        private static WpfGrid MakeParamGrid()
        {
            var g = new WpfGrid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            return g;
        }

        private static WpfTextBox MakeParamBox(string def) => new WpfTextBox
        {
            Text = def, Height = 23, Margin = new Thickness(6, 2, 0, 2),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 28, 36)),
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 230, 175)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 118)),
            FontWeight = FontWeights.Bold, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        private static void AddParamRow(WpfGrid g, int row, string lbl, WpfTextBox box)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBlock { Text = lbl, FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 224, 238)), VerticalAlignment = VerticalAlignment.Center };
            WpfGrid.SetRow(tb, row); WpfGrid.SetColumn(tb, 0);
            WpfGrid.SetRow(box, row); WpfGrid.SetColumn(box, 1);
            g.Children.Add(tb); g.Children.Add(box);
        }

        private static Border WrapCard(UIElement child) => new Border
        {
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(64, 80, 102)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 6),
            Child = child
        };

        private static CheckBox MakeCheck(string text, bool def) => new CheckBox
        {
            Content = text, IsChecked = def, Foreground = WpfBrushes.White,
            FontSize = 11.0, Margin = new Thickness(0, 2, 0, 3)
        };

        private static Button MakeSmallBtn(string text, WpfColor bg, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 24, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 5, 3),
                FontSize = 10.6, FontWeight = FontWeights.SemiBold, Foreground = WpfBrushes.White,
                Background = new WpfSolidColorBrush(bg), BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private static Button MakeActionBtn(string text, WpfColor bg, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 34, Margin = new Thickness(0, 5, 0, 3),
                FontSize = 11.6, FontWeight = FontWeights.SemiBold, Foreground = WpfBrushes.White,
                Background = new WpfSolidColorBrush(bg), BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private static double ParsePos(string txt, double def) =>
            double.TryParse((txt ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v > 0.0 ? v : def;

        private static double ParseNonNeg(string txt, double def) =>
            double.TryParse((txt ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v >= 0.0 ? v : def;
    }
}
