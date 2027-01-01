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
    public enum MepSystemModuleKind
    {
        Fire = 0,
        Hvac = 1,
        FireAlarm = 2,
        LifeSafety = 3,
        About = 4
    }

    /// <summary>
    /// Dedicated Standalone Top-Ribbon Window per MEP System (v3.2.0):
    /// Replaces the crowded all-in-one side panel — each Ribbon button (Fire, HVAC, Fire Alarm, Life Safety, About)
    /// opens ONLY its own focused workspace with: [Arch] | [Auto Design] | [Views 2D/3D] (plus [Gas / CO2] inside Fire)!
    /// </summary>
    public class MepSystemModuleWindow : Window
    {
        private static readonly Dictionary<MepSystemModuleKind, MepSystemModuleWindow> _openWindows =
            new Dictionary<MepSystemModuleKind, MepSystemModuleWindow>();

        private readonly MepSystemModuleKind _moduleKind;
        private readonly ObservableCollection<MepFloorPlanItem> _floors;
        private readonly ObservableCollection<MepRoomModel> _rooms;
        private readonly SystemArchSubTabControl _archSubTab;
        private readonly TextBlock _lblStatus;

        public static void ShowOrActivate(MepSystemModuleKind kind, Document activeDoc = null)
        {
            if (activeDoc != null && !activeDoc.IsFamilyDocument)
                MepProjectStateManager.SyncFloorPlansFromDocument(activeDoc);

            if (_openWindows.TryGetValue(kind, out MepSystemModuleWindow existing) && existing != null && existing.IsLoaded)
            {
                try
                {
                    existing.RefreshArchTab();
                    if (existing.WindowState == WindowState.Minimized)
                        existing.WindowState = WindowState.Normal;
                    existing.Activate();
                    return;
                }
                catch
                {
                    _openWindows.Remove(kind);
                }
            }

            var win = new MepSystemModuleWindow(kind);
            _openWindows[kind] = win;
            win.Closed += (s, e) =>
            {
                if (_openWindows.TryGetValue(kind, out var cur) && cur == win)
                    _openWindows.Remove(kind);
            };
            win.Show();
        }

        public MepSystemModuleWindow(MepSystemModuleKind kind)
        {
            _moduleKind = kind;
            _floors = MepProjectStateManager.Floors;
            _rooms = MepProjectStateManager.Rooms;

            GetModuleHeaderMeta(kind, out string winTitle, out string bannerTitle, out string bannerSub, out WpfColor accentColor);

            Title = $"MEP AUTO BIM — {winTitle} (v{LicenseConfig.CurrentVersion})";
            string winIconKey = kind == MepSystemModuleKind.Fire ? "fire"
                : (kind == MepSystemModuleKind.Hvac ? "hvac"
                : (kind == MepSystemModuleKind.FireAlarm ? "alarm"
                : (kind == MepSystemModuleKind.LifeSafety ? "lifesafety" : "about")));
            try { var ic = RibbonIconHelper.LoadIcon32(winIconKey); if (ic != null) Icon = ic; } catch { }
            Width = kind == MepSystemModuleKind.About ? 470 : (kind == MepSystemModuleKind.Hvac ? 760 : 600);
            Height = kind == MepSystemModuleKind.About ? 430 : 740;
            MinWidth = 420;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            // Top Banner
            var header = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 28)),
                BorderBrush = new WpfSolidColorBrush(accentColor),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(14, 9, 14, 9)
            };
            var hGrid = new WpfGrid();
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hdrStack = new StackPanel();
            hdrStack.Children.Add(new TextBlock
            {
                Text = bannerTitle,
                FontSize = 14.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(accentColor)
            });
            hdrStack.Children.Add(new TextBlock
            {
                Text = $"{bannerSub}  |  v{LicenseConfig.CurrentVersion}",
                FontSize = 10.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(170, 190, 214))
            });
            WpfGrid.SetColumn(hdrStack, 0);
            hGrid.Children.Add(hdrStack);

            if (kind != MepSystemModuleKind.About)
            {
                var btnRefresh = new Button
                {
                    Content = "🔄 Refresh", Height = 26, Padding = new Thickness(10, 0, 10, 0),
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(48, 66, 92)),
                    Foreground = WpfBrushes.White, FontSize = 10.8, FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                btnRefresh.Click += (s, e) =>
                    RevitExternalEventDispatcher.Enqueue("Refresh Floor Plans", (app, doc) => MepProjectStateManager.SyncFloorPlansFromDocument(doc));
                WpfGrid.SetColumn(btnRefresh, 1);
                hGrid.Children.Add(btnRefresh);
            }
            header.Child = hGrid;
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            // Footer Status Bar
            var footer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(14, 18, 24)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(55, 68, 86)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 6, 12, 6)
            };
            var footStack = new StackPanel();
            _lblStatus = new TextBlock
            {
                Text = !string.IsNullOrEmpty(RevitSilentAutoUpdater.LastAppliedVersionNotice)
                    ? RevitSilentAutoUpdater.LastAppliedVersionNotice
                    : $"Ready — {winTitle} module active. Dedicated 2D, 3D & Sheets created automatically.",
                FontSize = 10.9, TextWrapping = TextWrapping.Wrap,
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

            // Main Module Content
            if (kind == MepSystemModuleKind.About)
            {
                dock.Children.Add(BuildAboutContent());
            }
            else
            {
                _archSubTab = new SystemArchSubTabControl(
                    winTitle, _floors, _rooms,
                    onSelectionChangedAutoScan: MepProjectStateManager.TriggerAutoScanForCheckedFloors,
                    onAutoCreateSpaces: MepProjectStateManager.RunAutoCreateSpacesForCheckedFloors);

                var innerTabs = new TabControl
                {
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32)),
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(6, 6, 6, 4)
                };

                innerTabs.Items.Add(MakeTab("Arch", _archSubTab));

                switch (kind)
                {
                    case MepSystemModuleKind.Fire:
                        innerTabs.Items.Add(MakeTab("Auto Design", BuildFireDesignContent()));
                        innerTabs.Items.Add(MakeTab("Gas (CO2 / FM-200 / Novec)", BuildCleanAgentDesignContent()));
                        innerTabs.Items.Add(MakeTab("Views 2D/3D", BuildSystemViewsBrowserSubTab("Fire & Gas Systems", MepSystemSheetKind.FireFighting, MepSystemSheetKind.CleanAgentSuppression)));
                        break;

                    case MepSystemModuleKind.Hvac:
                        innerTabs.Items.Add(MakeTab("Auto Design", BuildHvacDesignContent()));
                        innerTabs.Items.Add(MakeTab("Views 2D/3D", BuildSystemViewsBrowserSubTab("HVAC & Smoke 3D", MepSystemSheetKind.HvacSupply, MepSystemSheetKind.SmokeExtract)));
                        break;

                    case MepSystemModuleKind.FireAlarm:
                        innerTabs.Items.Add(MakeTab("Auto Design", BuildAlarmDesignContent()));
                        innerTabs.Items.Add(MakeTab("Views 2D/3D", BuildSystemViewsBrowserSubTab("Fire Alarm & EL", MepSystemSheetKind.FireAlarmAndLighting)));
                        break;

                    case MepSystemModuleKind.LifeSafety:
                        innerTabs.Items.Add(MakeTab("Auto Design", BuildLifeSafetyDesignContent()));
                        innerTabs.Items.Add(MakeTab("Views 2D/3D", BuildSystemViewsBrowserSubTab("Life Safety BIM", MepSystemSheetKind.LifeSafety)));
                        break;
                }

                // Default directly to Auto Design if floors are already scanned, else Arch!
                innerTabs.SelectedIndex = _rooms.Count > 0 ? 1 : 0;
                dock.Children.Add(innerTabs);
            }

            Content = dock;

            MepProjectStateManager.StateUpdated += OnSharedStateUpdated;
            MepProjectStateManager.StatusBroadcast += OnSharedStatusBroadcast;
            Closed += (s, e) =>
            {
                MepProjectStateManager.StateUpdated -= OnSharedStateUpdated;
                MepProjectStateManager.StatusBroadcast -= OnSharedStatusBroadcast;
            };

            RefreshArchTab();
        }

        private void OnSharedStateUpdated(ArchScanResult scan)
        {
            Dispatcher.Invoke(() =>
            {
                if (_archSubTab != null)
                {
                    _archSubTab.RebuildFloorCheckboxes();
                    _archSubTab.UpdateScanStats(scan);
                }
            });
        }

        private void OnSharedStatusBroadcast(string msg)
        {
            SetStatus(msg);
        }

        public void RefreshArchTab()
        {
            if (_archSubTab != null)
            {
                _archSubTab.RebuildFloorCheckboxes();
                if (MepProjectStateManager.LatestScan != null)
                    _archSubTab.UpdateScanStats(MepProjectStateManager.LatestScan);
            }
        }

        private static void GetModuleHeaderMeta(
            MepSystemModuleKind kind, out string shortTitle, out string bannerTitle, out string sub, out WpfColor accent)
        {
            switch (kind)
            {
                case MepSystemModuleKind.Fire:
                    shortTitle = "Fire Fighting & Gas";
                    bannerTitle = "FIRE FIGHTING & GASEOUS SUPPRESSION 3D";
                    sub = "Sprinklers (NFPA 13) • Corridor FHC (30m) • Extinguishers (22m) • CO2 / FM-200 / Novec 1230";
                    accent = WpfColor.FromRgb(235, 78, 78);
                    break;
                case MepSystemModuleKind.Hvac:
                    shortTitle = "HVAC & Smoke Extract";
                    bannerTitle = "HVAC & SMOKE EXTRACT 3D SUITE";
                    sub = "Ducted Split • Central AHU • Wall Split • 45° Take-Offs • Linear Slot + Plenum • Smoke Extract";
                    accent = WpfColor.FromRgb(72, 188, 255);
                    break;
                case MepSystemModuleKind.FireAlarm:
                    shortTitle = "Fire Alarm & Emergency Lighting";
                    bannerTitle = "FIRE ALARM, EMERGENCY LIGHTING & EXIT";
                    sub = "NFPA 72 SD/HD/CO Loops • MCP & Horn/Strobe • BS 5266 Emergency Lights • EXIT Signs";
                    accent = WpfColor.FromRgb(205, 115, 245);
                    break;
                case MepSystemModuleKind.LifeSafety:
                    shortTitle = "Life Safety BIM";
                    bannerTitle = "LIFE SAFETY & EGRESS COMPLIANCE (SBC 201 / NFPA 101)";
                    sub = "Remote Standing Person • PathOfTravel (TD & CP) • Exit Zones • Escape Facades • Fire Walls";
                    accent = WpfColor.FromRgb(78, 212, 138);
                    break;
                default:
                    shortTitle = "About & Settings";
                    bannerTitle = "MEP AUTO BIM — SETTINGS, LICENSE & ABOUT";
                    sub = "Family Mapping • Activation • Always-On Silent Auto-Updater";
                    accent = WpfColor.FromRgb(105, 210, 255);
                    break;
            }
        }

        // =====================================================================
        // 1. FIRE FIGHTING AUTO DESIGN (Includes Per-Room Sprinklers / CO2 / FM-200 / Novec / None!)
        // =====================================================================
        private UIElement BuildFireDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle("Fire Fighting 3D — Sprinklers, Corridor FHC (30m), Extinguishers (22m) & Room Protection"));

            // Per-Room Protection Selector right inside Fire so user picks which rooms get Sprinklers vs CO2 / FM-200 / Novec / None!
            var dgFireRooms = BuildFireRoomProtectionGrid();
            sp.Children.Add(new TextBlock
            {
                Text = "Assign each room's protection below (Sprinklers / CO2 / FM200 / Novec1230 / None — Gas & None rooms are excluded from water sprinklers):",
                FontSize = 10.6, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 198, 198)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            Action<RoomFireProtectionKind> setSelFire = kind =>
            {
                var targets = dgFireRooms.SelectedItems.Cast<MepRoomModel>().ToList();
                if (targets.Count == 0) targets = _rooms.ToList();
                foreach (var rm in targets) rm.RoomFireProtection = kind;
                dgFireRooms.Items.Refresh();
            };

            var chipBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            chipBar.Children.Add(MakeChipBtn("Sprinklers", WpfColor.FromRgb(185, 45, 45), () => setSelFire(RoomFireProtectionKind.Sprinklers)));
            chipBar.Children.Add(MakeChipBtn("CO2", WpfColor.FromRgb(138, 46, 155), () => setSelFire(RoomFireProtectionKind.CO2)));
            chipBar.Children.Add(MakeChipBtn("FM-200", WpfColor.FromRgb(118, 52, 165), () => setSelFire(RoomFireProtectionKind.FM200)));
            chipBar.Children.Add(MakeChipBtn("Novec 1230", WpfColor.FromRgb(90, 68, 175), () => setSelFire(RoomFireProtectionKind.Novec1230)));
            chipBar.Children.Add(MakeChipBtn("None", WpfColor.FromRgb(82, 88, 98), () => setSelFire(RoomFireProtectionKind.None)));
            sp.Children.Add(chipBar);
            sp.Children.Add(dgFireRooms);

            var cmbHazard = new WpfComboBox { Height = 26, Margin = new Thickness(0, 2, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbHazard);
            cmbHazard.Items.Add("Light Hazard — 20.9 m² (4.6m × 4.5m)");
            cmbHazard.Items.Add("Ordinary Hazard — 12.1 m² (3.6m × 3.3m)");
            cmbHazard.Items.Add("Extra Hazard — 9.3 m² (3.0m × 3.0m)");
            cmbHazard.SelectedIndex = 1;
            sp.Children.Add(cmbHazard);

            var cmbPattern = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbPattern);
            cmbPattern.Items.Add("Tree: Feed Main (6\") → Sub-Mains (every X m) → L/R Branches");
            cmbPattern.Items.Add("Direct: Single Main → Branch Lines");
            cmbPattern.SelectedIndex = 0;
            sp.Children.Add(cmbPattern);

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
            var chkReplace = MakeCheck("Delete previous Fire run before regenerating", false);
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

                var excludedIds = new HashSet<long>(_rooms
                    .Where(r0 => r0.RoomFireProtection != RoomFireProtectionKind.Sprinklers)
                    .Select(r0 => r0.SourceElementId));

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
                    ExcludedCleanAgentRoomIds = excludedIds
                };
                bool createSheet = chkSheet.IsChecked == true;
                bool replaceOld = chkReplace.IsChecked == true;

                DismissWindowForWork();
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Complete 3D Fire Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.PendentSprinkler, StandardMepFamilyKind.FireHoseCabinet,
                            StandardMepFamilyKind.ZoneControlValve, StandardMepFamilyKind.TestDrainValve,
                            StandardMepFamilyKind.PressureReducingValve, StandardMepFamilyKind.FireExtinguisher);
                        BuiltInStandardFamilyEngine.PrebuildPipeCrossFittingRfa(app.Application);

                        XYZ riserPt = uidoc.Selection.PickPoint("Pick Fire Riser Location");
                        bool runFailed = false;
                        MepStatusStrip.Start("Fire 3D: Scanning architectural floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Fire 3D: Preparing dedicated 2D/3D views & sheets...", 10);

                            DedicatedRunSession session = null;
                            FireNetwork3DReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Fire Fighting 3D + Dedicated Sheet"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.FireFighting, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld, MinTopClipOverrideMm = opts.OverrideMainPipeLevelM > 1.5 ? (opts.OverrideMainPipeLevelM * 1000.0 + 600.0) : 0.0 }, scan);
                                rep = AutoFireFighting3DEngine.BuildCompleteNetworkFromRiser(doc, riserPt, checkedFloors, scan, opts, session);
                                MepStatusStrip.Report("Fire 3D: Finalizing sheets & viewports...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                            if (rep != null)
                                SetStatus($"✅ Fire 3D ({rep.RunTag}): {rep.SubMainsCreated} Sub-Mains | {rep.SprinklersPlaced} Sprinklers | {rep.FhcPlaced} FHC | {rep.ExtinguishersPlaced} FE.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Fire 3D failed" : "Fire 3D Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.FireFighting));
            sp.Children.Add(MakeBtn("⚙️ Pipe Types & Built-in Standard Families Setup", WpfColor.FromRgb(62, 74, 90), OpenMapperViaEvent));
            return WrapScroll(sp);
        }

        private DataGrid BuildFireRoomProtectionGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, SelectionMode = DataGridSelectionMode.Extended,
                Height = 145, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.6, Margin = new Thickness(0, 0, 0, 5)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Flr", Binding = new System.Windows.Data.Binding("LevelName"), Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "Protection", ItemsSource = Enum.GetValues(typeof(RoomFireProtectionKind)), SelectedItemBinding = new System.Windows.Data.Binding("RoomFireProtection") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 92 });
            dg.Columns.Add(new DataGridTextColumn { Header = "System", Binding = new System.Windows.Data.Binding("FireProtectionDisplay"), Width = 112, IsReadOnly = true, ElementStyle = txtStyle });
            return dg;
        }

        // =====================================================================
        // 2. GAS / CLEAN AGENT SUPPRESSION (Inside Fire Window!)
        // =====================================================================
        private UIElement BuildCleanAgentDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle("Gaseous Fire Suppression — CO2 / FM-200 / Novec 1230 (Auto 3D + Report)"));
            sp.Children.Add(new TextBlock
            {
                Text = "Select rooms below and assign CO2, FM-200, or Novec 1230 (edit Height if needed). Cylinders & panels are placed outside the room door:",
                FontSize = 10.6, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 205, 225)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            sp.Children.Add(BuildCleanAgentGrid());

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

                DismissWindowForWork();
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

                        bool runFailed = false;
                        MepStatusStrip.Start("Gas Suppression: Scanning floors & rooms...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Gas Suppression: Preparing dedicated 2D/3D views...", 12);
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
                                MepStatusStrip.Report("Gas Suppression: Finalizing sheets & report...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                            if (rep != null)
                                SetStatus($"✅ Gas Systems ({rep.RunTag}): {rep.RoomsProtected} Rooms | {rep.CylindersPlaced} Cylinders | {rep.NozzlesPlaced} Nozzles | SD={rep.SmokeDetectorsPlaced}+HD={rep.HeatDetectorsPlaced}.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Gas Suppression failed" : "Gas Suppression Completed!", runFailed); }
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
                ItemsSource = _rooms, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, Height = 195, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.8, Margin = new Thickness(0, 0, 0, 6)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 48, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 48, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "H(m)", Binding = new System.Windows.Data.Binding("CustomRoomHeightM") { StringFormat = "0.00", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 48, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Vol", Binding = new System.Windows.Data.Binding("RoomVolumeM3") { StringFormat = "0.0" }, Width = 52, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "System", ItemsSource = Enum.GetValues(typeof(SuppressionSystemKind)), SelectedItemBinding = new System.Windows.Data.Binding("SuppressionAgent") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 105 });
            return dg;
        }

        // =====================================================================
        // 3. HVAC & SMOKE AUTO DESIGN (100% English)
        // =====================================================================
        private UIElement BuildHvacDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle("HVAC & Smoke 3D — Per-Room Mixed Systems (Central AHU / CHW FCU / Ducted Split / Wall Split)"));

            var cmbSysArch = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbSysArch);
            cmbSysArch.Items.Add("Mode: Per-Room Mixed Mode (Uses Table 'HVAC System' Column — Default)");
            cmbSysArch.Items.Add("Preset — Set All Rooms: Ducted Split Unit per Room");
            cmbSysArch.Items.Add("Preset — Set All Rooms: Central AHU Ducted (Supply + Return)");
            cmbSysArch.Items.Add("Preset — Set All Rooms: Wall-Mounted Split AC (Max 3.0 TR)");
            cmbSysArch.Items.Add("Preset — Set All Rooms: Chilled Water FCU");
            cmbSysArch.SelectedIndex = 0;
            sp.Children.Add(cmbSysArch);

            var cmbSizingMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbSizingMode);
            cmbSizingMode.Items.Add("Sizing: Auto Tonnage by Occupancy (+25% | TR x 400 CFM)");
            cmbSizingMode.Items.Add("Sizing: Manual Tonnage (TR Column x 400 CFM)");
            cmbSizingMode.Items.Add("Sizing: Air Changes per Hour (ACH Column)");
            cmbSizingMode.SelectedIndex = 0;
            sp.Children.Add(cmbSizingMode);

            var cmbReturnMode = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbReturnMode);
            cmbReturnMode.Items.Add("Return: Ducted Ceiling Return — Matches Supply (Magenta/Pink)");
            cmbReturnMode.Items.Add("Return: Free Ceiling Return — Matches Supply");
            cmbReturnMode.Items.Add("Return: Low-Level Return Ducted (Wall Grille @ 350mm)");
            cmbReturnMode.Items.Add("Return: Supply Only (No Return)");
            cmbReturnMode.SelectedIndex = 0;
            sp.Children.Add(cmbReturnMode);

            // Batch-Assign Colored Chip Bar (identical to Full Project & Fire!)
            var dgHvac = BuildHvacAchGrid();
            sp.Children.Add(new TextBlock
            {
                Text = "Select rows (Shift/Ctrl+Click) to batch-assign HVAC System or Diffuser across rooms:",
                FontSize = 10.6, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 208, 232)),
                Margin = new Thickness(0, 2, 0, 4)
            });

            Action<Action<MepRoomModel>> applySelected = act =>
            {
                var targets = dgHvac.SelectedItems.Cast<MepRoomModel>().ToList();
                if (targets.Count == 0) targets = _rooms.ToList();
                foreach (var rm in targets) act(rm);
                dgHvac.Items.Refresh();
            };

            var chipBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            chipBar.Children.Add(MakeChipBtn("Central AHU", WpfColor.FromRgb(25, 118, 175), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.CentralAHU)));
            chipBar.Children.Add(MakeChipBtn("CHW FCU (Water)", WpfColor.FromRgb(14, 140, 185), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.ChilledWaterFCU)));
            chipBar.Children.Add(MakeChipBtn("Ducted Split", WpfColor.FromRgb(32, 145, 118), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.DuctedSplit)));
            chipBar.Children.Add(MakeChipBtn("Wall Split", WpfColor.FromRgb(172, 108, 30), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.WallSplit)));
            chipBar.Children.Add(MakeChipBtn("Unconditioned", WpfColor.FromRgb(85, 92, 104), () => applySelected(r => r.AssignedHvacSystem = RoomHvacSystemKind.Unconditioned)));
            chipBar.Children.Add(MakeChipBtn("Linear Slot", WpfColor.FromRgb(65, 95, 145), () => applySelected(r => r.AssignedDiffuserStyle = RoomDiffuserPreference.LinearSlot)));
            chipBar.Children.Add(MakeChipBtn("Square 600x600", WpfColor.FromRgb(82, 82, 130), () => applySelected(r => r.AssignedDiffuserStyle = RoomDiffuserPreference.Square60x60)));
            sp.Children.Add(chipBar);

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
                dgHvac.Items.Refresh();
            };
            cmbSizingMode.SelectionChanged += (s, e) => syncRoomsSizingDisplay();
            cmbSysArch.SelectionChanged += (s, e) =>
            {
                if (cmbSysArch.SelectedIndex == 1)
                {
                    foreach (var rm in _rooms)
                        if (rm.AssignedHvacSystem != RoomHvacSystemKind.Unconditioned) rm.AssignedHvacSystem = RoomHvacSystemKind.DuctedSplit;
                    cmbReturnMode.SelectedIndex = 1;
                }
                else if (cmbSysArch.SelectedIndex == 2)
                {
                    foreach (var rm in _rooms)
                        if (rm.AssignedHvacSystem != RoomHvacSystemKind.Unconditioned) rm.AssignedHvacSystem = RoomHvacSystemKind.CentralAHU;
                    cmbReturnMode.SelectedIndex = 0;
                }
                else if (cmbSysArch.SelectedIndex == 3)
                {
                    foreach (var rm in _rooms)
                        if (rm.AssignedHvacSystem != RoomHvacSystemKind.Unconditioned) rm.AssignedHvacSystem = RoomHvacSystemKind.WallSplit;
                }
                else if (cmbSysArch.SelectedIndex == 4)
                {
                    foreach (var rm in _rooms)
                        if (rm.AssignedHvacSystem != RoomHvacSystemKind.Unconditioned) rm.AssignedHvacSystem = RoomHvacSystemKind.ChilledWaterFCU;
                }
                syncRoomsSizingDisplay();
            };

            sp.Children.Add(dgHvac);

            var cmbDiffKind = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 5) };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cmbDiffKind);
            cmbDiffKind.Items.Add("Linear Slot Size: Auto by CFM (1.2 / 1.5 / 1.8 / 2.4m)");
            cmbDiffKind.Items.Add("Linear Slot Size: 1200mm (4ft, 2-Slot)");
            cmbDiffKind.Items.Add("Linear Slot Size: 1500mm (5ft, 2-Slot)");
            cmbDiffKind.Items.Add("Linear Slot Size: 1800mm (6ft, 3-Slot)");
            cmbDiffKind.Items.Add("Linear Slot Size: 2400mm (8ft, 3-Slot)");
            cmbDiffKind.Items.Add("Override All Diffusers: Square Ceiling Diffuser — 600x600mm");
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
            AddParamRow(pg, 3, "Max Tonnage per Ducted / FCU Unit (TR):", txtMaxUnitTr);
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

            sp.Children.Add(MakeBtn("❄️ Generate HVAC 3D (Supply Blue + Return Magenta + 45° Take-Off)", WpfColor.FromRgb(32, 130, 180), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ Please check at least one floor in the Arch tab first."); return; }

                HvacReturnMode retMode;
                switch (cmbReturnMode.SelectedIndex)
                {
                    case 0: retMode = HvacReturnMode.CeilingReturnDucted; break;
                    case 1: retMode = HvacReturnMode.FreeCeilingReturnNoDuct; break;
                    case 2: retMode = HvacReturnMode.LowReturnDucted; break;
                    default: retMode = HvacReturnMode.NoReturn; break;
                }

                var szMode = (HvacLoadSizingMode)Math.Max(0, Math.Min(2, cmbSizingMode.SelectedIndex));
                bool isSquareOverride = cmbDiffKind.SelectedIndex == 5;
                var slotSizeOpt = isSquareOverride
                    ? LinearSlotSizeOption.AutoByCfm
                    : (LinearSlotSizeOption)Math.Max(0, Math.Min(4, cmbDiffKind.SelectedIndex));

                var editedRoomsSnapshot = _rooms.ToList();
                if (isSquareOverride)
                {
                    foreach (var r0 in editedRoomsSnapshot)
                        if (r0.AssignedDiffuserStyle != RoomDiffuserPreference.None) r0.AssignedDiffuserStyle = RoomDiffuserPreference.Square60x60;
                }

                var checkedLevelIds = new HashSet<long>(checkedFloors.Select(f0 => f0.LevelElementId));
                bool needsAhuPick = editedRoomsSnapshot.Any(r0 => checkedLevelIds.Contains(r0.LevelElementId) && r0.AssignedHvacSystem == RoomHvacSystemKind.CentralAHU);

                var opts = new Hvac3DOptions
                {
                    SystemArchitecture = HvacSystemArchitecture.CentralAhuDucted,
                    ReturnMode = retMode,
                    LoadSizingMode = szMode,
                    CoolingSafetyPercent = 25.0,
                    CfmPerTon = 400.0,
                    DiffuserKind = isSquareOverride ? SupplyDiffuserKind.Square60x60 : SupplyDiffuserKind.LinearSlotWithPlenum,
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

                DismissWindowForWork();

                RevitExternalEventDispatcher.Enqueue(
                    "Generate HVAC 3D Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;

                        BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application,
                            StandardMepFamilyKind.SupplyDiffuser, StandardMepFamilyKind.ReturnGrille,
                            StandardMepFamilyKind.LowReturnGrille, StandardMepFamilyKind.DuctedSplitUnit,
                            StandardMepFamilyKind.ChilledWaterFcu,
                            StandardMepFamilyKind.VolumeDamperVcd, StandardMepFamilyKind.FireSmokeDamperFsd,
                            StandardMepFamilyKind.WallSplitIndoorUnit, StandardMepFamilyKind.WallSplitOutdoorUnit,
                            StandardMepFamilyKind.LinearSlotDiffuserPlenum);
                        BuiltInStandardFamilyEngine.PrebuildLinearSlotDiffuserVariants(app.Application);
                        BuiltInStandardFamilyEngine.PrebuildBeveled45TakeoffVariants(app.Application);
                        if (opts.PlaceVolumeControlDamper) BuiltInStandardFamilyEngine.PrebuildExactSizedVcdVariants(app.Application);

                        XYZ ahuPt = !needsAhuPick
                            ? XYZ.Zero
                            : uidoc.Selection.PickPoint("Pick Main Duct / AHU Shaft Location");
                        bool runFailed = false;
                        MepStatusStrip.Start("HVAC 3D: Scanning architectural floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("HVAC 3D: Preparing dedicated 2D/3D views & sheets...", 10);

                            DedicatedRunSession session = null;
                            Hvac3DReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — HVAC 3D + Dedicated Sheet"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.HvacSupply, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);
                                rep = AutoHvacAndSmoke3DEngine.BuildMixedPerRoomHvacNetwork(doc, ahuPt, checkedFloors, editedRoomsSnapshot, scan, opts, session);
                                MepStatusStrip.Report("HVAC 3D: Finalizing sheets & viewports...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "HVAC 3D failed" : "HVAC 3D Completed!", runFailed); }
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

                DismissWindowForWork();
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
                        bool runFailed = false;
                        MepStatusStrip.Start("Smoke Extract 3D: Scanning floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Smoke Extract 3D: Preparing dedicated views...", 12);

                            DedicatedRunSession session = null;
                            Hvac3DReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Smoke Extract 3D + Dedicated Sheet"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.SmokeExtract, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);
                                rep = AutoHvacAndSmoke3DEngine.BuildSmokeExtract3DNetwork(doc, fanPt, checkedFloors, scan, opts, session);
                                MepStatusStrip.Report("Smoke Extract 3D: Finalizing sheets...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                            if (rep != null)
                                SetStatus($"✅ Smoke Extract 3D ({rep.RunTag}): {rep.TerminalsPlaced} SMG | ESP={rep.EstimatedEspPa:0} Pa.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Smoke Extract failed" : "Smoke Extract Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.HvacSupply));
            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.SmokeExtract));
            return WrapScroll(sp);
        }

        private DataGrid BuildHvacAchGrid()
        {
            var dg = new DataGrid
            {
                ItemsSource = _rooms, AutoGenerateColumns = false, CanUserAddRows = false,
                IsReadOnly = false, SelectionMode = DataGridSelectionMode.Extended,
                Height = 205, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.8, Margin = new Thickness(0, 0, 0, 6)
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(dg);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            var editStyle = WpfDarkThemeHelper.CreateDarkEditingTextBoxStyle();

            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 44, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "HVAC System", ItemsSource = Enum.GetValues(typeof(RoomHvacSystemKind)), SelectedItemBinding = new System.Windows.Data.Binding("AssignedHvacSystem") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 98 });
            dg.Columns.Add(new DataGridTextColumn { Header = "TR", Binding = new System.Windows.Data.Binding("SuggestedTr") { StringFormat = "0.0", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 38, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "Units", Binding = new System.Windows.Data.Binding("DuctedSplitUnitCount") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 38, IsReadOnly = false, ElementStyle = txtStyle, EditingElementStyle = editStyle });
            dg.Columns.Add(new DataGridTextColumn { Header = "CFM", Binding = new System.Windows.Data.Binding("CalculatedCfm") { StringFormat = "0" }, Width = 48, IsReadOnly = true, ElementStyle = txtStyle });
            dg.Columns.Add(new DataGridComboBoxColumn { Header = "Diffuser", ItemsSource = Enum.GetValues(typeof(RoomDiffuserPreference)), SelectedItemBinding = new System.Windows.Data.Binding("AssignedDiffuserStyle") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 78 });
            dg.Columns.Add(new DataGridTextColumn { Header = "Qty", Binding = new System.Windows.Data.Binding("EstimatedDiffuserCount"), Width = 32, IsReadOnly = true, ElementStyle = txtStyle });
            return dg;
        }

        // =====================================================================
        // 4. FIRE ALARM, EMERGENCY LIGHTING & EXIT AUTO DESIGN
        // =====================================================================
        private UIElement BuildAlarmDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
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

                DismissWindowForWork();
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

                        bool runFailed = false;
                        MepStatusStrip.Start("Fire Alarm & EL: Scanning floors...");
                        try
                        {
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Fire Alarm & EL: Preparing dedicated views...", 12);
                            DedicatedRunSession session = null;
                            FireAlarmAndLightingReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Fire Alarm & EL + Dedicated Sheet"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.FireAlarmAndLighting, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);
                                rep = AutoFireAlarmAndLighting3DEngine.BuildAlarmLightingAndExitSystem(doc, checkedFloors, scan, opts, session);
                                MepStatusStrip.Report("Fire Alarm & EL: Finalizing sheets...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                            if (rep != null)
                                SetStatus($"✅ Alarm & EL ({rep.RunTag}): {rep.SmokeDetectorsPlaced + rep.HeatOrMultiDetectorsPlaced} Detectors | {rep.EmergencyLightsPlaced} EM Lights | {rep.ExitSignsPlaced} EXIT.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Fire Alarm failed" : "Fire Alarm & EL Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.FireAlarmAndLighting));
            return WrapScroll(sp);
        }

        // =====================================================================
        // 5. LIFE SAFETY AUTO DESIGN
        // =====================================================================
        private UIElement BuildLifeSafetyDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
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

                DismissWindowForWork();
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Life Safety Plan + Sheet",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        bool runFailed = false;
                        MepStatusStrip.Start("Life Safety: Preparing families & scanning floors...");
                        try
                        {
                            BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(app.Application, StandardMepFamilyKind.StandingPerson);
                            var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                            MepStatusStrip.Report("Life Safety: Preparing dedicated views & sheets...", 14);

                            DedicatedRunSession session = null;
                            LifeSafetyReport rep = null;

                            using (var tx = new Transaction(doc, "MEP AUTO BIM — Life Safety Plan + Dedicated Sheet"))
                            {
                                tx.Start();
                                MepNetworkConnectivityHelper.AttachSilentFailureHandler(tx);
                                session = AutoSheetAndViewManager.PrepareDedicatedViewsAndSheets(doc, checkedFloors, MepSystemSheetKind.LifeSafety, new DedicatedOutputOptions { CreateDedicatedFloorPlanAndTemplate = true, CreatePerFloor3DViews = true, CreatePrintSheet = createSheet, IsolateFromBaseArchPlan = true, OpenEditablePlanFirst = true, DeletePreviousRunsOfSameSystem = replaceOld }, scan);
                                rep = AutoLifeSafetyEngine.GenerateFullLifeSafetyPlan(doc, checkedFloors, scan, opts, session);
                                MepStatusStrip.Report("Life Safety: Finalizing sheets...", 95);
                                if (session != null) AutoSheetAndViewManager.FinalizeViewportsOnSheets(doc, session);
                                tx.Commit();
                            }

                            if (session != null) AutoSheetAndViewManager.ActivateFirstSheet(uidoc, session);
                            if (rep != null)
                                SetStatus($"✅ Life Safety ({rep.RunTag}): {rep.StandingPersonsPlaced} Remote Point(s) | {rep.PathsOfTravelCreated} PathOfTravel.");
                        }
                        catch { runFailed = true; throw; }
                        finally { MepStatusStrip.Complete(runFailed ? "Life Safety failed" : "Life Safety Plan Completed!", runFailed); }
                    },
                    wrapInTransaction: false,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));

            sp.Children.Add(BuildQuickOpen2D3DBar(MepSystemSheetKind.LifeSafety));
            return WrapScroll(sp);
        }

        // =====================================================================
        // 6. ABOUT & SETTINGS WINDOW CONTENT (Clean, No Phone Number!)
        // =====================================================================
        private UIElement BuildAboutContent()
        {
            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(MakeTitle("Settings, Licensing & Developer Information"));

            sp.Children.Add(MakeBtn("⚙️ Family & Routing Preferences Setup", WpfColor.FromRgb(42, 120, 195), OpenMapperViaEvent));
            sp.Children.Add(MakeBtn("🔑 Activation & License", WpfColor.FromRgb(185, 115, 32), () => RevitLicenseGuard.EnsureAuthorized(forceOpenDialog: true)));
            sp.Children.Add(MakeBtn("☁️ Silent Auto-Update Status", WpfColor.FromRgb(45, 118, 155), () => new RevitSilentUpdateStatusDialog().ShowDialog()));
            sp.Children.Add(MakeBtn("🔄 Refresh Floor Plans from Revit", WpfColor.FromRgb(35, 145, 120), () =>
                RevitExternalEventDispatcher.Enqueue("Refresh Floor Plans", (app, doc) => MepProjectStateManager.SyncFloorPlansFromDocument(doc))));

            var card = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 88, 112)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14), Margin = new Thickness(0, 10, 0, 0)
            };
            var cStack = new StackPanel();
            cStack.Children.Add(new TextBlock { Text = LicenseConfig.PreparedByCredit, FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = WpfBrushes.White });
            cStack.Children.Add(new TextBlock { Text = LicenseConfig.DeveloperTitle, FontSize = 11.4, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 200, 255)), Margin = new Thickness(0, 3, 0, 5) });
            cStack.Children.Add(new TextBlock { Text = $"Email: {LicenseConfig.OwnerEmail}\nVersion: v{LicenseConfig.CurrentVersion}", FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 220, 232)) });
            card.Child = cStack;
            sp.Children.Add(card);
            return WrapScroll(sp);
        }

        // =====================================================================
        // ISOLATED 2D / 3D VIEWS BROWSER SUB-TAB
        // =====================================================================
        private UIElement BuildSystemViewsBrowserSubTab(string sysTitle, params MepSystemSheetKind[] systemKinds)
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle($"Isolated System Views — {sysTitle}"));

            foreach (var k in systemKinds)
                sp.Children.Add(BuildQuickOpen2D3DBar(k));

            var listStack = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            var lblHint = new TextBlock
            {
                Text = "Click 'Refresh System Views List' to list all isolated 2D Floor Plans, 3D Views, and Sheets for this system only:",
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

        private void DismissWindowForWork()
        {
            try
            {
                if (IsLoaded) Close();
            }
            catch { }
        }

        public void SetStatus(string msg)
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

        private static double ParsePosDouble(string s, double defVal) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v > 0.0 ? v : defVal;

        private static double ParseNonNegDouble(string s, double defVal) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && v >= 0.0 ? v : defVal;

        private static WpfGrid MakeParamGrid()
        {
            var g = new WpfGrid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            return g;
        }

        private static WpfTextBox MakeParamBox(string defaultVal) => new WpfTextBox
        {
            Text = defaultVal, Height = 23, FlowDirection = FlowDirection.LeftToRight,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 25, 36)),
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 240, 180)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 120)),
            FontSize = 11.2, FontWeight = FontWeights.SemiBold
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
            Header = new TextBlock { Text = hdr, FontSize = 11.4, FontWeight = FontWeights.SemiBold, Padding = new Thickness(4, 2, 4, 2) },
            Content = content
        };

        private static ScrollViewer WrapScroll(UIElement el) => new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = el
        };

        private static TextBlock MakeTitle(string txt) => new TextBlock
        {
            Text = txt, FontSize = 11.6, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6)
        };

        private static Button MakeChipBtn(string text, WpfColor bg, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 22, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 3),
                Background = new WpfSolidColorBrush(bg), Foreground = WpfBrushes.White,
                FontSize = 10.2, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick?.Invoke();
            return b;
        }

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
