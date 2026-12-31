// Hand-drawn 20x20 line icons (1.5px round-cap strokes) rendered with WPF geometry.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SelectionHelper
{
    internal static class Icons
    {
        private static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, bool> Filled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        static Icons()
        {
            // Toolbar actions.
            Paths["translate"] = "M 10 2.5 A 7.5 7.5 0 1 0 10 17.5 A 7.5 7.5 0 1 0 10 2.5 Z M 2.5 10 H 17.5 M 10 2.5 C 7 5 7 15 10 17.5 C 13 15 13 5 10 2.5 Z";
            Paths["explain"] = "M 10 2.5 C 6.9 2.5 4.5 4.9 4.5 8 C 4.5 10 5.7 11.7 7.3 12.6 L 7.6 14.2 H 12.4 L 12.7 12.6 C 14.3 11.7 15.5 10 15.5 8 C 15.5 4.9 13.1 2.5 10 2.5 Z M 7.8 16.4 H 12.2 M 8.8 18.2 H 11.2";
            Paths["summary"] = "M 3.5 5.5 H 16.5 M 3.5 10 H 16.5 M 3.5 14.5 H 11.5";
            Paths["search"] = "M 9 3 A 6 6 0 1 0 9 15 A 6 6 0 1 0 9 3 Z M 13.4 13.4 L 17 17";
            Paths["copy"] = "M 3.5 7 H 13 V 16.5 H 3.5 Z M 7 7 V 3.5 H 16.5 V 13 H 13";
            Paths["refine"] = "M 9 4.5 L 10.6 9.4 L 15.5 11 L 10.6 12.6 L 9 17.5 L 7.4 12.6 L 2.5 11 L 7.4 9.4 Z M 15 2.5 L 15.7 4.3 L 17.5 5 L 15.7 5.7 L 15 7.5 L 14.3 5.7 L 12.5 5 L 14.3 4.3 Z";
            Paths["quote"] = "M 4.5 4.5 H 9 V 10.5 C 9 12.6 7.8 14.1 5.6 14.7 L 5 13 C 6.3 12.6 6.9 11.8 6.9 10.7 V 10 H 4.5 Z M 11.5 4.5 H 16 V 10.5 C 16 12.6 14.8 14.1 12.6 14.7 L 12 13 C 13.3 12.6 13.9 11.8 13.9 10.7 V 10 H 11.5 Z";
            Filled["quote"] = true;
            Paths["star"] = "M 10 2.8 L 12.3 7.9 L 17.8 8.5 L 13.7 12.2 L 14.9 17.6 L 10 14.8 L 5.1 17.6 L 6.3 12.2 L 2.2 8.5 L 7.7 7.9 Z";
            Paths["bolt"] = "M 11.2 2.5 L 4.5 11.2 H 9.5 L 8.8 17.5 L 15.5 8.8 H 10.5 Z";
            Paths["globe"] = "M 10 2.5 A 7.5 7.5 0 1 0 10 17.5 A 7.5 7.5 0 1 0 10 2.5 Z M 2.6 7.5 H 17.4 M 2.6 12.5 H 17.4 M 10 2.5 V 17.5";
            Paths["code"] = "M 7 6 L 3.5 10 L 7 14 M 13 6 L 16.5 10 L 13 14 M 11.3 4.5 L 8.7 15.5";
            Paths["pen"] = "M 4 16 L 4.9 12.4 L 13.2 4.1 C 13.9 3.4 15.1 3.4 15.8 4.1 C 16.5 4.8 16.5 6 15.8 6.7 L 7.5 15 Z M 11.8 5.5 L 14.5 8.2";
            Paths["book"] = "M 3.5 4.5 H 8 C 9 4.5 9.8 5 10 5.9 C 10.2 5 11 4.5 12 4.5 H 16.5 V 15 H 12 C 11 15 10.2 15.5 10 16.4 C 9.8 15.5 9 15 8 15 H 3.5 Z M 10 5.9 V 16.4";
            Paths["chat"] = "M 4.5 4 H 15.5 C 16.1 4 16.5 4.4 16.5 5 V 12.5 C 16.5 13.1 16.1 13.5 15.5 13.5 H 9.5 L 6.5 16.3 V 13.5 H 4.5 C 3.9 13.5 3.5 13.1 3.5 12.5 V 5 C 3.5 4.4 3.9 4 4.5 4 Z";

            // Toolbar drag handle: a text I-beam cursor.
            Paths["handle"] = "M 6.5 4.5 C 7.5 3.5 9 3.5 10 4.6 C 11 3.5 12.5 3.5 13.5 4.5 M 10 4.6 V 15.4 M 6.5 15.5 C 7.5 16.5 9 16.5 10 15.4 C 11 16.5 12.5 16.5 13.5 15.5";

            // Result window chrome.
            Paths["pin"] = "M 6.5 3.5 H 13.5 M 8 3.5 V 8.5 L 5.5 12 H 14.5 L 12 8.5 V 3.5 M 10 12 V 16.8";
            Paths["droplet"] = "M 10 2.8 C 10 2.8 4.5 8.8 4.5 12.2 C 4.5 15.2 7 17.5 10 17.5 C 13 17.5 15.5 15.2 15.5 12.2 C 15.5 8.8 10 2.8 10 2.8 Z";
            Paths["minimize"] = "M 5 14 H 15";
            Paths["close"] = "M 5.5 5.5 L 14.5 14.5 M 14.5 5.5 L 5.5 14.5";
            Paths["check"] = "M 4.5 10.5 L 8.3 14.3 L 15.5 6";
            Paths["cross"] = "M 6 6 L 14 14 M 14 6 L 6 14";
            Paths["speaker"] = "M 4 8 H 7 L 11 4.5 V 15.5 L 7 12 H 4 Z M 13.5 7.5 C 14.8 8.8 14.8 11.2 13.5 12.5 M 15.6 5.5 C 18 8 18 12 15.6 14.5";
            Paths["stop"] = "M 6 6 H 14 V 14 H 6 Z";
            Filled["stop"] = true;
            Paths["spinner"] = "M 10 3 A 7 7 0 0 1 17 10";
            Paths["grip"] = "M 13 17 L 17 13 M 10 17 L 17 10";
            Paths["fallback"] = "M 10 3 A 7 7 0 1 0 10 17 A 7 7 0 1 0 10 3 Z";
        }

        public static bool Has(string name)
        {
            return name != null && Paths.ContainsKey(name);
        }

        /// <summary>20x20 canvas holding the icon geometry, stroked (or filled) with <paramref name="stroke"/>.</summary>
        public static Canvas CreateCanvas(string name, Brush stroke)
        {
            string data;
            if (name == null || !Paths.TryGetValue(name, out data)) data = Paths["fallback"];
            bool filled = Filled.ContainsKey(name);

            Geometry geometry;
            try { geometry = Geometry.Parse(data); }
            catch (Exception error)
            {
                Logger.Warn("icon '" + name + "' has invalid geometry: " + error.Message);
                try { geometry = Geometry.Parse(Paths["fallback"]); }
                catch { geometry = Geometry.Empty; }
            }

            var path = new Path
            {
                Data = geometry,
                Stroke = stroke,
                StrokeThickness = filled ? 0 : 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = filled ? stroke : null,
                Width = 20,
                Height = 20
            };
            var canvas = new Canvas { Width = 20, Height = 20 };
            canvas.Children.Add(path);
            return canvas;
        }

        public static Viewbox Create(string name, Brush stroke, double size)
        {
            var box = new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = CreateCanvas(name, stroke)
            };
            return box;
        }

        /// <summary>Rotating arc used while waiting for the first token.</summary>
        public static Viewbox CreateSpinner(Brush stroke, double size)
        {
            var canvas = CreateCanvas("spinner", stroke);
            var rotate = new RotateTransform(0, 10, 10);
            canvas.RenderTransform = rotate;
            var animation = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(800)));
            animation.RepeatBehavior = RepeatBehavior.Forever;
            rotate.BeginAnimation(RotateTransform.AngleProperty, animation);
            var box = new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = canvas
            };
            return box;
        }
    }
}
