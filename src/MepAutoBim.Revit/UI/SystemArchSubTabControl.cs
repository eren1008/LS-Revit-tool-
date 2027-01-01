using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MepAutoBim.Core.Models;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace MepAutoBim.Revit.UI
{
    /// <summary>
    /// تابة "Arch" المدمجة داخل كل نظام (Fire / HVAC / Alarm / Life Safety):
    /// • تسحب جميع Floor Plans من المخطط تلقائياً وتُكيّف ارتفاع القائمة ديناميكياً حسب عدد الطوابق (2 إلى 40+ دور)
    /// • بمجرد تعليم أي دور (CheckBox) يُفحص المعماري تلقائياً بدون أي زر ويُخرج الغرف والطرقات والسلالم ومناطق الخروج فوراً!
    /// </summary>
    public class SystemArchSubTabControl : UserControl
    {
        private readonly ObservableCollection<MepFloorPlanItem> _floors;
        private readonly ObservableCollection<MepRoomModel> _rooms;
        private readonly Action _onSelectionChangedAutoScan;
        private readonly Action _onAutoCreateSpaces;

        private readonly Border _floorsContainerBorder;
        private readonly ScrollViewer _floorsScroll;
        private readonly StackPanel _floorsListStack;
        private readonly TextBlock _lblFloorsHeader;
        private readonly TextBlock _lblAutoScanStats;
        private readonly DataGrid _dgRooms;
        private bool _suppressChecks;

        public SystemArchSubTabControl(
            string systemTitle,
            ObservableCollection<MepFloorPlanItem> sharedFloors,
            ObservableCollection<MepRoomModel> sharedRooms,
            Action onSelectionChangedAutoScan,
            Action onAutoCreateSpaces)
        {
            _floors = sharedFloors;
            _rooms = sharedRooms;
            _onSelectionChangedAutoScan = onSelectionChangedAutoScan;
            _onAutoCreateSpaces = onAutoCreateSpaces;

            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(8) };

            root.Children.Add(new TextBlock
            {
                Text = $"Arch — Floor Plans ({systemTitle})",
                FontSize = 12.2, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255)),
                Margin = new Thickness(0, 0, 0, 2)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Check one or more floors below to auto-scan architectural Rooms, Corridors, Stairs, Walls & Exits:",
                FontSize = 10.8, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(180, 200, 222)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            // شريط عنوان الأدوار + تحديد الكل / إلغاء
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            _lblFloorsHeader = new TextBlock
            {
                Text = "Floor Plans (0):",
                FontSize = 11.4, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                VerticalAlignment = VerticalAlignment.Center
            };

            var quickBtns = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(quickBtns, Dock.Right);

            var btnAll = MakeMiniBtn("All", () => SetAllFloorsChecked(true));
            var btnNone = MakeMiniBtn("None", () => SetAllFloorsChecked(false));
            var btnSpaces = MakeMiniBtn("Create Spaces", () => _onAutoCreateSpaces?.Invoke());
            quickBtns.Children.Add(btnAll);
            quickBtns.Children.Add(btnNone);
            quickBtns.Children.Add(btnSpaces);

            topBar.Children.Add(quickBtns);
            topBar.Children.Add(_lblFloorsHeader);
            root.Children.Add(topBar);

            // قائمة الأدوار ذات الحجم الديناميكي المتغير حسب عدد الطوابق
            _floorsListStack = new StackPanel { Margin = new Thickness(4) };
            _floorsScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _floorsListStack,
                Height = 80
            };
            _floorsContainerBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 34, 44)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(62, 78, 100)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 0, 8),
                Child = _floorsScroll
            };
            root.Children.Add(_floorsContainerBorder);

            // ملخص الفحص التلقائي الحيّ
            _lblAutoScanStats = new TextBlock
            {
                Text = "Waiting to load Floor Plans from Revit project...",
                FontSize = 11.2, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(130, 238, 180))
            };
            root.Children.Add(new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 36, 42)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(52, 115, 105)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 0, 8),
                Child = _lblAutoScanStats
            });

            // جدول الغرف والطرقات المستخرجة تلقائياً (بتنسيق Dark Mode واضح بدون نص أبيض على خلفية بيضاء)
            _dgRooms = new DataGrid
            {
                ItemsSource = _rooms,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                IsReadOnly = true,
                Height = 200,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 11.0
            };
            WpfDarkThemeHelper.ApplyDarkDataGridTheme(_dgRooms);
            var txtStyle = WpfDarkThemeHelper.CreateDarkTextElementStyle();
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 64, ElementStyle = txtStyle });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = txtStyle });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Area m²", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 52, ElementStyle = txtStyle });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Type", Binding = new System.Windows.Data.Binding("Activity"), Width = 64, ElementStyle = txtStyle });
            root.Children.Add(_dgRooms);

            scroll.Content = root;
            Content = scroll;

            RebuildFloorCheckboxes();
        }

        /// <summary>
        /// يعيد بناء قائمة الأدوار ويضبط ارتفاعها ديناميكياً وفق عدد الطوابق (مثلاً دورين = 64px، 10 أدوار = 260px مع تمرير سلس)
        /// </summary>
        public void RebuildFloorCheckboxes()
        {
            _suppressChecks = true;
            try
            {
                _floorsListStack.Children.Clear();
                int count = _floors.Count;
                _lblFloorsHeader.Text = $"Floor Plans ({count} Level(s)):";

                // ارتفاع متغير تلقائياً حسب عدد الطوابق
                double dynamicH = Math.Min(270.0, Math.Max(60.0, (count * 26.0) + 12.0));
                _floorsScroll.Height = dynamicH;

                if (count == 0)
                {
                    _floorsListStack.Children.Add(new TextBlock
                    {
                        Text = "Open a Revit project containing Floor Plans to load them automatically.",
                        FontSize = 11, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(180, 190, 205)),
                        Margin = new Thickness(4)
                    });
                    return;
                }

                foreach (var fp in _floors)
                {
                    var captured = fp;
                    var row = new DockPanel { Margin = new Thickness(2, 2, 2, 2) };

                    var badge = new TextBlock
                    {
                        Text = captured.MiniBadge,
                        FontSize = 10.2,
                        Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 220, 255)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 2, 0)
                    };
                    DockPanel.SetDock(badge, Dock.Right);

                    var chk = new CheckBox
                    {
                        Content = captured.DisplayLabel,
                        IsChecked = captured.IsSelected,
                        Foreground = captured.IsActivePlan
                            ? new WpfSolidColorBrush(WpfColor.FromRgb(130, 245, 175))
                            : WpfBrushes.White,
                        FontSize = 11.2,
                        FontWeight = captured.IsActivePlan ? FontWeights.Bold : FontWeights.Normal,
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    chk.Checked += (s, e) =>
                    {
                        if (_suppressChecks) return;
                        captured.IsSelected = true;
                        _onSelectionChangedAutoScan?.Invoke();
                    };
                    chk.Unchecked += (s, e) =>
                    {
                        if (_suppressChecks) return;
                        captured.IsSelected = false;
                        _onSelectionChangedAutoScan?.Invoke();
                    };

                    row.Children.Add(badge);
                    row.Children.Add(chk);
                    _floorsListStack.Children.Add(row);
                }
            }
            finally
            {
                _suppressChecks = false;
            }
        }

        public void UpdateScanStats(ArchScanResult scan)
        {
            if (scan == null)
            {
                _lblAutoScanStats.Text = "No floors selected.";
                return;
            }

            _lblAutoScanStats.Text =
                $"Selected Floors: {scan.ScannedFloorsSummary}  |  Links: {scan.LinksScannedCount}\n" +
                $"• Rooms: {scan.Rooms.Count} ({scan.TotalAreaM2:0.0} m²)  |  Corridors: {scan.CorridorCount}  |  Stairs: {scan.Stairs.Count}\n" +
                $"• Walls: {scan.Walls.Count} (Fire-Rated: {scan.FireRatedWallsCount})  |  Columns: {scan.Columns.Count}\n" +
                $"• Exits: {scan.ExitDoorsCount}  |  Exit Zones & Escape Facades: {scan.ExitZones.Count}";
        }

        private void SetAllFloorsChecked(bool isChecked)
        {
            foreach (var f in _floors) f.IsSelected = isChecked;
            RebuildFloorCheckboxes();
            _onSelectionChangedAutoScan?.Invoke();
        }

        private static Button MakeMiniBtn(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text, Height = 21, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(4, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(50, 62, 78)),
                Foreground = WpfBrushes.White, FontSize = 10.2, BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => onClick?.Invoke();
            return b;
        }
    }
}
