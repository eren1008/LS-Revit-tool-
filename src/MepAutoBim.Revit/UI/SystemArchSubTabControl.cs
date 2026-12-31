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
                Text = "علّم الدور أو الأدوار المطلوبة وسيقوم البرنامج تلقائياً (بدون زر) بفحص المعماري واستخراج الغرف والطرقات والسلالم:",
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

            var btnAll = MakeMiniBtn("الكل", () => SetAllFloorsChecked(true));
            var btnNone = MakeMiniBtn("إلغاء", () => SetAllFloorsChecked(false));
            var btnSpaces = MakeMiniBtn("توليد Spaces", () => _onAutoCreateSpaces?.Invoke());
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
                Text = "في انتظار سحب Floor Plans من مشروع Revit...",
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

            // جدول الغرف والطرقات المستخرجة تلقائياً
            _dgRooms = new DataGrid
            {
                ItemsSource = _rooms,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                IsReadOnly = true,
                Height = 200,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 33, 42)),
                Foreground = WpfBrushes.White,
                RowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                AlternatingRowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)),
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 10.8
            };
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Floor", Binding = new System.Windows.Data.Binding("LevelName"), Width = 62 });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Room", Binding = new System.Windows.Data.Binding("RoomName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Area", Binding = new System.Windows.Data.Binding("AreaM2") { StringFormat = "0.0" }, Width = 46 });
            _dgRooms.Columns.Add(new DataGridTextColumn { Header = "Type", Binding = new System.Windows.Data.Binding("Activity"), Width = 62 });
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
                _lblFloorsHeader.Text = $"Floor Plans ({count} طابق):";

                // ارتفاع متغير تلقائياً حسب عدد الطوابق
                double dynamicH = Math.Min(270.0, Math.Max(60.0, (count * 26.0) + 12.0));
                _floorsScroll.Height = dynamicH;

                if (count == 0)
                {
                    _floorsListStack.Children.Add(new TextBlock
                    {
                        Text = "افتح مشروع Revit يحتوي على Floor Plans ليتم سحبها تلقائياً.",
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
                _lblAutoScanStats.Text = "لم يتم تعليم أي دور.";
                return;
            }

            _lblAutoScanStats.Text =
                $"الأدوار المعلّمة: {scan.ScannedFloorsSummary}  |  روابط: {scan.LinksScannedCount}\n" +
                $"• غرف: {scan.Rooms.Count} ({scan.TotalAreaM2:0.0} m²)  |  طرقات: {scan.CorridorCount}  |  سلالم: {scan.Stairs.Count}\n" +
                $"• جدران مقفولة: {scan.Walls.Count} (حريق: {scan.FireRatedWallsCount})  |  أعمدة: {scan.Columns.Count}\n" +
                $"• مخارج: {scan.ExitDoorsCount}  |  مناطق خروج وواجهات هروب: {scan.ExitZones.Count}";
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
