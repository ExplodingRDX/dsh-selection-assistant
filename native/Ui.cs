// Small WPF helpers shared by the toolbar and the result window.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SelectionHelper
{
    internal static class Ui
    {
        /// <summary>Chrome-less button template: a rounded border that follows Button.Background/Padding.</summary>
        public static ControlTemplate FlatButtonTemplate(CornerRadius radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, TemplatedParentBinding("Background"));
            border.SetBinding(Border.PaddingProperty, TemplatedParentBinding("Padding"));
            border.SetValue(Border.CornerRadiusProperty, radius);
            border.SetValue(Border.SnapsToDevicePixelsProperty, true);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        private static System.Windows.Data.Binding TemplatedParentBinding(string propertyName)
        {
            var binding = new System.Windows.Data.Binding(propertyName);
            binding.RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent;
            return binding;
        }

        public static Button FlatButton(Thickness padding, CornerRadius radius)
        {
            var button = new Button
            {
                Padding = padding,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                Focusable = false,
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = FlatButtonTemplate(radius)
            };
            return button;
        }

        public static void AnimateColor(SolidColorBrush brush, Color to, int milliseconds)
        {
            if (brush == null) return;
            var animation = new ColorAnimation(to, new Duration(TimeSpan.FromMilliseconds(milliseconds)));
            brush.BeginAnimation(SolidColorBrush.ColorProperty, animation);
        }

        public static void SetColorNow(SolidColorBrush brush, Color to)
        {
            if (brush == null) return;
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = to;
        }

        public static T FindChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                var typed = child as T;
                if (typed != null) return typed;
                T found = FindChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        public static int Clamp(int value, int min, int max)
        {
            if (min > max) return min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
