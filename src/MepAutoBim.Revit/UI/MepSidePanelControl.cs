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
    public class MepSidePanelProvider : IDockablePaneProvider
    {
        public static readonly DockablePaneId PaneId =
            new DockablePaneId(new Guid("E4A91B20-7C4D-4F88-9E12-202700001002"));

        public static MepSidePanelControl PanelInstance { get; private set; }

        public void SetupDockablePane(DockablePaneProviderData data)
        {
            PanelInstance = new MepSidePanelControl();
            data.FrameworkElement = PanelInstance;
            data.InitialState = new DockablePaneState
            {
                DockPosition = DockPosition.Left,
                MinimumWidth = 345
            };
        }
    }

    public class MepSidePanelControl : UserControl
    {
        private readonly ObservableCollection<MepFloorPlanItem> _floors = new ObservableCollection<MepFloorPlanItem>();
        private readonly ObservableCollection<MepRoomModel> _rooms = new ObservableCollection<MepRoomModel>();
        private readonly List<SystemArchSubTabControl> _archSubTabs = new List<SystemArchSubTabControl>();

        private readonly TextBlock _lblStatus;
        private readonly DataGrid _dgHvacAch;
        private readonly DataGrid _dgCleanAgent;
        private readonly DataGrid _dgFullProject;
        private WpfComboBox _cmbFullProjRoofLevel;

        public MepSidePanelControl()
        {
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var header = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(55, 68, 86)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 8, 12, 8)
            };
            var hdrStack = new StackPanel();
            hdrStack.Children.Add(new TextBlock
            {
                Text = "MEP AUTO BIM — 3D Revit Suite",
                FontSize = 14.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });
            hdrStack.Children.Add(new TextBlock
            {
                Text = $"Built-in Standard Families | Dedicated Sheets | v{LicenseConfig.CurrentVersion}",
                FontSize = 10.2,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(155, 175, 200))
            });
            header.Child = hdrStack;
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            var footer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(14, 18, 24)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(55, 68, 86)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            var footStack = new StackPanel();
            _lblStatus = new TextBlock
            {
                Text = !string.IsNullOrEmpty(RevitSilentAutoUpdater.LastAppliedVersionNotice)
                    ? RevitSilentAutoUpdater.LastAppliedVersionNotice
                    : "Ready — Silent Auto-Updater active. Dedicated 2D, 3D & Sheets created automatically.",
                FontSize = 10.8, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 235, 175))
            };
            footStack.Children.Add(_lblStatus);
            footStack.Children.Add(new TextBlock
            {
                Text = LicenseConfig.PreparedByCredit,
                FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 110)),
                Margin = new Thickness(0, 3, 0, 0)
            });
            footer.Child = footStack;
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            _dgHvacAch = BuildHvacAchGrid();
            _dgCleanAgent = BuildCleanAgentGrid();
            _dgFullProject = BuildFullProjectMasterGrid();

            var mainTabs = new TabControl
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(4, 5, 4, 4)
            };

            mainTabs.Items.Add(MakeTab("Full Project", BuildSystemWithArchSubTab("Full Building HVAC (Chiller → Roof → Floors)", BuildFullProjectDesignContent(), MepSystemSheetKind.FullBuildingHvac)));
            mainTabs.Items.Add(MakeTab("Fire", BuildSystemWithArchSubTab("Fire Fighting 3D", BuildFireDesignContent(), MepSystemSheetKind.FireFighting)));
            mainTabs.Items.Add(MakeTab("Other Sys", BuildSystemWithArchSubTab("Gaseous Fire — CO2 / FM-200 / Novec 1230", BuildCleanAgentDesignContent(), MepSystemSheetKind.CleanAgentSuppression)));
            mainTabs.Items.Add(MakeTab("HVAC", BuildSystemWithArchSubTab("HVAC & Smoke 3D", BuildHvacDesignContent(), MepSystemSheetKind.HvacSupply, MepSystemSheetKind.SmokeExtract)));
            mainTabs.Items.Add(MakeTab("Alarm", BuildSystemWithArchSubTab("Fire Alarm, EL & EXIT", BuildAlarmDesignContent(), MepSystemSheetKind.FireAlarmAndLighting)));
            mainTabs.Items.Add(MakeTab("Life Safety", BuildSystemWithArchSubTab("Life Safety BIM", BuildLifeSafetyDesignContent(), MepSystemSheetKind.LifeSafety)));
            mainTabs.Items.Add(MakeTab("About", BuildAboutTab()));

            dock.Children.Add(mainTabs);
            Content = dock;
        }

        private UIElement BuildSystemWithArchSubTab(string sysTitle, UIElement designUi, params MepSystemSheetKind[] systemKinds)
        {
            var innerTabs = new TabControl
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 4, 0, 0)
            };

            var archCtrl = new SystemArchSubTabControl(
                sysTitle, _floors, _rooms,
                onSelectionChangedAutoScan: TriggerAutoScanForCheckedFloors,
                onAutoCreateSpaces: RunAutoCreateSpacesForCheckedFloors);
            _archSubTabs.Add(archCtrl);

            innerTabs.Items.Add(MakeTab("Arch", archCtrl));
            innerTabs.Items.Add(MakeTab("Auto Design", designUi));
            innerTabs.Items.Add(MakeTab("Views 2D/3D", BuildSystemViewsBrowserSubTab(sysTitle, systemKinds)));
            return innerTabs;
        }

        private UIElement BuildSystemViewsBrowserSubTab(string sysTitle, MepSystemSheetKind[] systemKinds)
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle($"Isolated System Views — {sysTitle}"));

            // أزرار فتح فوري 2D / 3D لأول نظام (والثاني لو كان HVAC + Smoke)
            foreach (var k in systemKinds)
                sp.Children.Add(BuildQuickOpen2D3DBar(k));

            var listStack = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            var lblHint = new TextBlock
            {
                Text = "Click 'Refresh Views' to list all isolated 2D Floor Plans, 3D Views, and Sheets for this system only:",
                FontSize = 10.6, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(180, 200, 222)),
                Margin = new Thickness(0, 4, 0, 6)
            };

            Action refreshList = () =>
            {
                RevitExternalEventDispatcher.Enqueue(
                    $"List Views ({sysTitle})",
                    (app, doc) =>
                    {
                        var found = AutoSheetAndViewManager.CollectSystemViewsForBrowser(doc, systemKinds);
                        Dispatcher.Invoke(() =>
                        {
                            listStack.Children.Clear();
                            if (found.Count == 0)
                            {
                                listStack.Children.Add(new TextBlock
                                {
                                    Text = "No views generated for this system yet — click Open View 2D / 3D or run Auto Design.",
                                    FontSize = 10.8, TextWrapping = TextWrapping.Wrap,
                                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 205, 115)),
                                    Margin = new Thickness(4)
                                });
                                return;
                            }

                            foreach (var item in found)
                            {
                                long capturedId = item.ViewElementId;
                                string capturedName = item.ViewName;
                                WpfColor bg = item.KindTag == "3D View"
                                    ? WpfColor.FromRgb(30, 108, 152)
                                    : (item.KindTag == "2D Plan" ? WpfColor.FromRgb(36, 128, 92) : WpfColor.FromRgb(82, 74, 125));
                                string icon = item.KindTag == "3D View" ? "🧊" : (item.KindTag == "2D Plan" ? "🗺️" : "📄");

                                var btn = MakeBtn($"{icon} [{item.KindTag}]  {item.ViewName}", bg, () =>
                                {
                                    RevitExternalEventDispatcher.Enqueue(
                                        $"Open View {capturedName}",
                                        (uiApp, d) =>
                                        {
                                            if (d.GetElement(RevitUnitHelper.MakeId(capturedId)) is View v && uiApp.ActiveUIDocument != null)
                                            {
                                                try { uiApp.ActiveUIDocument.RequestViewChange(v); }
                                                catch { try { uiApp.ActiveUIDocument.ActiveView = v; } catch { } }
                                                SetStatus($"✅ Opened: {capturedName}");
                                            }
                                        },
                                        wrapInTransaction: false);
                                });
                                btn.Height = 29;
                                btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                                btn.Padding = new Thickness(10, 0, 8, 0);
                                listStack.Children.Add(btn);
                            }
                        });
                    },
                    wrapInTransaction: false);
            };

            sp.Children.Add(MakeBtn("🔄 Refresh System Views List", WpfColor.FromRgb(58, 72, 92), refreshList));
            sp.Children.Add(lblHint);
            sp.Children.Add(WrapDarkCard(listStack));
            return WrapScroll(sp);
        }

        private UIElement BuildQuickOpen2D3DBar(MepSystemSheetKind kind)
        {
            string sysShort = AutoSheetAndViewManager.GetSystemPrefix(kind);
            var grid = new WpfGrid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var btn2D = MakeBtn($"🗺️ Open View 2D ({sysShort})", WpfColor.FromRgb(32, 132, 96), () => OpenQuickSystemView(kind, open3D: false));
            btn2D.Height = 31;
            var btn3D = MakeBtn($"🧊 Open View 3D ({sysShort})", WpfColor.FromRgb(26, 114, 168), () => OpenQuickSystemView(kind, open3D: true));
            btn3D.Height = 31;

            WpfGrid.SetColumn(btn2D, 0);
            WpfGrid.SetColumn(btn3D, 2);
            grid.Children.Add(btn2D);
            grid.Children.Add(btn3D);
            return grid;
        }

        private void OpenQuickSystemView(MepSystemSheetKind kind, bool open3D)
        {
            var targetFloor = _floors.FirstOrDefault(f0 => f0.IsSelected) ?? _floors.FirstOrDefault();
            var selectedSnap = _floors.Where(f0 => f0.IsSelected).ToList();
            SetStatus($"Opening isolated {(open3D ? "3D" : "2D")} view for {AutoSheetAndViewManager.GetSystemTitle(kind)}...");

            RevitExternalEventDispatcher.Enqueue(
                $"Open {(open3D ? "3D" : "2D")} View ({kind})",
                (app, doc) =>
                {
                    var uidoc = app.ActiveUIDocument;
                    if (uidoc == null) return;
                    var scan = selectedSnap.Count > 0 ? RevitArchScanner.ScanSelectedLevels(doc, selectedSnap) : null;
                    string msg;
                    if (open3D)
                        AutoSheetAndViewManager.OpenOrCreateIsolatedSystem3DView(uidoc, kind, targetFloor, scan, out msg);
                    else
                        AutoSheetAndViewManager.OpenOrCreateIsolatedSystem2DView(uidoc, kind, targetFloor, scan, out msg);
                    SetStatus(msg);
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ " + ex.Message));
        }

        public void SyncFloorPlansFromDocument(Document doc)
        {
            if (doc == null) return;
            var collected = RevitArchScanner.CollectProjectFloorPlans(doc);

            var prevSelected = new HashSet<long>(_floors.Where(f0 => f0.IsSelected).Select(f0 => f0.LevelElementId));
            if (prevSelected.Count > 0)
            {
                foreach (var fp in collected)
                    fp.IsSelected = prevSelected.Contains(fp.LevelElementId);
            }

            var selectedNow = collected.Where(f0 => f0.IsSelected).ToList();
            ArchScanResult scan = selectedNow.Count > 0
                ? RevitArchScanner.ScanSelectedLevels(doc, selectedNow)
                : null;

            Dispatcher.Invoke(() =>
            {
                _floors.Clear();
                foreach (var fp in collected) _floors.Add(fp);
                ApplyScanResultToUi(scan);
                RefreshFullProjectRoofLevelCombo();
                SetStatus($"Loaded {collected.Count} Floor Plan(s) and auto-scanned selected floors.");
            });
        }

        private void TriggerAutoScanForCheckedFloors()
        {
            var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
            foreach (var sub in _archSubTabs) sub.RebuildFloorCheckboxes();

            if (checkedFloors.Count == 0)
            {
                _rooms.Clear();
                foreach (var sub in _archSubTabs) sub.UpdateScanStats(null);
                SetStatus("Check at least one floor in the Arch tab to run auto-scan.");
                return;
            }

            SetStatus($"Auto-scanning architectural model for {checkedFloors.Count} floor(s)...");
            RevitExternalEventDispatcher.Enqueue(
                $"Auto-Scan {checkedFloors.Count} Floor(s)",
                (app, doc) =>
                {
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    Dispatcher.Invoke(() =>
                    {
                        ApplyScanResultToUi(scan);
                        SetStatus($"✅ Auto-Scan Complete: {scan.Rooms.Count} Rooms | {scan.CorridorCount} Corridors | {scan.Stairs.Count} Stairs.");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ Auto-Scan Error: " + ex.Message));
        }

        private void RunAutoCreateSpacesForCheckedFloors()
        {
            var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
            if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor first."); return; }

            SetStatus("Creating MEP Spaces from enclosed architectural walls...");
            RevitExternalEventDispatcher.Enqueue(
                "Auto Create Spaces from Closed Walls",
                (app, doc) =>
                {
                    int created = RevitArchScanner.AutoCreateSpacesForLevels(doc, checkedFloors);
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    Dispatcher.Invoke(() =>
                    {
                        ApplyScanResultToUi(scan);
                        SetStatus($"✅ Created {created} new Space(s) and re-scanned automatically ({scan.Rooms.Count} rooms).");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ " + ex.Message));
        }

        private void ApplyScanResultToUi(ArchScanResult scan)
        {
            _rooms.Clear();
            if (scan != null)
            {
                foreach (var rm in scan.Rooms)
                    _rooms.Add(rm);
            }
            foreach (var sub in _archSubTabs)
            {
                sub.RebuildFloorCheckboxes();
                sub.UpdateScanStats(scan);
            }
        }

        private void RefreshFullProjectRoofLevelCombo()
        {
            if (_cmbFullProjRoofLevel == null) return;
            _cmbFullProjRoofLevel.Items.Clear();
            _cmbFullProjRoofLevel.Items.Add("Roof Level: Auto-Detect (Roof / Topmost + 4.2m)");
            int bestIdx = 0;
            for (int i = 0; i < _floors.Count; i++)
            {
                var fl = _floors[i];
                _cmbFullProjRoofLevel.Items.Add($"Roof Level: {fl.LevelName} ({fl.ElevationM:+0.00;-0.00;0.00} m)");
                if (fl.LevelName.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0)
                    bestIdx = i + 1;
            }
            _cmbFullProjRoofLevel.SelectedIndex = bestIdx;
        }

        private UIElement BuildFullProjectDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("Full Project Coordination — Chiller → Roof Plant → Risers → Diffusers"));

            // 1) Roof Level Selector
            _cmbFullProjRoofLevel = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(_cmbFullProjRoofLevel);
            RefreshFullProjectRoofLevelCombo();
            sp.Children.Add(_cmbFullProjRoofLevel);

            // 2) AHU & Vertical Riser Grouping Strategy
            var cmbStrategy = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbStrategy);
            cmbStrategy.Items.Add("AHU Strategy: Vertical Zone Risers (Left / Center / Right by Max CFM)");
            cmbStrategy.Items.Add("AHU Strategy: Dedicated AHU per Floor (AHU-1→L1, AHU-2→L2... on Roof)");
            cmbStrategy.SelectedIndex = 0;
            sp.Children.Add(cmbStrategy);

            // 3) Return Air Mode
            var cmbRetMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbRetMode);
            cmbRetMode.Items.Add("Return Air: Ducted Ceiling Return + Vertical Return Risers (Default)");
            cmbRetMode.Items.Add("Return Air: Low-Level Wall Return (@ 350mm) + Vertical Return Risers");
            cmbRetMode.Items.Add("Return Air: Free Ceiling Return (No Return Ducts)");
            cmbRetMode.SelectedIndex = 0;
            sp.Children.Add(cmbRetMode);

            // 4) Quick Batch-Assign Toolbar (Select Rooms 1-10 -> Central AHU, Rooms 11-15 -> Wall Split, Rooms 16-20 -> Ducted Split!)
            var batchLabel = new TextBlock
            {
                Text = "Select rows below (Shift/Ctrl+Click) to batch-assign System or Diffuser:",
                FontSize = 10.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 200, 224)),
                Margin = new Thickness(0, 2, 0, 3)
            };
            sp.Children.Add(batchLabel);

            Action<Action<MepRoomModel>> applyToSelectedRows = act =>
            {
                var targets = _dgFullProject.SelectedItems.Cast<MepRoomModel>().ToList();
                if (targets.Count == 0) targets = _rooms.ToList();
                foreach (var rm in targets) act(rm);
                _dgFullProject.Items.Refresh();
            };

            var batchBar1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            Func<string, WpfColor, Action, Button> mkChip = (txt, col, onClick) =>
            {
                var b = new Button
                {
                    Content = txt, Height = 22, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 3),
                    FontSize = 10.2, FontWeight = FontWeights.SemiBold, Foreground = WpfBrushes.White,
                    Background = new WpfSolidColorBrush(col), BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                b.Click += (s, e) => onClick();
                return b;
            };

            batchBar1.Children.Add(mkChip("Central AHU", WpfColor.FromRgb(25, 118, 175), () => applyToSelectedRows(r0 => r0.AssignedHvacSystem = RoomHvacSystemKind.CentralAHU)));
            batchBar1.Children.Add(mkChip("Ducted Split", WpfColor.FromRgb(32, 145, 128), () => applyToSelectedRows(r0 => r0.AssignedHvacSystem = RoomHvacSystemKind.DuctedSplit)));
            batchBar1.Children.Add(mkChip("Wall Split", WpfColor.FromRgb(160, 105, 32), () => applyToSelectedRows(r0 => r0.AssignedHvacSystem = RoomHvacSystemKind.WallSplit)));
            batchBar1.Children.Add(mkChip("Uncond.", WpfColor.FromRgb(85, 92, 104), () => applyToSelectedRows(r0 => r0.AssignedHvacSystem = RoomHvacSystemKind.Unconditioned)));
            batchBar1.Children.Add(mkChip("Slot", WpfColor.FromRgb(65, 95, 145), () => applyToSelectedRows(r0 => r0.AssignedDiffuserStyle = RoomDiffuserPreference.LinearSlot)));
            batchBar1.Children.Add(mkChip("600x600", WpfColor.FromRgb(82, 82, 130), () => applyToSelectedRows(r0 => r0.AssignedDiffuserStyle = RoomDiffuserPreference.Square60x60)));
            sp.Children.Add(batchBar1);

            // 5) Master Room-by-Room Schedule Table across ALL Floors
            sp.Children.Add(_dgFullProject);

            // 6) Roof Plant & Riser Capacity Parameters
            var pg = MakeParamGrid();
            var txtMaxAhuCfm = MakeParamBox("40000");
            var txtMaxChillerTr = MakeParamBox("150");
            var txtMaxDuctedTr = MakeParamBox("10.0");
            var txtMaxFlexM = MakeParamBox("1.5");
            AddParamRow(pg, 0, "Max Airflow per Roof AHU (CFM | 30k-50k):", txtMaxAhuCfm);
            AddParamRow(pg, 1, "Max Capacity per Roof Chiller (TR):", txtMaxChillerTr);
            AddParamRow(pg, 2, "Max Tonnage per Ducted Split Unit (TR):", txtMaxDuctedTr);
            AddParamRow(pg, 3, "Max Flex Duct Length (m | <=1.8m):", txtMaxFlexM);
            sp.Children.Add(WrapDarkCard(pg));

            var chkStandbyN1 = MakeCheck("Include N+1 Standby Chiller & Standby CHW Pump on Roof", true);
            var chkChwPipes = MakeCheck("Build Coordinated Roof CHWS & CHWR Piping (Chiller → Pumps → AHUs)", true);
            var chkRoofOdus = MakeCheck("Organize All Split & Ducted Outdoor Units (ODU Farm) on Roof", true);
            var chkVcdFsd = MakeCheck("Include Inline VCDs on Branches + FSDs at Fire Walls", true);
            var chkHtmlRep = MakeCheck("Export Full Project Coordination & BOQ Report (HTML / Print PDF)", true);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous Full Project run before regenerating", false);
            sp.Children.Add(chkStandbyN1);
            sp.Children.Add(chkChwPipes);
            sp.Children.Add(chkRoofOdus);
            sp.Children.Add(chkVcdFsd);
            sp.Children.Add(chkHtmlRep);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            Func<FullProjectHvacOptions> buildOpts = () =>
            {
                long roofId = -1L;
                int selRoofIdx = _cmbFullProjRoofLevel != null ? _cmbFullProjRoofLevel.SelectedIndex : 0;
                if (selRoofIdx > 0 && (selRoofIdx - 1) < _floors.Count)
                    roofId = _floors[selRoofIdx - 1].LevelElementId;

                HvacReturnMode rm;
                if (cmbRetMode.SelectedIndex == 1) rm = HvacReturnMode.LowReturnDucted;
                else if (cmbRetMode.SelectedIndex == 2) rm = HvacReturnMode.FreeCeilingReturnNoDuct;
                else rm = HvacReturnMode.CeilingReturnDucted;

                return new FullProjectHvacOptions
                {
                    RoofLevelElementId = roofId,
                    AhuStrategy = cmbStrategy.SelectedIndex == 1 ? FullProjectAhuStrategy.DedicatedAhuPerFloor : FullProjectAhuStrategy.VerticalZoneRisers,
                    MaxCfmPerAhu = Math.Max(5000.0, ParsePosDouble(txtMaxAhuCfm.Text, 40000.0)),
                    MaxTonsPerChiller = Math.Max(30.0, ParsePosDouble(txtMaxChillerTr.Text, 150.0)),
                    MaxTrPerDuctedSplitUnit = Math.Max(2.5, ParsePosDouble(txtMaxDuctedTr.Text, 10.0)),
                    MaxFlexLengthM = Math.Max(0.8, Math.Min(1.8, ParsePosDouble(txtMaxFlexM.Text, 1.5))),
                    ReturnMode = rm,
                    IncludeStandbyChillerAndPumpN1 = chkStandbyN1.IsChecked == true,
                    BuildRoofChilledWaterPiping = chkChwPipes.IsChecked == true,
                    PlaceOutdoorUnitsOnRoof = chkRoofOdus.IsChecked == true,
                    PlaceVolumeControlDamper = chkVcdFsd.IsChecked == true,
                    AutoInsertFsdAtFireWalls = chkVcdFsd.IsChecked == true,
                    ExportHtmlReport = chkHtmlRep.IsChecked == true
                };
            };

            sp.Children.Add(MakeBtn("🏗️ Generate Full Building HVAC (Chiller → Roof AHUs → Risers → Diffusers)", WpfColor.FromRgb(18, 128, 188), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check all building floors (and Roof if present) in the Arch tab first."); return; }

                var opts = buildOpts();
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;
                var editedRoomsSnapshot = _rooms.ToList();

                SetStatus("Generating Full Building HVAC (Chillers, Pumps, CHW Piping, Roof AHUs, Vertical Risers, All Floors & ODU Farm)...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Building Coordinated HVAC",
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
                            StandardMepFamilyKind.RoofAirHandlingUnit);
                        BuiltInStandardFamilyEngine.PrebuildLinearSlotDiffuserVariants(app.Application);
                        BuiltInStandardFamilyEngine.PrebuildBeveled45TakeoffVariants(app.Application);
                        if (opts.PlaceVolumeControlDamper) BuiltInStandardFamilyEngine.PrebuildExactSizedVcdVariants(app.Application);

                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        FullProjectHvacReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Full Building Coordinated HVAC"))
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

                            rep = AutoFullProjectHvacEngine.BuildFullBuildingCoordinatedHvac(doc, checkedFloors, editedRoomsSnapshot, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        // Open Full-Building Coordinated 3D View immediately if multi-floor, else first dedicated 3D/2D!
                        if (session != null)
                        {
                            View targetV = (View)session.CombinedMultiFloor3DView ?? (View)session.FirstDedicated3D ?? (View)session.FirstDedicatedPlan;
                            if (targetV != null)
                            {
                                try { uidoc.RequestViewChange(targetV); }
                                catch { try { uidoc.ActiveView = targetV; } catch { } }
                            }
                        }

                        if (rep != null)
                        {
                            SetStatus($"✅ Full Project ({rep.RunTag}): {rep.ActiveChillersCount}+{rep.StandbyChillersCount} Chillers ({rep.TonsPerChiller:0}TR) | {rep.RoofAhusPlaced} AHUs | {rep.VerticalRisersBuilt} Risers | {rep.RoofOutdoorUnitsPlaced} Roof ODUs | {rep.TotalBuildingTons:0.#} TR.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(MakeBtn("📊 Export Full Project Schedule Report Only (HTML / Print PDF)", WpfColor.FromRgb(40, 132, 118), () =>
            {
                var snap = _rooms.ToList();
                if (snap.Count == 0) { SetStatus("⚠️ Please scan floors in the Arch tab first."); return; }
                var previewRep = AutoFullProjectHvacEngine.BuildSchedulePreviewOnly(snap, buildOpts());
                string path = AutoFullProjectHvacEngine.ExportFullProjectHtmlReport(previewRep, openInBrowser: true);
                SetStatus($"✅ Full Project Schedule exported to Desktop: {System.IO.Path.GetFileName(path)}");
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.FullBuildingHvac));
            return WrapScroll(sp);
        }

        private DataGrid BuildFullProjectMasterGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                IsReadOnly = false,
                SelectionMode = DataGridSelectionMode.Extended,
                Height = 220,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.4,
                Margin = new Thickness(0, 0, 0, 6)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Flr", Binding = new System.Windows.Data.Binding("LevelName"), Width = 34, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "System",
                ItemsSource = Enum.GetValues(typeof(RoomHvacSystemKind)),
                SelectedItemBinding = new System.Windows.Data.Binding("AssignedHvacSystem") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
                Width = 76
            });
            dg.Columns.Add(new DataGridTextColumn { Header = "TR", Binding = new System.Windows.Data.Binding("SuggestedTr") { StringFormat = "0.0", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 34, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "CFM", Binding = new System.Windows.Data.Binding("CalculatedCfm") { StringFormat = "0" }, Width = 42, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "Diffuser",
                ItemsSource = Enum.GetValues(typeof(RoomDiffuserPreference)),
                SelectedItemBinding = new System.Windows.Data.Binding("AssignedDiffuserStyle") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
                Width = 66
            });
            dg.Columns.Add(new DataGridTextColumn { Header = "Qty", Binding = new System.Windows.Data.Binding("EstimatedDiffuserCount"), Width = 28, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "Zone",
                ItemsSource = Enum.GetValues(typeof(BuildingRiserZoneKind)),
                SelectedItemBinding = new System.Windows.Data.Binding("AssignedRiserZone") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
                Width = 56
            });
            return dg;
        }

        private UIElement BuildFireDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("Fire Fighting 3D — Tree Network (6\" Main → Sub-Mains → L/R Branches)"));

            var cmbHazard = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbHazard);
            cmbHazard.Items.Add("Light Hazard — 20.9 m² (4.6m × 4.5m)");
            cmbHazard.Items.Add("Ordinary Hazard — 12.1 m² (3.6m × 3.3m)");
            cmbHazard.Items.Add("Extra Hazard — 9.3 m² (3.0m × 3.0m)");
            cmbHazard.SelectedIndex = 1;
            sp.Children.Add(cmbHazard);

            var cmbPattern = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbPattern);
            cmbPattern.Items.Add("Tree: Feed Main (6\") → Sub-Mains (every X m) → L/R Branches");
            cmbPattern.Items.Add("Direct: Single Main → Branch Lines");
            cmbPattern.SelectedIndex = 0;
            sp.Children.Add(cmbPattern);

            // إعدادات الأقطار والمسافات الصريحة مثل الأوتوكاد
            var pg = MakeParamGrid();
            var txtFeedDn = MakeParamBox("150");
            var txtSubSpace = MakeParamBox("20.0");
            var txtSubDn = MakeParamBox("80");
            var txtMaxBrDn = MakeParamBox("50");
            var txtBrSpace = MakeParamBox("0");
            var txtSpkCeilLvl = MakeParamBox("2.80");
            var txtMainPipeLvl = MakeParamBox("3.50");
            AddParamRow(pg, 0, "Feed Main Diameter (mm | 150=6\"):", txtFeedDn);
            AddParamRow(pg, 1, "Sub-Main Spacing (m):", txtSubSpace);
            AddParamRow(pg, 2, "Sub-Main Diameter (mm | 0=Auto):", txtSubDn);
            AddParamRow(pg, 3, "Max Branch Diameter (mm | 50=2\"):", txtMaxBrDn);
            AddParamRow(pg, 4, "Branch Spacing Override (m | 0=Code):", txtBrSpace);
            AddParamRow(pg, 5, "Sprinkler Ceiling Level (m | 0=Auto):", txtSpkCeilLvl);
            AddParamRow(pg, 6, "Main 6\" Pipe Level (m | 0=Auto):", txtMainPipeLvl);
            sp.Children.Add(WrapDarkCard(pg));

            var cmbFhcPipe = new WpfComboBox { Height = 26, Margin = new Thickness(0, 2, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbFhcPipe);
            cmbFhcPipe.Items.Add("FHC Branch Size (100 GPM): 2 inch (50 mm — Default)");
            cmbFhcPipe.Items.Add("FHC Branch Size (100 GPM): 1.5 inch (40 mm)");
            cmbFhcPipe.SelectedIndex = 0;
            sp.Children.Add(cmbFhcPipe);

            var chkFhc = MakeCheck("Auto-place Corridor FHCs (30m worst-case reach, upstream of ZCV)", true);
            var chkExt = MakeCheck("Auto-place Fire Extinguishers (22m corridors + rooms > 22m)", true);
            var chkZcv = MakeCheck("Place TDV at remote end + PRV for high-rise only", false);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous run before regenerating", false);
            sp.Children.Add(chkFhc);
            sp.Children.Add(chkExt);
            sp.Children.Add(chkZcv);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            sp.Children.Add(MakeBtn("🔥 Pick Riser & Generate 3D Fire Network + Sheet", WpfColor.FromRgb(195, 48, 48), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                var opts = new FireNetwork3DOptions
                {
                    HazardClass = (FireHazardClass)Math.Max(0, cmbHazard.SelectedIndex),
                    UseThreeLevelTreeDistribution = cmbPattern.SelectedIndex == 0,
                    FeedMainDnMm = ParsePosDouble(txtFeedDn.Text, 150.0),
                    SubMainSpacingM = ParsePosDouble(txtSubSpace.Text, 20.0),
                    SubMainDnMm = ParseNonNegDouble(txtSubDn.Text, 80.0),
                    MaxBranchDnMm = ParsePosDouble(txtMaxBrDn.Text, 50.0),
                    OverrideBranchSpacingM = ParseNonNegDouble(txtBrSpace.Text, 0.0),
                    OverrideSprinklerCeilingLevelM = ParseNonNegDouble(txtSpkCeilLvl.Text, 0.0),
                    OverrideMainPipeLevelM = ParseNonNegDouble(txtMainPipeLvl.Text, 0.0),
                    GenerateSprinklers = true,
                    GenerateFhcNetwork = chkFhc.IsChecked == true,
                    GenerateFireExtinguishers = chkExt.IsChecked == true,
                    FhcBranchDnMm = cmbFhcPipe.SelectedIndex == 1 ? 40.0 : 50.0,
                    FhcCoverageSpacingM = 30.0,
                    ExtinguisherMaxTravelM = 22.0,
                    PlaceZcvTdvPrvBreeching = chkZcv.IsChecked == true,
                    ExcludedCleanAgentRoomIds = new HashSet<long>(_rooms.Where(r0 => r0.IsCleanAgentRoom).Select(r0 => r0.SourceElementId))
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                SetStatus("Pick Fire Riser location point in Revit view...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Complete 3D Fire Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        // 1. بناء الفاميليز القياسية .rfa خارج الـ Transaction قبل البدء
                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.PendentSprinkler, StandardMepFamilyKind.FireHoseCabinet,
                            StandardMepFamilyKind.ZoneControlValve, StandardMepFamilyKind.TestDrainValve,
                            StandardMepFamilyKind.PressureReducingValve, StandardMepFamilyKind.FireExtinguisher);

                        XYZ riserPt = uidoc.Selection.PickPoint("Pick Fire Riser Location");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        FireNetwork3DReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Fire Fighting 3D + Dedicated Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.FireFighting, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld, MinTopClipOverrideMm = opts.OverrideMainPipeLevelM > 1.5 ? (opts.OverrideMainPipeLevelM * 1000.0 + 600.0) : 0.0 }, scan);

                            rep = AutoFireFighting3DEngine.BuildCompleteNetworkFromRiser(doc, riserPt, checkedFloors, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ Fire 3D ({rep.RunTag}): {rep.SubMainsCreated} Sub-Mains | {rep.SprinklersPlaced} Sprinklers | {rep.FhcPlaced} FHC | {rep.ExtinguishersPlaced} FE.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.FireFighting));
            sp.Children.Add(MakeBtn("⚙️ Pipe Types & Built-in Standard Families Setup", WpfColor.FromRgb(62, 74, 90), OpenMapperViaEvent));
            return WrapScroll(sp);
        }

        private UIElement BuildCleanAgentDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("Other Fire Systems — CO2 / FM-200 / Novec 1230 (Auto 3D + Report)"));
            sp.Children.Add(new TextBlock
            {
                Text = "Select rooms below and assign a gas system (edit Height if needed — Area is auto-calculated). Assigned rooms are automatically excluded from Water Sprinklers:",
                FontSize = 10.6, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 205, 225)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            sp.Children.Add(_dgCleanAgent);

            var cmbCo2Mode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbCo2Mode);
            cmbCo2Mode.Items.Add("CO2 Design (NFPA 12): Surface / Electrical 34% (0.8-1.0 kg/m³ — Default)");
            cmbCo2Mode.Items.Add("CO2 Design (NFPA 12): Deep-Seated / Cable Vault 50% (1.33 kg/m³)");
            cmbCo2Mode.SelectedIndex = 0;
            sp.Children.Add(cmbCo2Mode);

            var pgGas = MakeParamGrid();
            var txtNzlSp = MakeParamBox("0");
            AddParamRow(pgGas, 0, "Nozzle Max Spacing (m | 0=Auto: CO2=6.1, FM/Novec=9.1):", txtNzlSp);
            sp.Children.Add(WrapDarkCard(pgGas));

            var chkReserve = MakeCheck("Include 100% Reserve Cylinder Bank (Main + Reserve)", false);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous gas system run before regenerating", false);
            sp.Children.Add(chkReserve);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            sp.Children.Add(MakeBtn("🟣 Generate 3D CO2 / FM-200 / Novec System + Report", WpfColor.FromRgb(148, 52, 165), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                var editedSnap = _rooms.ToList();
                if (!editedSnap.Any(r0 => r0.IsCleanAgentRoom))
                {
                    SetStatus("⚠️ Please assign at least one room to CO2, FM-200, or Novec 1230 in the System column.");
                    return;
                }

                var opts = new CleanAgentOptions
                {
                    AmbientTempC = 22.0,
                    IncludeReserveCylinders = chkReserve.IsChecked == true,
                    Co2DeepSeated50Pct = cmbCo2Mode.SelectedIndex == 1,
                    OverrideNozzleSpacingM = ParseNonNegDouble(txtNzlSp.Text, 0.0),
                    AutoOpenHtmlReport = true
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                SetStatus("Calculating & generating 3D Gaseous Suppression (Cylinders Outside Door + Nozzles + Cross-Zone)...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate 3D Clean Agent Suppression Systems",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.GasCylinderBank, StandardMepFamilyKind.GasDischargeNozzle,
                            StandardMepFamilyKind.GasReleasingPanel, StandardMepFamilyKind.ManualReleaseAbort,
                            StandardMepFamilyKind.SmokeDetector, StandardMepFamilyKind.HeatDetector,
                            StandardMepFamilyKind.HornStrobeSiren);

                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        CleanAgent3DReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Clean Agent Suppression 3D + Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.CleanAgentSuppression, new DedicatedOutputOptions
                            {
                                CreateDedicatedFloorPlanAndTemplate = true,
                                CreatePerFloor3DViews = true,
                                CreatePrintSheet = createSheet,
                                IsolateFromBaseArchPlan = true,
                                OpenEditablePlanFirst = true,
                                DeletePreviousRunsOfSameSystem = replaceOld
                            }, scan);

                            rep = AutoCleanAgentSuppressionEngine.BuildCleanAgent3DSystems(doc, checkedFloors, editedSnap, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ Gas Systems ({rep.RunTag}): {rep.RoomsProtected} Rooms | {rep.CylindersPlaced} Cylinders | {rep.NozzlesPlaced} Nozzles | SD={rep.SmokeDetectorsPlaced}+HD={rep.HeatDetectorsPlaced}.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(MakeBtn("📄 Export Full Engineering Report Only (HTML / Print PDF)", WpfColor.FromRgb(40, 132, 118), () =>
            {
                var editedSnap = _rooms.ToList();
                var calcs = AutoCleanAgentSuppressionEngine.ComputeRoomCalculationsOnly(editedSnap, new CleanAgentOptions
                {
                    AmbientTempC = 22.0,
                    IncludeReserveCylinders = chkReserve.IsChecked == true,
                    Co2DeepSeated50Pct = cmbCo2Mode.SelectedIndex == 1,
                    OverrideNozzleSpacingM = ParseNonNegDouble(txtNzlSp.Text, 0.0),
                    AutoOpenHtmlReport = true
                });
                if (calcs.Count == 0)
                {
                    SetStatus("⚠️ Please assign at least one room to CO2, FM-200, or Novec 1230 in the table first.");
                    return;
                }
                string path = AutoCleanAgentSuppressionEngine.ExportCleanAgentHtmlReport(calcs, openInBrowser: true);
                SetStatus($"✅ Engineering Report exported to Desktop: {System.IO.Path.GetFileName(path)}");
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.CleanAgentSuppression));
            return WrapScroll(sp);
        }

        private DataGrid BuildCleanAgentGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                IsReadOnly = false,
                Height = 205,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.8,
                Margin = new Thickness(0, 0, 0, 6)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 42, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 42, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "H(m)", Binding = new System.Windows.Data.Binding("CustomRoomHeightM") { StringFormat = "0.00", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 42, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Vol", Binding = new System.Windows.Data.Binding("RoomVolumeM3") { StringFormat = "0.0" }, Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "System",
                ItemsSource = Enum.GetValues(typeof(SuppressionSystemKind)),
                SelectedItemBinding = new System.Windows.Data.Binding("SuppressionAgent") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
                Width = 92
            });
            return dg;
        }

        private UIElement BuildHvacDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("HVAC & Smoke 3D — Ducted Split / Central AHU / Wall Split"));

            // 1) System Type (100% English — Ducted Split default ready with TR x 400 + matched Supply/Return)
            var cmbSysArch = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbSysArch);
            cmbSysArch.Items.Add("System: Ducted Split Unit per Room (Auto Multi-Unit)");
            cmbSysArch.Items.Add("System: Central AHU Ducted (Supply + Return Tree)");
            cmbSysArch.Items.Add("System: Wall-Mounted Split AC (IDU + ODU | Max 3.0 TR)");
            cmbSysArch.SelectedIndex = 0;
            sp.Children.Add(cmbSysArch);

            // 2) Load Sizing Method (Default = TR x 400 CFM)
            var cmbSizingMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbSizingMode);
            cmbSizingMode.Items.Add("Sizing: Auto Tonnage by Occupancy (+25% | TR x 400 CFM)");
            cmbSizingMode.Items.Add("Sizing: Manual Tonnage (TR Column x 400 CFM)");
            cmbSizingMode.Items.Add("Sizing: Air Changes per Hour (ACH Column)");
            cmbSizingMode.SelectedIndex = 0;
            sp.Children.Add(cmbSizingMode);

            // 3) Return Air Mode (Default = Return ON, automatically matches Supply diffuser style!)
            var cmbReturnMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbReturnMode);
            cmbReturnMode.Items.Add("Return: Free Ceiling Return — Matches Supply (Default)");
            cmbReturnMode.Items.Add("Return: Ducted Ceiling Return — Matches Supply");
            cmbReturnMode.Items.Add("Return: Low-Level Return Ducted (Wall Grille @ 350mm)");
            cmbReturnMode.Items.Add("Return: Supply Only (No Return)");
            cmbReturnMode.SelectedIndex = 0;
            sp.Children.Add(cmbReturnMode);

            Action syncRoomsSizingDisplay = () =>
            {
                bool useTr = cmbSizingMode.SelectedIndex != 2;
                foreach (var rm in _rooms)
                {
                    if (cmbSizingMode.SelectedIndex == 0)
                        rm.SuggestedTr = EngineeringCodeCore.ComputeSuggestedCoolingTr(rm.Activity, rm.AreaM2, 25.0);
                    rm.UseTrSizing = useTr;
                    rm.SetSuggestedUnitCountAuto(10.0);
                    rm.RefreshCalculatedCfm();
                }
            };
            cmbSizingMode.SelectionChanged += (s, e) => syncRoomsSizingDisplay();
            cmbSysArch.SelectionChanged += (s, e) =>
            {
                if (cmbSysArch.SelectedIndex == 1 && cmbReturnMode.SelectedIndex == 0)
                    cmbReturnMode.SelectedIndex = 1; // Central AHU defaults to Ducted Ceiling Return
                else if (cmbSysArch.SelectedIndex == 0 && cmbReturnMode.SelectedIndex == 1)
                    cmbReturnMode.SelectedIndex = 0; // Ducted Split defaults to Free Ceiling Return
                syncRoomsSizingDisplay();
            };

            sp.Children.Add(_dgHvacAch);

            // 4) Diffuser Style & Multi-Size Selector (Applies automatically to BOTH Supply & Return!)
            var cmbDiffKind = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbDiffKind);
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Linear Slot + Plenum — Auto (1.2/1.5/1.8/2.4m)");
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Linear Slot + Plenum — 1200mm (4ft, 2-Slot)");
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Linear Slot + Plenum — 1500mm (5ft, 2-Slot)");
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Linear Slot + Plenum — 1800mm (6ft, 3-Slot)");
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Linear Slot + Plenum — 2400mm (8ft, 3-Slot)");
            cmbDiffKind.Items.Add("Diffusers (Sup+Ret): Square Ceiling Diffuser — 600x600mm");
            cmbDiffKind.SelectedIndex = 0;
            sp.Children.Add(cmbDiffKind);

            var pg = MakeParamGrid();
            var txtSubSpace = MakeParamBox("14.0");
            var txtMainVel = MakeParamBox("6.5");
            var txtMaxH = MakeParamBox("400");
            var txtMaxUnitTr = MakeParamBox("10.0");
            var txtMaxFlexM = MakeParamBox("1.5");
            AddParamRow(pg, 0, "Sub-Main Spacing (m):", txtSubSpace);
            AddParamRow(pg, 1, "Max Main Duct Velocity (m/s):", txtMainVel);
            AddParamRow(pg, 2, "Max Duct Height (mm):", txtMaxH);
            AddParamRow(pg, 3, "Max Tonnage per Ducted Unit (TR):", txtMaxUnitTr);
            AddParamRow(pg, 4, "Max Flex Duct Length (m | <=1.8m):", txtMaxFlexM);
            sp.Children.Add(WrapDarkCard(pg));

            txtMaxUnitTr.TextChanged += (s, e) =>
            {
                double cap = ParsePosDouble(txtMaxUnitTr.Text, 10.0);
                foreach (var rm in _rooms) rm.SetSuggestedUnitCountAuto(cap);
            };

            var cmbTermConn = new WpfComboBox { Height = 26, Margin = new Thickness(0, 2, 0, 6) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbTermConn);
            cmbTermConn.Items.Add("Connection: Short Flex Duct (Side/Plenum 40-50cm — Default)");
            cmbTermConn.Items.Add("Connection: Short Flex Duct (Bottom Take-Off)");
            cmbTermConn.Items.Add("Connection: Rigid Duct Drop");
            cmbTermConn.SelectedIndex = 0;
            sp.Children.Add(cmbTermConn);

            var chkVcd = MakeCheck("Include Inline Volume Control Damper (VCD) on branches", true);
            var chkFsd = MakeCheck("Auto-insert Fire/Smoke Damper (FSD) at Fire Walls", true);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous HVAC run before regenerating", false);
            sp.Children.Add(chkVcd);
            sp.Children.Add(chkFsd);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            sp.Children.Add(MakeBtn("❄️ Generate HVAC 3D (Supply + Matched Return + 45° Take-Off)", WpfColor.FromRgb(32, 130, 180), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                HvacSystemArchitecture sysArch = cmbSysArch.SelectedIndex == 0
                    ? HvacSystemArchitecture.DuctedSplitPerRoom
                    : (cmbSysArch.SelectedIndex == 1 ? HvacSystemArchitecture.CentralAhuDucted : HvacSystemArchitecture.WallMountedSplitAc);

                HvacReturnMode retMode;
                switch (cmbReturnMode.SelectedIndex)
                {
                    case 0: retMode = HvacReturnMode.FreeCeilingReturnNoDuct; break;
                    case 1: retMode = HvacReturnMode.CeilingReturnDucted; break;
                    case 2: retMode = HvacReturnMode.LowReturnDucted; break;
                    default: retMode = HvacReturnMode.NoReturn; break;
                }

                var szMode = (HvacLoadSizingMode)Math.Max(0, Math.Min(2, cmbSizingMode.SelectedIndex));
                bool isSquareDiff = cmbDiffKind.SelectedIndex == 5;
                var slotSizeOpt = isSquareDiff
                    ? LinearSlotSizeOption.AutoByCfm
                    : (LinearSlotSizeOption)Math.Max(0, Math.Min(4, cmbDiffKind.SelectedIndex));

                var opts = new Hvac3DOptions
                {
                    SystemArchitecture = sysArch,
                    ReturnMode = retMode,
                    LoadSizingMode = szMode,
                    CoolingSafetyPercent = 25.0,
                    CfmPerTon = 400.0,
                    DiffuserKind = isSquareDiff ? SupplyDiffuserKind.Square60x60 : SupplyDiffuserKind.LinearSlotWithPlenum,
                    SlotSizeOption = slotSizeOpt,
                    MaxTrPerDuctedSplitUnit = ParsePosDouble(txtMaxUnitTr.Text, 10.0),
                    MaxFlexLengthM = Math.Max(0.8, Math.Min(1.8, ParsePosDouble(txtMaxFlexM.Text, 1.5))),
                    UseThreeLevelTreeDistribution = true,
                    SubMainSpacingM = ParsePosDouble(txtSubSpace.Text, 14.0),
                    MaxMainVelocityMs = ParsePosDouble(txtMainVel.Text, 6.5),
                    MaxDuctHeightMm = ParsePosDouble(txtMaxH.Text, 400.0),
                    AutoInsertFsdAtFireWalls = chkFsd.IsChecked == true,
                    PlaceVolumeControlDamper = chkVcd.IsChecked == true,
                    TerminalConnection = cmbTermConn.SelectedIndex == 2 ? TerminalConnectionMode.RigidDuct : (cmbTermConn.SelectedIndex == 1 ? TerminalConnectionMode.FlexDuctBottom : TerminalConnectionMode.FlexDuctSide)
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;
                var editedRoomsSnapshot = _rooms.ToList();

                SetStatus(sysArch == HvacSystemArchitecture.WallMountedSplitAc
                    ? "Generating Wall-Mounted Split AC units (IDU + ODU, Max 3.0 TR/unit)..."
                    : (sysArch == HvacSystemArchitecture.DuctedSplitPerRoom
                        ? "Generating Ducted Split units + 45° Take-Offs + Matched Supply/Return..."
                        : "Pick Central AHU / Main Duct Shaft Point in Revit view..."));

                RevitExternalEventDispatcher.Enqueue(
                    "Generate HVAC 3D Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.SupplyDiffuser, StandardMepFamilyKind.ReturnGrille,
                            StandardMepFamilyKind.LowReturnGrille, StandardMepFamilyKind.DuctedSplitUnit,
                            StandardMepFamilyKind.VolumeDamperVcd, StandardMepFamilyKind.FireSmokeDamperFsd,
                            StandardMepFamilyKind.WallSplitIndoorUnit, StandardMepFamilyKind.WallSplitOutdoorUnit,
                            StandardMepFamilyKind.LinearSlotDiffuserPlenum);
                        BuiltInStandardFamilyEngine.PrebuildLinearSlotDiffuserVariants(app.Application);
                        BuiltInStandardFamilyEngine.PrebuildBeveled45TakeoffVariants(app.Application);
                        if (opts.PlaceVolumeControlDamper) BuiltInStandardFamilyEngine.PrebuildExactSizedVcdVariants(app.Application);

                        XYZ ahuPt = sysArch != HvacSystemArchitecture.CentralAhuDucted
                            ? XYZ.Zero
                            : uidoc.Selection.PickPoint("Pick Main Duct / AHU Shaft Location");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        Hvac3DReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — HVAC 3D + Dedicated Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.HvacSupply, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);

                            rep = AutoHvacAndSmoke3DEngine.BuildHvac3DNetwork(doc, ahuPt, checkedFloors, editedRoomsSnapshot, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ HVAC 3D ({rep.RunTag}): Supply={rep.TerminalsPlaced} | Return={rep.ReturnGrillesPlaced} | Ducted={rep.DuctedSplitUnitsPlaced} | Split={rep.WallSplitIndoorUnitsPlaced}+{rep.WallSplitOutdoorUnitsPlaced} ({rep.TotalCoolingTons:0.#} TR).");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(MakeBtn("💨 Generate Smoke Extract 3D (SEF → Sub-Mains → Grilles)", WpfColor.FromRgb(42, 108, 155), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                var opts = new Hvac3DOptions
                {
                    UseThreeLevelTreeDistribution = true,
                    SubMainSpacingM = Math.Max(14.0, ParsePosDouble(txtSubSpace.Text, 16.0)),
                    MaxDuctHeightMm = ParsePosDouble(txtMaxH.Text, 400.0),
                    AutoInsertFsdAtFireWalls = chkFsd.IsChecked == true,
                    PlaceVolumeControlDamper = chkVcd.IsChecked == true,
                    TerminalConnection = cmbTermConn.SelectedIndex == 2 ? TerminalConnectionMode.RigidDuct : (cmbTermConn.SelectedIndex == 1 ? TerminalConnectionMode.FlexDuctBottom : TerminalConnectionMode.FlexDuctSide)
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                SetStatus("Pick Smoke Extract Fan (SEF) location in Revit view...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Smoke Extract 3D Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.SmokeGrille, StandardMepFamilyKind.SmokeFanSef,
                            StandardMepFamilyKind.VolumeDamperVcd, StandardMepFamilyKind.FireSmokeDamperFsd);
                        BuiltInStandardFamilyEngine.PrebuildBeveled45TakeoffVariants(app.Application);
                        if (opts.PlaceVolumeControlDamper) BuiltInStandardFamilyEngine.PrebuildExactSizedVcdVariants(app.Application);

                        XYZ fanPt = uidoc.Selection.PickPoint("Pick Smoke Extract Fan (SEF) Location");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        Hvac3DReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Smoke Extract 3D + Dedicated Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.SmokeExtract, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);

                            rep = AutoHvacAndSmoke3DEngine.BuildSmokeExtract3DNetwork(doc, fanPt, checkedFloors, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ Smoke Extract 3D ({rep.RunTag}): {rep.TerminalsPlaced} SMG | ESP={rep.EstimatedEspPa:0} Pa.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.HvacSupply));
            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.SmokeExtract));

            return WrapScroll(sp);
        }

        private UIElement BuildAlarmDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("Fire Alarm (NFPA 72) + Emergency Lighting + EXIT & Escape Signs"));

            var chkDet = MakeCheck("Distribute Fire Detectors (SD @ 9m / HD @ 7m / CO) + 90° Loops", true);
            var chkMcp = MakeCheck("Place Manual Call Points (1.40m) & Horn/Strobes (2.20m) at Exits", true);
            var chkEm = MakeCheck("Distribute Emergency Lighting (BS 5266) in Corridors & Stairs", true);
            var chkExit = MakeCheck("Place Illuminated EXIT Signs & Escape Direction Arrows", true);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous run before regenerating", false);
            sp.Children.Add(chkDet);
            sp.Children.Add(chkMcp);
            sp.Children.Add(chkEm);
            sp.Children.Add(chkExit);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            sp.Children.Add(MakeBtn("🔔 Auto Fire Alarm + Emergency Lighting + EXIT + Sheet", WpfColor.FromRgb(148, 62, 165), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                var opts = new FireAlarmAndLightingOptions
                {
                    GenerateDetectorsAndCo = chkDet.IsChecked == true,
                    PlaceMcpAndSirens = chkMcp.IsChecked == true,
                    GenerateEmergencyLighting = chkEm.IsChecked == true,
                    PlaceExitSignsAndDirections = chkExit.IsChecked == true,
                    CreateElectricalCircuits = true,
                    DrawCleanLoopLinesOnPlan = true
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                SetStatus("Generating Fire Alarm, Emergency Lighting & EXIT Signs...");
                RevitExternalEventDispatcher.Enqueue(
                    "Auto Fire Alarm, EL & EXIT + Sheet",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.SmokeDetector, StandardMepFamilyKind.HeatDetector,
                            StandardMepFamilyKind.CoSensor, StandardMepFamilyKind.ManualCallPoint,
                            StandardMepFamilyKind.HornStrobeSiren, StandardMepFamilyKind.EmergencyLight,
                            StandardMepFamilyKind.ExitSign, StandardMepFamilyKind.EscapeDirectionSign);

                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        FireAlarmAndLightingReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Fire Alarm & EL + Dedicated Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.FireAlarmAndLighting, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);

                            rep = AutoFireAlarmAndLighting3DEngine.BuildAlarmLightingAndExitSystem(doc, checkedFloors, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ Alarm & EL ({rep.RunTag}): {rep.SmokeDetectorsPlaced + rep.HeatOrMultiDetectorsPlaced} Detectors | {rep.EmergencyLightsPlaced} EM Lights | {rep.ExitSignsPlaced} EXIT.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.FireAlarmAndLighting));
            return WrapScroll(sp);
        }

        private UIElement BuildLifeSafetyDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("Life Safety & Egress Plan (SBC 201 / NFPA 101)"));

            var chkSpk = MakeCheck("Building is Sprinklered (TD ≤ 91m, CP ≤ 30m, DE ≤ 15m)", true);
            var chkPerson = MakeCheck("Place Standing Person at Most Remote Point + PathOfTravel", true);
            var chkZones = MakeCheck("Generate Exit Zones & Exterior Escape Facades", true);
            var chkWalls = MakeCheck("Highlight Fire-Rated Walls (2-HR Red / 1-HR Orange) + Occupant Load", true);
            var chkSheet = MakeCheck("Export Dedicated Print Sheet per Floor (2D + 3D always created)", true);
            var chkReplace = MakeCheck("Delete previous run before regenerating", false);
            sp.Children.Add(chkSpk);
            sp.Children.Add(chkPerson);
            sp.Children.Add(chkZones);
            sp.Children.Add(chkWalls);
            sp.Children.Add(chkSheet);
            sp.Children.Add(chkReplace);

            sp.Children.Add(MakeBtn("🏃 Generate Full Life Safety Plan + Dedicated Sheet", WpfColor.FromRgb(40, 152, 95), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                var opts = new LifeSafetyOptions
                {
                    IsSprinklered = chkSpk.IsChecked == true,
                    PlaceStandingPerson = chkPerson.IsChecked == true,
                    GenerateExitZonesAndFacades = chkZones.IsChecked == true,
                    ApplyFireWallColors = chkWalls.IsChecked == true
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                SetStatus("Generating Life Safety Egress Plan & Compliance Summary...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Life Safety Plan + Sheet",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application, StandardMepFamilyKind.StandingPerson);
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);

                        DedicatedRunSession session = null;
                        LifeSafetyReport rep = null;

                        using (var tx = new Transaction(doc, "MEP AUTO BIM — Life Safety Plan + Dedicated Sheet"))
                        {
                            tx.Start();
                            MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                            session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.LifeSafety, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);

                            rep = AutoLifeSafetyEngine.GenerateFullLifeSafetyPlan(doc, checkedFloors, scan, opts, session);

                            if (session != null)
                                AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);

                            tx.Commit();
                        }

                        if (session != null)
                            AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);

                        if (rep != null)
                        {
                            SetStatus($"✅ Life Safety ({rep.RunTag}): {rep.StandingPersonsPlaced} Remote Point(s) | {rep.PathsOfTravelCreated} PathOfTravel.");
                        }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.LifeSafety));
            return WrapScroll(sp);
        }

        private UIElement BuildAboutTab()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle("Settings, Licensing & Developer Information"));

            sp.Children.Add(MakeBtn("⚙️ Family & Routing Preferences Setup", WpfColor.FromRgb(42, 120, 195), OpenMapperViaEvent));
            sp.Children.Add(MakeBtn("🔑 Activation & License", WpfColor.FromRgb(185, 115, 32), () => RevitLicenseGuard.EnsureAuthorized(forceOpenDialog: true)));
            sp.Children.Add(MakeBtn("☁️ Silent Auto-Update Status", WpfColor.FromRgb(45, 118, 155), () => new RevitSilentUpdateStatusDialog().ShowDialog()));
            sp.Children.Add(MakeBtn("🔄 Refresh Floor Plans from Revit", WpfColor.FromRgb(35, 145, 120), () =>
                RevitExternalEventDispatcher.Enqueue("Refresh Floor Plans", (app, doc) => SyncFloorPlansFromDocument(doc))));

            var card = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 88, 112)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12), Margin = new Thickness(0, 8, 0, 0)
            };
            var cStack = new StackPanel();
            cStack.Children.Add(new TextBlock { Text = LicenseConfig.PreparedByCredit, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = WpfBrushes.White });
            cStack.Children.Add(new TextBlock { Text = LicenseConfig.DeveloperTitle, FontSize = 11.4, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 200, 255)), Margin = new Thickness(0, 3, 0, 4) });
            cStack.Children.Add(new TextBlock { Text = $"Email: {LicenseConfig.OwnerEmail}\nVersion: v{LicenseConfig.CurrentVersion}", FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 220, 232)) });
            card.Child = cStack;
            sp.Children.Add(card);
            return WrapScroll(sp);
        }

        private void OpenMapperViaEvent()
        {
            RevitExternalEventDispatcher.Enqueue(
                "Open Family & Routing Mapper",
                (app, doc) =>
                {
                    var dlg = new FamilyMapperDialog(doc);
                    if (dlg.ShowDialog() == true)
                        SetStatus("✅ Saved Family Mapping & Routing Preferences.");
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ " + ex.Message));
        }

        private DataGrid BuildHvacAchGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                IsReadOnly = false,
                Height = 195,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 11.0,
                Margin = new Thickness(0, 0, 0, 6)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "Occupancy",
                ItemsSource = Enum.GetValues(typeof(RoomActivityKind)),
                SelectedItemBinding = new System.Windows.Data.Binding("Activity") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
                Width = 68
            });
            dg.Columns.Add(new DataGridTextColumn { Header = "TR", Binding = new System.Windows.Data.Binding("SuggestedTr") { StringFormat = "0.0", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 36, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Units", Binding = new System.Windows.Data.Binding("DuctedSplitUnitCount") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 38, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "ACH", Binding = new System.Windows.Data.Binding("SuggestedAch") { StringFormat = "0.0", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 38, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "CFM", Binding = new System.Windows.Data.Binding("CalculatedCfm") { StringFormat = "0" }, Width = 48, IsReadOnly = true, ElementStyle = txtStyle });
            return dg;
        }

        public void SetStatus(string msg) => Dispatcher.Invoke(() => _lblStatus.Text = msg ?? "");

        private static double ParsePosDouble(string s, double defVal)
        {
            return double.TryParse((s ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v > 0.0 ? v : defVal;
        }

        private static double ParseNonNegDouble(string s, double defVal)
        {
            return double.TryParse((s ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v >= 0.0 ? v : defVal;
        }

        private static WpfGrid MakeParamGrid()
        {
            var g = new WpfGrid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            return g;
        }

        private static WpfTextBox MakeParamBox(string defaultVal) => new WpfTextBox
        {
            Text = defaultVal,
            Height = 23,
            FlowDirection = FlowDirection.LeftToRight,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 25, 36)),
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 240, 180)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 120)),
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold
        };

        private static void AddParamRow(WpfGrid g, int r, string label, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(27) });
            var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 228, 242)) };
            WpfGrid.SetRow(tb, r); WpfGrid.SetColumn(tb, 0);
            WpfGrid.SetRow(ctrl, r); WpfGrid.SetColumn(ctrl, 1);
            g.Children.Add(tb); g.Children.Add(ctrl);
        }

        private static Border WrapDarkCard(UIElement child) => new Border
        {
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 34, 45)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(60, 76, 98)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 2, 0, 6),
            Child = child
        };

        private static TabItem MakeTab(string hdr, UIElement content) => new TabItem
        {
            Header = hdr, Content = content, FontSize = 11.0, FontWeight = FontWeights.SemiBold
        };

        private static ScrollViewer WrapScroll(UIElement el) => new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = el
        };

        private static TextBlock MakeTitle(string txt) => new TextBlock
        {
            Text = txt, FontSize = 11.4, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6)
        };

        private static Button MakeBtn(string text, WpfColor bg, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 34, Margin = new Thickness(0, 4, 0, 4),
                Background = new WpfSolidColorBrush(bg), Foreground = WpfBrushes.White,
                FontSize = 11.2, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick?.Invoke();
            return b;
        }

        private static CheckBox MakeCheck(string text, bool isChecked) => new CheckBox
        {
            Content = text, IsChecked = isChecked,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 230, 240)),
            FontSize = 10.9, Margin = new Thickness(0, 2, 0, 4)
        };
    }
}
