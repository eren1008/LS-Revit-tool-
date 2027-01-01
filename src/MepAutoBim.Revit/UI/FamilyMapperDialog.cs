using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using MepAutoBim.Revit.Mapping;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfGrid = System.Windows.Controls.Grid;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace MepAutoBim.Revit.UI
{
    public class FamilyMapperDialog : Window
    {
        private readonly Document _doc;
        private readonly FamilyMappingProfile _profile;

        private readonly WpfComboBox _cmbFirePipeType, _cmbFireSysType, _cmbDuctType, _cmbHvacSysType, _cmbHvacRetSysType, _cmbSmokeSysType;
        private readonly TextBlock _lblPipeRoutingStatus, _lblDuctRoutingStatus;

        private readonly WpfComboBox _cmbSpkPend, _cmbSpkUp, _cmbFhc, _cmbZcv, _cmbTdv, _cmbPrv, _cmbBreeching;
        private readonly WpfComboBox _cmbDiffuser, _cmbLinearSlot, _cmbRetGrille, _cmbLowRetGrille, _cmbDuctedSplit, _cmbSmokeGrille, _cmbVcd, _cmbFsd, _cmbSefFan;
        private readonly WpfComboBox _cmbSmokeDet, _cmbHeatDet, _cmbCoSensor, _cmbMcp, _cmbSiren, _cmbEmLight, _cmbExitSign, _cmbEscapeArrow;
        private readonly WpfComboBox _cmbPerson, _cmbExitRegion;

        public FamilyMapperDialog(Document doc)
        {
            _doc = doc;
            _profile = FamilyMappingProfile.LoadOrDefault();

            Title = "MEP AUTO BIM — Family & Routing Preferences Setup";
            Width = 700;
            Height = 740;
            MinWidth = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var footer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 76, 92)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(footer, Dock.Bottom);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnLoadBuiltIn = new Button
            {
                Content = "📦 Load Standard Families (توليد وتحميل المكتبة)",
                Width = 280, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 118, 195)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            btnLoadBuiltIn.Click += OnLoadBuiltInFamiliesClick;

            var btnSave = new Button
            {
                Content = "Save Family Mapping (حفظ الإعدادات)",
                Width = 235, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 155, 100)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnSave.Click += OnSaveClick;

            var btnCancel = new Button
            {
                Content = "Close",
                Width = 90, Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnLoadBuiltIn);
            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnCancel);
            footer.Child = btnRow;
            dock.Children.Add(footer);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            root.Children.Add(new TextBlock
            {
                Text = "Family & Routing Preferences Mapper (فاميليز الريفت الأصلية وكيعانها)",
                FontSize = 15.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            // 1. Routing Preferences
            var gRoute = MakeGrid();
            int r = 0;
            _cmbFirePipeType = MakeCombo(RevitFamilyCatalogHelper.GetPipeTypeNames(doc), _profile.FirePipeTypeName, "fire", "steel", "sched");
            _cmbFireSysType = MakeCombo(RevitFamilyCatalogHelper.GetPipingSystemNames(doc), _profile.FirePipingSystemName, "fire", "wet", "sprinkler");
            _lblPipeRoutingStatus = MakeStatusText();
            _cmbFirePipeType.SelectionChanged += (s, e) => RefreshRoutingStatus();

            _cmbDuctType = MakeCombo(RevitFamilyCatalogHelper.GetDuctTypeNames(doc), _profile.HvacDuctTypeName, "rect", "miter", "radius", "taps");
            _cmbHvacSysType = MakeCombo(RevitFamilyCatalogHelper.GetMechanicalSystemNames(doc), _profile.HvacSupplySystemName, "supply", "fresh");
            _cmbHvacRetSysType = MakeCombo(RevitFamilyCatalogHelper.GetMechanicalSystemNames(doc), _profile.HvacReturnSystemName, "return");
            _cmbSmokeSysType = MakeCombo(RevitFamilyCatalogHelper.GetMechanicalSystemNames(doc), _profile.SmokeExtractSystemName, "smoke", "exhaust");
            _lblDuctRoutingStatus = MakeStatusText();
            _cmbDuctType.SelectionChanged += (s, e) => RefreshRoutingStatus();

            AddRow(gRoute, r++, "Fire Pipe Type (نوع مواسير الحريق):", _cmbFirePipeType);
            AddRow(gRoute, r++, "Fire Piping System:", _cmbFireSysType);
            AddRow(gRoute, r++, "Pipe Routing Preflight:", _lblPipeRoutingStatus);
            AddRow(gRoute, r++, "HVAC/Smoke Duct Type (نوع الصاج):", _cmbDuctType);
            AddRow(gRoute, r++, "Supply/Fresh System Type:", _cmbHvacSysType);
            AddRow(gRoute, r++, "Return Air System Type:", _cmbHvacRetSysType);
            AddRow(gRoute, r++, "Smoke Extract System Type:", _cmbSmokeSysType);
            AddRow(gRoute, r++, "Duct Routing Preflight:", _lblDuctRoutingStatus);
            root.Children.Add(WrapCard("1. Pipe & Duct Types + Routing Preferences Check", gRoute));

            // 2. Fire Fighting Complete Network (Sprinklers + FHC + ZCV + TDV + PRV + Breeching)
            var spkList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_Sprinklers);
            var fireEqList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_PlumbingFixtures)
                .FindAll(n0 => !BuiltInStandardFamilyEngine.IsForbiddenFamilyForKind(StandardMepFamilyKind.BreechingInlet, n0));
            var pipeAccList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_PipeAccessory);
            var gFire = MakeGrid();
            r = 0;
            _cmbSpkPend = MakeFamilyCombo(spkList, _profile.SprinklerPendentFamily, "pend", "pendant");
            _cmbSpkUp = MakeFamilyCombo(spkList, _profile.SprinklerUprightFamily, "up", "upright");
            _cmbFhc = MakeFamilyCombo(fireEqList, _profile.FireHoseCabinetFamily, "fhc", "hose", "cabinet", "fire");
            _cmbZcv = MakeFamilyCombo(pipeAccList, _profile.ZoneControlValveFamily, "zcv", "zone", "control", "gate", "valve");
            _cmbTdv = MakeFamilyCombo(pipeAccList, _profile.TestDrainValveFamily, "tdv", "test", "drain");
            _cmbPrv = MakeFamilyCombo(pipeAccList, _profile.PressureReducingValveFamily, "prv", "reducing", "pressure");
            _cmbBreeching = MakeFamilyCombo(fireEqList, _profile.BreechingInletFamily, "breech", "siamese", "fdc", "fire dept");
            AddRow(gFire, r++, "Pendent Sprinkler (رشاش معلق):", _cmbSpkPend);
            AddRow(gFire, r++, "Upright Sprinkler (رشاش علوي):", _cmbSpkUp);
            AddRow(gFire, r++, "Fire Hose Cabinet (صندوق حريق FHC):", _cmbFhc);
            AddRow(gFire, r++, "Zone Control Valve (ZCV):", _cmbZcv);
            AddRow(gFire, r++, "Test & Drain Valve (TDV):", _cmbTdv);
            AddRow(gFire, r++, "Pressure Reducing Valve (PRV):", _cmbPrv);
            AddRow(gFire, r++, "Breeching Inlet / Siamese (وصلة الدفاع المدني):", _cmbBreeching);
            root.Children.Add(WrapCard("2. Fire Fighting 3D Families (الشبكة الكاملة + الصناديق والملحقات)", gFire));

            // 3. HVAC & Smoke Extract
            var termList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_DuctTerminal);
            var ductAccList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_DuctAccessory);
            var fanList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_MechanicalEquipment);
            var gHvac = MakeGrid();
            r = 0;
            _cmbDiffuser = MakeFamilyCombo(termList, _profile.SupplyDiffuserFamily, "supply", "diffuser");
            _cmbLinearSlot = MakeFamilyCombo(termList, _profile.LinearSlotDiffuserFamily, "slot", "linear");
            _cmbRetGrille = MakeFamilyCombo(termList, _profile.ReturnGrilleFamily, "return diffuser", "return grille", "return");
            _cmbLowRetGrille = MakeFamilyCombo(termList, _profile.LowReturnGrilleFamily, "sidewall return", "low return", "return grille");
            _cmbDuctedSplit = MakeFamilyCombo(fanList, _profile.DuctedSplitUnitFamily, "fcu", "fan coil", "ducted split", "concealed");
            _cmbSmokeGrille = MakeFamilyCombo(termList, _profile.SmokeGrilleFamily, "exhaust", "smoke");
            _cmbVcd = MakeFamilyCombo(ductAccList, _profile.VolumeDamperVcdFamily, "vcd", "volume", "balancing", "damper");
            _cmbFsd = MakeFamilyCombo(ductAccList, _profile.FireSmokeDamperFsdFamily, "fsd", "fire", "smoke");
            _cmbSefFan = MakeFamilyCombo(fanList, _profile.SmokeFanSefFamily, "sef", "smoke fan", "exhaust fan", "extract fan");
            AddRow(gHvac, r++, "Supply Diffuser 60×60 (ديفيوزر مربع):", _cmbDiffuser);
            AddRow(gHvac, r++, "Linear Slot + Plenum (سلوت ديفيوزر + بلينام):", _cmbLinearSlot);
            AddRow(gHvac, r++, "Ceiling Return Grille (جريلة سيلينج ريتيرن):", _cmbRetGrille);
            AddRow(gHvac, r++, "Low-Level Return Grille (جريلة لو ريتيرن):", _cmbLowRetGrille);
            AddRow(gHvac, r++, "Ducted Split Unit (ماكينة اسبليت دكتد):", _cmbDuctedSplit);
            AddRow(gHvac, r++, "Smoke / Exhaust Grille (جريلة سحب الدخان):", _cmbSmokeGrille);
            AddRow(gHvac, r++, "Volume Control Damper (VCD):", _cmbVcd);
            AddRow(gHvac, r++, "Fire/Smoke Damper (FSD للجدران):", _cmbFsd);
            AddRow(gHvac, r++, "Smoke Extract Fan (مروحة SEF):", _cmbSefFan);
            root.Children.Add(WrapCard("3. HVAC & Smoke Extract 3D Families", gHvac));

            // 4. Fire Alarm, CO, Emergency Lighting, Exit Signs & Escape Directions
            var faList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_SecurityDevices, BuiltInCategory.OST_ElectricalFixtures);
            var lightList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_GenericModel);
            var gFa = MakeGrid();
            r = 0;
            _cmbSmokeDet = MakeFamilyCombo(faList, _profile.SmokeDetectorFamily, "smoke", "sd", "detector");
            _cmbHeatDet = MakeFamilyCombo(faList, _profile.HeatDetectorFamily, "heat", "hd");
            _cmbCoSensor = MakeFamilyCombo(faList, _profile.CoSensorFamily, "co", "gas", "carbon");
            _cmbMcp = MakeFamilyCombo(faList, _profile.ManualCallPointFamily, "mcp", "pull", "manual", "break");
            _cmbSiren = MakeFamilyCombo(faList, _profile.HornStrobeSirenFamily, "horn", "strobe", "siren", "bell");
            _cmbEmLight = MakeFamilyCombo(lightList, _profile.EmergencyLightFamily, "emerg", "bulkhead", "emergency");
            _cmbExitSign = MakeFamilyCombo(lightList, _profile.ExitSignFamily, "exit", "sign", "egress");
            _cmbEscapeArrow = MakeFamilyCombo(lightList, _profile.EscapeDirectionSignFamily, "escape", "direction", "arrow");
            AddRow(gFa, r++, "Smoke Detector (SD):", _cmbSmokeDet);
            AddRow(gFa, r++, "Heat Detector (HD):", _cmbHeatDet);
            AddRow(gFa, r++, "CO Gas Sensor (حساس CO):", _cmbCoSensor);
            AddRow(gFa, r++, "Manual Call Point (MCP):", _cmbMcp);
            AddRow(gFa, r++, "Horn / Strobe Siren (سرينة):", _cmbSiren);
            AddRow(gFa, r++, "Emergency Lighting (إنارة الطوارئ):", _cmbEmLight);
            AddRow(gFa, r++, "EXIT Sign (لافتة مخرج الطوارئ):", _cmbExitSign);
            AddRow(gFa, r++, "Escape Direction Sign (اتجاه الهروب):", _cmbEscapeArrow);
            root.Children.Add(WrapCard("4. Fire Alarm, CO, Emergency Lighting & EXIT Signs", gFa));

            // 5. Life Safety (Standing Person + Exit Zones / Escape Facades)
            var personList = RevitFamilyCatalogHelper.GetFamilySymbolNames(doc, BuiltInCategory.OST_Entourage, BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_DetailComponents);
            var regionList = RevitFamilyCatalogHelper.GetFilledRegionTypeNames(doc);
            var gLs = MakeGrid();
            r = 0;
            _cmbPerson = MakeFamilyCombo(personList, _profile.StandingPersonFamily, "person", "man", "rpc", "human", "entourage");
            _cmbExitRegion = MakeCombo(regionList, _profile.ExitZoneFilledRegionType, "solid", "green", "exit", "diag");
            AddRow(gLs, r++, "Standing Person (شخص مخطط السلامة):", _cmbPerson);
            AddRow(gLs, r++, "Exit Zones / Facades Hatch (تهشير مناطق الخروج):", _cmbExitRegion);
            root.Children.Add(WrapCard("5. Life Safety (الشخص الواقف + مناطق الخروج وواجهات الهروب)", gLs));

            scroll.Content = root;
            dock.Children.Add(scroll);
            Content = dock;

            RefreshRoutingStatus();
        }

        private void RefreshRoutingStatus()
        {
            var pCheck = RevitFamilyCatalogHelper.CheckPipeRoutingPreferences(_doc, _cmbFirePipeType.SelectedItem as string);
            _lblPipeRoutingStatus.Text = pCheck.SummaryText;
            _lblPipeRoutingStatus.Foreground = new WpfSolidColorBrush(pCheck.IsComplete
                ? WpfColor.FromRgb(120, 240, 165) : WpfColor.FromRgb(255, 195, 95));

            var dCheck = RevitFamilyCatalogHelper.CheckDuctRoutingPreferences(_doc, _cmbDuctType.SelectedItem as string);
            _lblDuctRoutingStatus.Text = dCheck.SummaryText;
            _lblDuctRoutingStatus.Foreground = new WpfSolidColorBrush(dCheck.IsComplete
                ? WpfColor.FromRgb(120, 240, 165) : WpfColor.FromRgb(255, 195, 95));
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            _profile.FirePipeTypeName = SelectedStr(_cmbFirePipeType);
            _profile.FirePipingSystemName = SelectedStr(_cmbFireSysType);
            _profile.HvacDuctTypeName = SelectedStr(_cmbDuctType);
            _profile.HvacSupplySystemName = SelectedStr(_cmbHvacSysType);
            _profile.HvacReturnSystemName = SelectedStr(_cmbHvacRetSysType);
            _profile.SmokeExtractSystemName = SelectedStr(_cmbSmokeSysType);

            _profile.SprinklerPendentFamily = SelectedStr(_cmbSpkPend);
            _profile.SprinklerUprightFamily = SelectedStr(_cmbSpkUp);
            _profile.FireHoseCabinetFamily = SelectedStr(_cmbFhc);
            _profile.ZoneControlValveFamily = SelectedStr(_cmbZcv);
            _profile.TestDrainValveFamily = SelectedStr(_cmbTdv);
            _profile.PressureReducingValveFamily = SelectedStr(_cmbPrv);
            _profile.BreechingInletFamily = SelectedStr(_cmbBreeching);

            _profile.SupplyDiffuserFamily = SelectedStr(_cmbDiffuser);
            _profile.LinearSlotDiffuserFamily = SelectedStr(_cmbLinearSlot);
            _profile.ReturnGrilleFamily = SelectedStr(_cmbRetGrille);
            _profile.LowReturnGrilleFamily = SelectedStr(_cmbLowRetGrille);
            _profile.DuctedSplitUnitFamily = SelectedStr(_cmbDuctedSplit);
            _profile.SmokeGrilleFamily = SelectedStr(_cmbSmokeGrille);
            _profile.VolumeDamperVcdFamily = SelectedStr(_cmbVcd);
            _profile.FireSmokeDamperFsdFamily = SelectedStr(_cmbFsd);
            _profile.SmokeFanSefFamily = SelectedStr(_cmbSefFan);

            _profile.SmokeDetectorFamily = SelectedStr(_cmbSmokeDet);
            _profile.HeatDetectorFamily = SelectedStr(_cmbHeatDet);
            _profile.CoSensorFamily = SelectedStr(_cmbCoSensor);
            _profile.ManualCallPointFamily = SelectedStr(_cmbMcp);
            _profile.HornStrobeSirenFamily = SelectedStr(_cmbSiren);
            _profile.EmergencyLightFamily = SelectedStr(_cmbEmLight);
            _profile.ExitSignFamily = SelectedStr(_cmbExitSign);
            _profile.EscapeDirectionSignFamily = SelectedStr(_cmbEscapeArrow);

            _profile.StandingPersonFamily = SelectedStr(_cmbPerson);
            _profile.ExitZoneFilledRegionType = SelectedStr(_cmbExitRegion);

            _profile.Save();
            DialogResult = true;
            Close();
        }

        private static string SelectedStr(WpfComboBox cb) => cb.SelectedItem as string ?? "";

        private static WpfGrid MakeGrid()
        {
            var g = new WpfGrid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private static void AddRow(WpfGrid g, int r, string lbl, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.6, Foreground = WpfBrushes.White };
            WpfGrid.SetRow(tb, r); WpfGrid.SetColumn(tb, 0);
            WpfGrid.SetRow(ctrl, r); WpfGrid.SetColumn(ctrl, 1);
            g.Children.Add(tb); g.Children.Add(ctrl);
        }

        private static WpfComboBox MakeCombo(List<string> items, string saved, params string[] keywords)
        {
            return MakeComboCore(items, saved, includeBuiltInStandard: false, keywords);
        }

        private static WpfComboBox MakeFamilyCombo(List<string> items, string saved, params string[] keywords)
        {
            return MakeComboCore(items, saved, includeBuiltInStandard: true, keywords);
        }

        private static WpfComboBox MakeComboCore(List<string> items, string saved, bool includeBuiltInStandard, params string[] keywords)
        {
            var cb = new WpfComboBox { Height = 25 };
            WpfDarkThemeHelper.ApplyReadableComboBoxStyle(cb);

            var all = new List<string>();
            if (includeBuiltInStandard)
                all.Add(BuiltInStandardFamilyEngine.BuiltInOptionLabel);
            if (items != null)
            {
                foreach (string it in items)
                {
                    if (!all.Contains(it)) all.Add(it);
                }
            }
            if (all.Count == 0)
            {
                cb.Items.Add("(غير متوفر في المشروع)");
                cb.SelectedIndex = 0;
                return cb;
            }
            foreach (string it in all) cb.Items.Add(it);
            cb.SelectedItem = RevitFamilyCatalogHelper.PickBestMatch(all, saved, keywords);
            return cb;
        }

        private void OnLoadBuiltInFamiliesClick(object sender, RoutedEventArgs e)
        {
            try
            {
                int built = BuiltInStandardFamilyEngine.PrebuildStandardRfaLibrary(_doc.Application);
                int loaded = 0;
                using (var tx = new Transaction(_doc, "MEP AUTO BIM — Load Built-in Standard Families"))
                {
                    tx.Start();
                    loaded = BuiltInStandardFamilyEngine.LoadAllBuiltInFamiliesIntoDocument(_doc);
                    tx.Commit();
                }

                string msg = loaded > 0
                    ? $"✅ تم توليد وتحميل {loaded} فاميلي قياسية (.rfa) داخل مشروعك بنجاح! (الكاش: {built})"
                    : "ℹ️ لا توجد قوالب .rft مثبّتة على هذا الجهاز — سيستخدم البرنامج تلقائياً المجسمات القياسية 3D + الرموز الهندسية 2D المدمجة (Built-in Standard) بدون الحاجة لأي فاميلي خارجية.";
                MessageBox.Show(msg, "MEP AUTO BIM — Standard Families", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("❌ " + ex.Message, "Standard Families", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static TextBlock MakeStatusText() => new TextBlock
        {
            FontSize = 11.0, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };

        private static Border WrapCard(string header, UIElement content)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = header, FontSize = 12.2, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            sp.Children.Add(content);
            return new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(60, 72, 90)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 0, 0, 8),
                Child = sp
            };
        }
    }
}
