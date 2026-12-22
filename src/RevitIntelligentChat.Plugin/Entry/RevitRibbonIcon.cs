using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// The ribbon button icon: a speech bubble with a spark. It is drawn at the screen scale, so it stays sharp at 125% and 150%.
    /// The blue bubble with a white spark is readable on both the light and the dark Revit ribbon.
    /// </summary>
    internal static class RevitRibbonIcon
    {
        private const string Bubble = "M8,4 H24 A5,5 0 0 1 29,9 V18 A5,5 0 0 1 24,23 H15 L8.5,29 V23 H8 A5,5 0 0 1 3,18 V9 A5,5 0 0 1 8,4 Z";
        private const string Spark = "M16,6.5 L17.9,11.6 L23,13.5 L17.9,15.4 L16,20.5 L14.1,15.4 L9,13.5 L14.1,11.6 Z";

        /// <param name="size">Side in device-independent pixels: Revit uses 32 for the large image and 16 for the small one.</param>
        public static ImageSource Create(int size)
        {
            var visual = new DrawingVisual();
            var scale = VisualTreeHelper.GetDpi(visual).DpiScaleX;
            using (var drawing = visual.RenderOpen())
            {
                drawing.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                drawing.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x2F, 0x74, 0xF0)), null, Geometry.Parse(Bubble));
                drawing.DrawGeometry(Brushes.White, null, Geometry.Parse(Spark));
                drawing.Pop();
            }
            var pixels = (int)Math.Round(size * scale);
            var bitmap = new RenderTargetBitmap(pixels, pixels, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
