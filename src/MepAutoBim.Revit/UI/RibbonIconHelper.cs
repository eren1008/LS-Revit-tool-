using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace MepAutoBim.Revit.UI
{
    /// <summary>
    /// Loads embedded 32x32 (LargeImage) and 16x16 (Image) PNG icons directly from the compiled assembly
    /// using native WPF BitmapImage (100% compatible with .NET 4.8, .NET 8, and .NET 10 across Revit 2020-2027).
    /// </summary>
    public static class RibbonIconHelper
    {
        private static readonly Dictionary<string, ImageSource> Cache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static void ApplyButtonIcons(PushButtonData btnData, string iconBaseName)
        {
            if (btnData == null || string.IsNullOrWhiteSpace(iconBaseName)) return;
            try
            {
                ImageSource largeImg = LoadIcon(iconBaseName, 32);
                ImageSource smallImg = LoadIcon(iconBaseName, 16);
                if (largeImg != null) btnData.LargeImage = largeImg;
                if (smallImg != null) btnData.Image = smallImg;
            }
            catch { }
        }

        public static ImageSource LoadIcon32(string iconBaseName) => LoadIcon(iconBaseName, 32);

        public static ImageSource LoadIcon16(string iconBaseName) => LoadIcon(iconBaseName, 16);

        private static ImageSource LoadIcon(string iconBaseName, int pixelSize)
        {
            if (string.IsNullOrWhiteSpace(iconBaseName)) return null;
            string fileName = $"{iconBaseName}_{pixelSize}.png";
            if (Cache.TryGetValue(fileName, out ImageSource cached))
                return cached;

            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string[] allRes = asm.GetManifestResourceNames();
                string suffix = "." + fileName;
                string matchedRes = allRes.FirstOrDefault(r => r.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(matchedRes)) return null;

                using (Stream stream = asm.GetManifestResourceStream(matchedRes))
                {
                    if (stream == null) return null;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = stream;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    if (bmp.CanFreeze) bmp.Freeze();
                    Cache[fileName] = bmp;
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
