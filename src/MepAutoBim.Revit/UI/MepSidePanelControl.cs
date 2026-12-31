using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Core.Models;
using MepAutoBim.Core.Calculators;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Engines;
using MepAutoBim.Revit.Licensing;
using MepAutoBim.Revit.Threading;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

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
                MinimumWidth = 330
            };
        }
    }

    /// <summary>
    /// اللوحة الجانبية الموحدة (MEP Side Panel — Dark Mode):
    /// • كل نظام (Fire / HVAC / Alarm / Life Safety) يضم داخله تابة فرعية "Arch (Floor Plans)" مسحوبة من المخطط تلقائياً
    /// • بمجرد تعليم الدور/الأدوار يُفحص المعماري تلقائياً بدون أي زر ويحدّث جميع الجداول والأنظمة
    /// </summary>
    public class MepSidePanelControl : UserControl
    {
        private readonly ObservableCollection<MepFloorPlanItem> _floors = new ObservableCollection<MepFloorPlanItem>();
        private readonly ObservableCollection<MepRoomModel> _rooms = new ObservableCollection<MepRoomModel>();
        private readonly List<SystemArchSubTabControl> _archSubTabs = new List<SystemArchSubTabControl>();

        private readonly TextBlock _lblStatus;
        private readonly DataGrid _dgHvacAch;

        public MepSidePanelControl()
        {
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            // الترويسة العلوية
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
                Text = $"Auto-Scan Floor Plans  |  100% Native 3D BIM  |  v{LicenseConfig.CurrentVersion}",
                FontSize = 10.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(155, 175, 200))
            });
            header.Child = hdrStack;
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            // التذييل السفلي المثبّت (الحالة + توقيع المطور)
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
                Text = !string.IsNullOrEmpty(RevitSilentAutoUpdater.LastAppliedVersionNotice) ? RevitSilentAutoUpdater.LastAppliedVersionNotice : "جاهز — التحديث التلقائي الصامت يعمل بالخلفية ويتم سحب Floor Plans تلقائياً.",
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

            // التبويبات الرئيسية للأنظمة: Fire | HVAC | Alarm | Life Safety | About
            var mainTabs = new TabControl
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(4, 5, 4, 4)
            };

            mainTabs.Items.Add(MakeTab("Fire", BuildSystemWithArchSubTab("Fire Fighting 3D", BuildFireDesignContent())));
            mainTabs.Items.Add(MakeTab("HVAC", BuildSystemWithArchSubTab("HVAC & Smoke 3D", BuildHvacDesignContent())));
            mainTabs.Items.Add(MakeTab("Alarm", BuildSystemWithArchSubTab("Fire Alarm, EL & EXIT", BuildAlarmDesignContent())));
            mainTabs.Items.Add(MakeTab("Life Safety", BuildSystemWithArchSubTab("Life Safety BIM", BuildLifeSafetyDesignContent())));
            mainTabs.Items.Add(MakeTab("About", BuildAboutTab()));

            dock.Children.Add(mainTabs);
            Content = dock;
        }

        /// <summary>
        /// يبني داخل كل نظام تبويبين فرعيين: "Arch (Floor Plans)" + "Auto Design 3D"
        /// </summary>
        private UIElement BuildSystemWithArchSubTab(string sysTitle, UIElement designUi)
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
            return innerTabs;
        }

        /// <summary>
        /// يُستدعى تلقائياً عند فتح مشروع أو تغيير View لسحب كل الـ Floor Plans وفحص الدور النشط بدون أي زر
        /// </summary>
        public void SyncFloorPlansFromDocument(Document doc)
        {
            if (doc == null) return;
            var collected = RevitArchScanner.CollectProjectFloorPlans(doc);

            // الحفاظ على الأدوار التي علّمها المستخدم مسبقاً لو كانت موجودة في نفس المشروع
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
                SetStatus($"تم سحب {collected.Count} طابق (Floor Plan) وفحص الأدوار المعلّمة تلقائياً.");
            });
        }

        /// <summary>
        /// يُستدعى تلقائياً فور تعليم أو إلغاء تعليم أي دور من تابة Arch (بدون الحاجة لأي زر)
        /// </summary>
        private void TriggerAutoScanForCheckedFloors()
        {
            var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
            foreach (var sub in _archSubTabs) sub.RebuildFloorCheckboxes();

            if (checkedFloors.Count == 0)
            {
                _rooms.Clear();
                foreach (var sub in _archSubTabs) sub.UpdateScanStats(null);
                SetStatus("علّم دوراً واحداً على الأقل من تابة Arch لبدء الفحص التلقائي.");
                return;
            }

            SetStatus($"جاري الفحص المعماري التلقائي لـ {checkedFloors.Count} طابق...");
            RevitExternalEventDispatcher.Enqueue(
                $"Auto-Scan {checkedFloors.Count} Floor(s)",
                (app, doc) =>
                {
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    Dispatcher.Invoke(() =>
                    {
                        ApplyScanResultToUi(scan);
                        SetStatus($"✅ تم الفحص التلقائي: {scan.Rooms.Count} غرفة | {scan.CorridorCount} طرقة | {scan.Stairs.Count} سلم | {scan.ExitZones.Count} منطقة خروج.");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => SetStatus("❌ خطأ الفحص التلقائي: " + ex.Message));
        }

        private void RunAutoCreateSpacesForCheckedFloors()
        {
            var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
            if (checkedFloors.Count == 0)
            {
                SetStatus("⚠️ علّم دوراً واحداً على الأقل أولاً.");
                return;
            }

            SetStatus("جاري توليد MEP Spaces من الجدران المقفولة...");
            RevitExternalEventDispatcher.Enqueue(
                "Auto Create Spaces from Closed Walls",
                (app, doc) =>
                {
                    int created = RevitArchScanner.AutoCreateSpacesForLevels(doc, checkedFloors);
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    Dispatcher.Invoke(() =>
                    {
                        ApplyScanResultToUi(scan);
                        SetStatus($"✅ تم توليد {created} فراغ جديد وإعادة الفحص تلقائياً ({scan.Rooms.Count} غرفة/فراغ).");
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

        private UIElement BuildFireDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("مكافحة الحريق 3D الكاملة (الرايزر + الرشاشات + صناديق الحريق)"));

            var cmbHazard = new WpfComboBox { Height = 26, Margin = new Thickness(0, 0, 0, 6) };
            cmbHazard.Items.Add("Light Hazard — 20.9 m² (4.6m × 4.5m)");
            cmbHazard.Items.Add("Ordinary Hazard — 12.1 m² (3.6m × 3.3m)");
            cmbHazard.Items.Add("Extra Hazard — 9.3 m² (3.0m × 3.0m)");
            cmbHazard.SelectedIndex = 1;
            sp.Children.Add(cmbHazard);

            sp.Children.Add(MakeCheck("شبكة الرشاشات 3D كاملة (Feed Main + Sub-Mains + Branches + Drops)", true));
            sp.Children.Add(MakeCheck("شبكة صناديق الحريق FHC كاملة في الطرقات (30m + DN65 + Landing Valve)", true));
            sp.Children.Add(MakeCheck("تجهيز كامل تفاصيل الصاعد: ZCV + TDV + PRV (للمباني العالية) + Breeching Inlet", true));

            sp.Children.Add(MakeBtn("🔥 Pick Riser & Generate Complete 3D Fire Network", WpfColor.FromRgb(195, 48, 48), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0)
                {
                    SetStatus("⚠️ علّم دوراً واحداً على الأقل من تابة Arch أولاً.");
                    return;
                }
                var hz = (FireHazardClass)Math.Max(0, cmbHazard.SelectedIndex);
                SetStatus("اضغط في المسقط لتحديد نقطة الرايزر (Riser Point)...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Complete 3D Fire Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;
                        XYZ riserPt = uidoc.Selection.PickPoint("اختر نقطة الرايزر (Fire Riser Location)");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                        var opts = new FireNetwork3DOptions
                        {
                            HazardClass = hz,
                            GenerateSprinklers = true,
                            GenerateFhcNetwork = true,
                            PlaceZcvTdvPrvBreeching = true
                        };
                        var rep = AutoFireFighting3DEngine.BuildCompleteNetworkFromRiser(doc, riserPt, checkedFloors, scan, opts);
                        TaskDialog.Show("MEP AUTO BIM — Fire Network 3D Complete", rep.ToSummaryString());
                        SetStatus($"✅ اكتملت شبكة الحريق: {rep.SprinklersPlaced} رشاش | {rep.FhcPlaced} FHC | {rep.PipesCreated} ماسورة.");
                    },
                    wrapInTransaction: true,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            sp.Children.Add(MakeBtn("⚙️ Pipe Types & Fire Families Setup", WpfColor.FromRgb(62, 74, 90), OpenMapperViaEvent));
            return WrapScroll(sp);
        }

        private UIElement BuildHvacDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("التكييف والتهوية وسحب الدخان 3D (جدول ACH لكل دور معلّم)"));
            sp.Children.Add(_dgHvacAch);

            var chkFsd = MakeCheck("تركيب Fire/Smoke Damper (FSD) تلقائياً عند اختراق جدران الحريق", true);
            chkFsd.Margin = new Thickness(0, 6, 0, 6);
            sp.Children.Add(chkFsd);

            sp.Children.Add(MakeBtn("❄️ Auto HVAC 3D (Diffusers CFM + Ducts + Fittings)", WpfColor.FromRgb(32, 130, 180), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ علّم دوراً واحداً على الأقل من تابة Arch أولاً."); return; }
                bool doFsd = chkFsd.IsChecked == true;
                var editedRoomsSnapshot = _rooms.ToList();
                SetStatus("اضغط في المسقط لتحديد نقطة دخول الصاج الرئيسي / AHU...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate HVAC 3D Network (ACH)",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;
                        XYZ ahuPt = uidoc.Selection.PickPoint("اختر نقطة بداية الصاج الرئيسي (AHU / Shaft Location)");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                        var opts = new Hvac3DOptions { AutoInsertFsdAtFireWalls = doFsd, PlaceTakeOffAndVcd = true };
                        var rep = AutoHvacAndSmoke3DEngine.BuildHvac3DNetwork(doc, ahuPt, checkedFloors, editedRoomsSnapshot, scan, opts);
                        TaskDialog.Show("MEP AUTO BIM — HVAC 3D Complete", rep.ToSummaryString());
                        SetStatus($"✅ التكييف 3D: {rep.TerminalsPlaced} مخرج ({rep.TotalCfm:0} CFM) | {rep.DuctsCreated} صاج | {rep.FsdPlaced} FSD.");
                    },
                    wrapInTransaction: true,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            sp.Children.Add(MakeBtn("💨 Auto Smoke Extract 3D (SEF + 45° Take-Off + VCD + FSD)", WpfColor.FromRgb(42, 108, 155), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ علّم دوراً واحداً على الأقل من تابة Arch أولاً."); return; }
                bool doFsd = chkFsd.IsChecked == true;
                SetStatus("اضغط في المسقط لتحديد مكان مروحة سحب الدخان (SEF)...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Smoke Extract 3D Network",
                    (app, doc) =>
                    {
                        var uidoc = app.ActiveUIDocument;
                        if (uidoc == null) return;
                        XYZ fanPt = uidoc.Selection.PickPoint("اختر مكان مروحة سحب الدخان (SEF Location)");
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                        var opts = new Hvac3DOptions { AutoInsertFsdAtFireWalls = doFsd, PlaceTakeOffAndVcd = true };
                        var rep = AutoHvacAndSmoke3DEngine.BuildSmokeExtract3DNetwork(doc, fanPt, checkedFloors, scan, opts);
                        TaskDialog.Show("MEP AUTO BIM — Smoke Extract 3D Complete", rep.ToSummaryString());
                        SetStatus($"✅ سحب الدخان 3D: {rep.TerminalsPlaced} SMG ({rep.TotalCfm:0} CFM) | {rep.FsdPlaced} FSD | ESP={rep.EstimatedEspPa:0} Pa.");
                    },
                    wrapInTransaction: true,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            return WrapScroll(sp);
        }

        private UIElement BuildAlarmDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("إنذار الحريق + إنارة الطوارئ + EXIT Signs + اتجاهات الهروب"));

            var chkDet = MakeCheck("توزيع كواشف الحريق (SD/HD/MD) و CO بانتظام S/2 + ربط ElectricalSystem", true);
            var chkMcp = MakeCheck("وضع MCP (1.40m) و Horn/Strobe (2.20m) بجوار أبواب المخارج والسلالم", true);
            var chkEm = MakeCheck("توزيع إنارة الطوارئ (Emergency Lighting) في الطرقات والسلالم وغرف الميكانيكا", true);
            var chkExit = MakeCheck("توزيع لافتات EXIT Sign فوق المخارج والتقاطعات + أسهم اتجاهات الهروب", true);
            sp.Children.Add(chkDet);
            sp.Children.Add(chkMcp);
            sp.Children.Add(chkEm);
            sp.Children.Add(chkExit);

            sp.Children.Add(MakeBtn("🔔 Auto Fire Alarm + Emergency Lighting + EXIT Signs", WpfColor.FromRgb(148, 62, 165), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ علّم دوراً واحداً على الأقل من تابة Arch أولاً."); return; }

                var opts = new FireAlarmAndLightingOptions
                {
                    GenerateDetectorsAndCo = chkDet.IsChecked == true,
                    PlaceMcpAndSirens = chkMcp.IsChecked == true,
                    GenerateEmergencyLighting = chkEm.IsChecked == true,
                    PlaceExitSignsAndDirections = chkExit.IsChecked == true,
                    CreateElectricalCircuits = true,
                    DrawCleanLoopLinesOnPlan = true
                };

                SetStatus("جاري توليد كواشف الإنذار وإنارة الطوارئ ولافتات EXIT واتجاهات الهروب...");
                RevitExternalEventDispatcher.Enqueue(
                    "Auto Fire Alarm, Emergency Lighting & EXIT Signs",
                    (app, doc) =>
                    {
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                        var rep = AutoFireAlarmAndLighting3DEngine.BuildAlarmLightingAndExitSystem(doc, checkedFloors, scan, opts);
                        TaskDialog.Show("MEP AUTO BIM — Alarm & Emergency Lighting Complete", rep.ToSummaryString());
                        SetStatus($"✅ الإنذار والطوارئ: {rep.SmokeDetectorsPlaced + rep.HeatOrMultiDetectorsPlaced} كاشف | {rep.EmergencyLightsPlaced} طوارئ | {rep.ExitSignsPlaced} EXIT.");
                    },
                    wrapInTransaction: true,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            return WrapScroll(sp);
        }

        private UIElement BuildLifeSafetyDesignContent()
        {
            var sp = new StackPanel { Margin = new Thickness(8) };
            sp.Children.Add(MakeTitle("مخطط السلامة المعمارية الشامل (SBC 201 / NFPA 101)"));

            var chkSpk = MakeCheck("المبنى محمي بالرشاشات (Sprinklered: TD≤91m, CP≤30m, DE≤15m)", true);
            var chkPerson = MakeCheck("وضع فاميلي الشخص الواقف في أبعد غرفة + رسم Travel Distance & Common Path", true);
            var chkZones = MakeCheck("توليد مناطق الخروج (Exit Enclosures) وواجهات الهروب (Escape Facades)", true);
            var chkWalls = MakeCheck("تلوين جدران الحريق (2-HR أحمر / 1-HR برتقالي) + جدول Occupant Load", true);
            sp.Children.Add(chkSpk);
            sp.Children.Add(chkPerson);
            sp.Children.Add(chkZones);
            sp.Children.Add(chkWalls);

            sp.Children.Add(MakeBtn("🏃 Generate Full Life Safety Plan (Zones + Facades + PathOfTravel)", WpfColor.FromRgb(40, 152, 95), () =>
            {
                if (!RevitLicenseGuard.EnsureAuthorized()) return;
                var checkedFloors = _floors.Where(f0 => f0.IsSelected).ToList();
                if (checkedFloors.Count == 0) { SetStatus("⚠️ علّم دوراً واحداً على الأقل من تابة Arch أولاً."); return; }

                var opts = new LifeSafetyOptions
                {
                    IsSprinklered = chkSpk.IsChecked == true,
                    PlaceStandingPerson = chkPerson.IsChecked == true,
                    GenerateExitZonesAndFacades = chkZones.IsChecked == true,
                    ApplyFireWallColors = chkWalls.IsChecked == true
                };

                SetStatus("جاري بناء مخطط السلامة المعمارية (الشخص الواقف + PathOfTravel + مناطق الخروج)...");
                RevitExternalEventDispatcher.Enqueue(
                    "Generate Full Life Safety Plan",
                    (app, doc) =>
                    {
                        var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                        var rep = AutoLifeSafetyEngine.GenerateFullLifeSafetyPlan(doc, checkedFloors, scan, opts);
                        TaskDialog.Show("MEP AUTO BIM — Life Safety Plan Complete", rep.ToSummaryString());
                        SetStatus($"✅ السلامة المعمارية: {rep.StandingPersonsPlaced} شخص واقف | {rep.PathsOfTravelCreated} PathOfTravel | {rep.ExitZonesHatched + rep.EscapeFacadesDrawn} منطقة/واجهة.");
                    },
                    wrapInTransaction: true,
                    onDone: null,
                    onError: ex => SetStatus("❌ " + ex.Message));
            }));
            return WrapScroll(sp);
        }

        private UIElement BuildAboutTab()
        {
            var sp = new StackPanel { Margin = new Thickness(10) };
            sp.Children.Add(MakeTitle("الإعدادات والترخيص وبيانات المطور"));

            sp.Children.Add(MakeBtn("⚙️ Family & Routing Preferences Setup", WpfColor.FromRgb(42, 120, 195), OpenMapperViaEvent));
            sp.Children.Add(MakeBtn("🔑 Activation & License (التفعيل والترخيص)", WpfColor.FromRgb(185, 115, 32), () => RevitLicenseGuard.EnsureAuthorized(forceOpenDialog: true)));
            sp.Children.Add(MakeBtn("☁️ Silent Auto-Update Status (حالة التحديث الصامت)", WpfColor.FromRgb(45, 118, 155), () => new RevitSilentUpdateStatusDialog().ShowDialog()));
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
            cStack.Children.Add(new TextBlock { Text = $"Phone / WhatsApp: {LicenseConfig.OwnerPhoneDisplay}\nEmail: {LicenseConfig.OwnerEmail}\nVersion: v{LicenseConfig.CurrentVersion}", FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 220, 232)) });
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
                        SetStatus("✅ تم حفظ ربط الفاميليز و Routing Preferences.");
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
                Height = 225,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 33, 42)),
                Foreground = WpfBrushes.White,
                RowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                AlternatingRowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)),
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.8
            };
            dg.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 54, IsReadOnly = true });
            dg.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
            dg.Columns.Add(new DataGridTextColumn { Header = "ACH", Binding = new System.Windows.Data.Binding("SuggestedAch") { StringFormat = "0.0" }, Width = 44, IsReadOnly = false });
            dg.Columns.Add(new DataGridTextColumn { Header = "CFM", Binding = new System.Windows.Data.Binding("CalculatedCfm") { StringFormat = "0" }, Width = 54, IsReadOnly = true });
            return dg;
        }

        public void SetStatus(string msg) => Dispatcher.Invoke(() => _lblStatus.Text = msg ?? "");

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
            Text = txt, FontSize = 11.6, FontWeight = FontWeights.Bold,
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
            FontSize = 11.0, Margin = new Thickness(0, 2, 0, 4)
        };
    }
}
