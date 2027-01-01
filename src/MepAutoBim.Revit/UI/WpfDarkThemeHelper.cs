using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace MepAutoBim.Revit.UI
{
    /// <summary>
    /// طبقة تنسيق Dark Mode عالية التباين تمنع تماماً ظهور نص أبيض على خلفية بيضاء في DataGrid و ComboBox
    /// </summary>
    public static class WpfDarkThemeHelper
    {
        public static void ApplyDarkDataGridTheme(DataGrid dg)
        {
            if (dg == null) return;

            var bgDark = new WpfSolidColorBrush(WpfColor.FromRgb(24, 29, 38));
            var rowBg1 = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46));
            var rowBg2 = new WpfSolidColorBrush(WpfColor.FromRgb(37, 45, 58));
            var hdrBg = new WpfSolidColorBrush(WpfColor.FromRgb(18, 24, 34));
            var hdrFg = new WpfSolidColorBrush(WpfColor.FromRgb(125, 211, 252));
            var borderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(64, 78, 98));
            var cellSelBg = new WpfSolidColorBrush(WpfColor.FromRgb(30, 96, 168));

            dg.Background = bgDark;
            dg.Foreground = WpfBrushes.White;
            dg.RowBackground = rowBg1;
            dg.AlternatingRowBackground = rowBg2;
            dg.BorderBrush = borderBrush;
            dg.BorderThickness = new Thickness(1);
            dg.HorizontalGridLinesBrush = borderBrush;
            dg.VerticalGridLinesBrush = borderBrush;
            dg.RowHeaderWidth = 0;

            // 1. Column Header Style (داكن مع خط أزرق سماوي واضح — يمنع الهيدر الأبيض تماماً)
            var hdrStyle = new Style(typeof(DataGridColumnHeader));
            hdrStyle.Setters.Add(new Setter(Control.BackgroundProperty, hdrBg));
            hdrStyle.Setters.Add(new Setter(Control.ForegroundProperty, hdrFg));
            hdrStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
            hdrStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.2));
            hdrStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 5, 6, 5)));
            hdrStyle.Setters.Add(new Setter(Control.BorderBrushProperty, borderBrush));
            hdrStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            hdrStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            dg.ColumnHeaderStyle = hdrStyle;

            // 2. Row Style
            var rowStyle = new Style(typeof(DataGridRow));
            rowStyle.Setters.Add(new Setter(Control.ForegroundProperty, WpfBrushes.White));
            rowStyle.Setters.Add(new Setter(Control.BackgroundProperty, rowBg1));
            dg.RowStyle = rowStyle;

            // 3. Cell Style (خلفية داكنة ونص أبيض ناصع سواء في الوضع العادي أو المحدد)
            var cellStyle = new Style(typeof(DataGridCell));
            cellStyle.Setters.Add(new Setter(Control.BackgroundProperty, WpfBrushes.Transparent));
            cellStyle.Setters.Add(new Setter(Control.ForegroundProperty, WpfBrushes.White));
            cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 3, 4, 3)));

            var selTrig = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
            selTrig.Setters.Add(new Setter(Control.BackgroundProperty, cellSelBg));
            selTrig.Setters.Add(new Setter(Control.ForegroundProperty, WpfBrushes.White));
            cellStyle.Triggers.Add(selTrig);
            dg.CellStyle = cellStyle;
        }

        public static Style CreateDarkEditingTextBoxStyle()
        {
            var st = new Style(typeof(WpfTextBox));
            st.Setters.Add(new Setter(Control.BackgroundProperty, new WpfSolidColorBrush(WpfColor.FromRgb(18, 28, 42))));
            st.Setters.Add(new Setter(Control.ForegroundProperty, new WpfSolidColorBrush(WpfColor.FromRgb(120, 245, 180))));
            st.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, WpfBrushes.White));
            st.Setters.Add(new Setter(Control.BorderBrushProperty, new WpfSolidColorBrush(WpfColor.FromRgb(56, 189, 248))));
            st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(3, 1, 3, 1)));
            return st;
        }

        public static Style CreateDarkTextElementStyle()
        {
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.ForegroundProperty, WpfBrushes.White));
            st.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            st.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(4, 2, 4, 2)));
            return st;
        }

        public static void ApplyReadableComboBoxStyle(WpfComboBox cb)
        {
            if (cb == null) return;
            cb.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(15, 23, 42));
            cb.Background = new WpfSolidColorBrush(WpfColor.FromRgb(241, 245, 249));
            cb.FontSize = 11.4;
        }
    }
}
