using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ClaudeGuardStudio
{
    public static class Icons
    {
        public const string Shield     = "M12 2L4 5v6c0 5.55 3.84 10.74 8 12 4.16-1.26 8-6.45 8-12V5l-8-3z";
        public const string Dashboard  = "M3 3h8v8H3V3zm10 0h8v5h-8V3zM3 13h8v8H3v-8zm10-3h8v11h-8V10z";
        public const string Audit      = "M9 11l3 3L22 4M21 12v7a2 2 0 01-2 2H5a2 2 0 01-2-2V5a2 2 0 012-2h11";
        public const string Globe      = "M12 2a10 10 0 100 20 10 10 0 000-20zm0 0c2.5 2.7 4 6.2 4 10s-1.5 7.3-4 10m0-20C9.5 4.7 8 8.2 8 12s1.5 7.3 4 10M2 12h20";
        public const string Users      = "M17 21v-2a4 4 0 00-4-4H5a4 4 0 00-4 4v2m8-10a4 4 0 100-8 4 4 0 000 8zm14 10v-2a4 4 0 00-3-3.87m-4-12a4 4 0 010 7.75";
        public const string Terminal   = "M4 17l6-6-6-6m8 14h8";
        public const string Refresh    = "M23 4v6h-6M1 20v-6h6M3.51 9a9 9 0 0114.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0020.49 15";
        public const string Rocket     = "M4.5 16.5c-1.5 1.26-2 5-2 5s3.74-.5 5-2c.71-.84.7-2.13-.09-2.91a2.18 2.18 0 00-2.91-.09zM12 15l-3-3a22 22 0 012-3.95A12.88 12.88 0 0122 2c0 2.72-.78 7.5-6 11a22.35 22.35 0 01-4 2z";
        public const string XIcon      = "M18 6L6 18M6 6l12 12";
        public const string Link       = "M10 13a5 5 0 007.54.54l3-3a5 5 0 00-7.07-7.07l-1.72 1.71M14 11a5 5 0 00-7.54-.54l-3 3a5 5 0 007.07 7.07l1.71-1.71";

        private static readonly ConcurrentDictionary<string, Geometry> GeoCache = new ConcurrentDictionary<string, Geometry>();

        public static UIElement Make(string pathData, double size, Brush stroke, bool filled = false)
        {
            Geometry geo = GeoCache.GetOrAdd(pathData, d =>
            {
                var g = Geometry.Parse(d);
                if (g.CanFreeze) g.Freeze();
                return g;
            });

            return new System.Windows.Shapes.Path
            {
                Data = geo,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Stroke = filled ? null : stroke,
                Fill = filled ? stroke : null,
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true
            };
        }
    }
}
