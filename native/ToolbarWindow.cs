// Floating selection toolbar: never takes focus, draggable by its handle, hosts the action buttons.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace SelectionHelper
{
    internal sealed class ToolbarWindow : Window
    {
        private sealed class ActionButton : Button
        {
            public ActionItem Item;
            public string IconName;
            public Viewbox Icon;
            public TextBlock Label;
            public SolidColorBrush IconBrush;
            public SolidColorBrush TextBrush;
            public SolidColorBrush BackgroundBrush;
        }

        private const int Gap = 6;
        private const int ContentHeight = 36;
        private const double HandleSize = 22;
        private const double IconSize = 16;
        private const double LabelMaxWidth = 120;
        private const int HoverMs = 100;
        private const int CopyFeedbackMs = 2000;

        private Settings _settings = new Settings();
        private Palette _palette;
        private Border _root;
        private StackPanel _panel;
        private Border _handle;
        private readonly List<ActionButton> _buttons = new List<ActionButton>();
        private DispatcherTimer _copyTimer;
        private ActionButton _copyTarget;
        private int _copyToken;

        private string _text = string.Empty;
        private string _app = string.Empty;
        private Rect _shownRect;

        private bool _dragging;
        private Point _dragStart;
        private int _dragWindowX;
        private int _dragWindowY;

        public event Action<ActionItem, string, string> ActionClicked;
        public event Action DragMoved;

        public ToolbarWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowActivated = false;
            Focusable = false;
            IsTabStop = false;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _root = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0.5),
                Margin = new Thickness(3, 2, 3, 5),
                SnapsToDevicePixels = true
            };
            _panel = new StackPanel { Orientation = Orientation.Horizontal, Height = ContentHeight, VerticalAlignment = VerticalAlignment.Center };
            _root.Child = _panel;
            Content = _root;

            SourceInitialized += delegate { ApplyExtendedStyles(); };
            Rebuild(_settings);
        }

        public bool IsShowing { get { return IsVisible; } }
        public string SelectionText { get { return _text; } }
        public string SelectionApp { get { return _app; } }

        public Rect PhysicalRect
        {
            get
            {
                Native.RECT rect;
                if (IsVisible && Native.TryGetWindowRect(new WindowInteropHelper(this).Handle, out rect))
                {
                    return new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                }
                return _shownRect;
            }
        }

        public bool IsPointInside(int x, int y)
        {
            if (!IsVisible) return false;
            try
            {
                Point origin = _root.PointToScreen(new Point(0, 0));
                double dpi = Native.GetDpiScaleForPoint((int)origin.X, (int)origin.Y);
                if (dpi <= 0) dpi = 1.0;
                double width = _root.ActualWidth * dpi;
                double height = _root.ActualHeight * dpi;
                return x >= origin.X && x < origin.X + width && y >= origin.Y && y < origin.Y + height;
            }
            catch { return false; }
        }

        private void ApplyExtendedStyles()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int style = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, style | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            }
            catch (Exception error)
            {
                Logger.Error("failed to apply toolbar window styles: " + error);
            }
        }

        public void Rebuild(Settings settings)
        {
            _settings = settings ?? new Settings();
            _palette = Palette.Create(_settings.Theme);

            _root.Background = _palette.Brush(_palette.ToolbarBackground);
            _root.BorderBrush = _palette.Brush(_palette.ToolbarBorder);
            _root.Effect = new DropShadowEffect
            {
                BlurRadius = 3,
                ShadowDepth = 2,
                Direction = 270,
                Color = _palette.ToolbarShadow,
                Opacity = _palette.ToolbarShadowOpacity
            };

            _panel.Children.Clear();
            _buttons.Clear();
            StopCopyFeedback();

            _handle = BuildHandle();
            _panel.Children.Add(_handle);

            List<ActionItem> actions = _settings.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                bool last = i == actions.Count - 1;
                ActionButton button = BuildActionButton(actions[i], _settings.Compact, last);
                _buttons.Add(button);
                _panel.Children.Add(button);
            }
            UpdateLayout();
        }

        private Border BuildHandle()
        {
            var iconBrush = new SolidColorBrush(_palette.MutedColor);
            var icon = Icons.Create("handle", iconBrush, 14);
            var handle = new Border
            {
                Width = HandleSize,
                Height = HandleSize,
                CornerRadius = new CornerRadius(HandleSize / 2),
                Background = new SolidColorBrush(_palette.HandleBackground),
                Margin = new Thickness(8, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
                Cursor = Cursors.SizeAll,
                ToolTip = "拖动工具栏"
            };

            handle.MouseEnter += delegate { Ui.AnimateColor((SolidColorBrush)handle.Background, _palette.HandleHover, HoverMs); };
            handle.MouseLeave += delegate { Ui.AnimateColor((SolidColorBrush)handle.Background, _palette.HandleBackground, HoverMs); };
            handle.MouseLeftButtonDown += OnHandleMouseDown;
            handle.MouseMove += OnHandleMouseMove;
            handle.MouseLeftButtonUp += OnHandleMouseUp;
            return handle;
        }

        private ActionButton BuildActionButton(ActionItem item, bool compact, bool last)
        {
            var button = new ActionButton
            {
                Item = item,
                IconName = item.Icon,
                Height = ContentHeight,
                Padding = new Thickness(8, 0, last ? 12 : 8, 0),
                BorderThickness = new Thickness(0),
                Focusable = false,
                IsTabStop = false,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Template = Ui.FlatButtonTemplate(new CornerRadius(6))
            };
            button.BackgroundBrush = new SolidColorBrush(_palette.TransparentColor);
            button.Background = button.BackgroundBrush;
            button.IconBrush = new SolidColorBrush(_palette.TextColor);
            button.TextBrush = new SolidColorBrush(_palette.TextColor);

            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            button.Icon = Icons.Create(item.Icon, button.IconBrush, IconSize);
            content.Children.Add(button.Icon);

            if (compact)
            {
                button.ToolTip = item.Name;
            }
            else
            {
                button.Label = new TextBlock
                {
                    Text = item.Name,
                    FontSize = 14,
                    FontFamily = _palette.UiFont,
                    Foreground = button.TextBrush,
                    MaxWidth = LabelMaxWidth,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 0, 0)
                };
                content.Children.Add(button.Label);
            }
            button.Content = content;
            System.Windows.Automation.AutomationProperties.SetName(button, item.Name);

            button.MouseEnter += delegate
            {
                Ui.AnimateColor(button.BackgroundBrush, _palette.ToolbarHover, HoverMs);
                Ui.AnimateColor(button.IconBrush, _palette.PrimaryColor, HoverMs);
                Ui.AnimateColor(button.TextBrush, _palette.PrimaryColor, HoverMs);
            };
            button.MouseLeave += delegate
            {
                if (_copyTarget == button) return;
                Ui.AnimateColor(button.BackgroundBrush, _palette.TransparentColor, HoverMs);
                Ui.AnimateColor(button.IconBrush, _palette.TextColor, HoverMs);
                Ui.AnimateColor(button.TextBrush, _palette.TextColor, HoverMs);
            };
            button.Click += OnActionClick;
            return button;
        }

        private void OnActionClick(object sender, RoutedEventArgs e)
        {
            var button = sender as ActionButton;
            if (button == null || button.Item == null) return;
            if (button.Item.Kind == "copy")
            {
                BeginCopy(button);
                return;
            }
            if (ActionClicked != null) ActionClicked(button.Item, _text, _app);
        }

        /// <summary>Acknowledge the click at once; the clipboard write runs on the writer thread.</summary>
        private void BeginCopy(ActionButton button)
        {
            StopCopyFeedback();
            _copyTarget = button;
            Ui.SetColorNow(button.IconBrush, _palette.PrimaryColor);
            if (button.Label != null) Ui.SetColorNow(button.TextBrush, _palette.PrimaryColor);
            int token = ++_copyToken;
            string text = _text;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ClipboardWriter.Write(text, delegate(bool ok)
            {
                if (token != _copyToken || _copyTarget != button) return;
                Logger.Debug("copy action finished in " + watch.ElapsedMilliseconds + " ms: " + (ok ? "ok" : "failed"));
                ShowCopyResult(button, ok);
            });
        }

        private void ShowCopyResult(ActionButton button, bool ok)
        {
            Ui.SetColorNow(button.IconBrush, ok ? _palette.PrimaryColor : _palette.DangerColor);
            button.Icon.Child = Icons.CreateCanvas(ok ? "check" : "cross", button.IconBrush);
            if (button.Label != null) Ui.SetColorNow(button.TextBrush, ok ? _palette.PrimaryColor : _palette.DangerColor);

            if (_copyTimer == null)
            {
                _copyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CopyFeedbackMs) };
                _copyTimer.Tick += delegate { StopCopyFeedback(); };
            }
            _copyTimer.Stop();
            _copyTimer.Start();
        }

        private void StopCopyFeedback()
        {
            if (_copyTimer != null) _copyTimer.Stop();
            _copyToken++; // a write that is still pending must not change this toolbar any more
            ActionButton button = _copyTarget;
            _copyTarget = null;
            if (button == null || _palette == null) return;
            try
            {
                button.Icon.Child = Icons.CreateCanvas(button.IconName, button.IconBrush);
                Ui.SetColorNow(button.IconBrush, _palette.TextColor);
                if (button.Label != null) Ui.SetColorNow(button.TextBrush, _palette.TextColor);
            }
            catch { }
        }

        public void ShowAt(string text, string app, int anchorX, int anchorY, int selectionTop, int selectionBottom)
        {
            _text = text ?? string.Empty;
            _app = app ?? string.Empty;
            StopCopyFeedback();
            foreach (ActionButton button in _buttons)
            {
                Ui.SetColorNow(button.IconBrush, _palette.TextColor);
                Ui.SetColorNow(button.TextBrush, _palette.TextColor);
                Ui.SetColorNow(button.BackgroundBrush, _palette.TransparentColor);
            }

            double dpi = Native.GetDpiScaleForPoint(anchorX, anchorY);
            if (dpi <= 0) dpi = 1.0;
            Left = anchorX / dpi;
            Top = anchorY / dpi;
            if (!IsVisible) Show();
            UpdateLayout();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Native.RECT rect;
            if (!Native.TryGetWindowRect(hwnd, out rect)) rect = new Native.RECT { Left = anchorX, Top = anchorY, Right = anchorX + 120, Bottom = anchorY + 40 };
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 4 || height <= 4)
            {
                _root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _root.Arrange(new Rect(_root.DesiredSize));
                _root.UpdateLayout();
                width = (int)Math.Ceiling(_root.DesiredSize.Width * dpi);
                height = (int)Math.Ceiling(_root.DesiredSize.Height * dpi);
            }

            Native.MONITORINFO monitor = Native.GetMonitorInfoForPoint(anchorX, anchorY);
            int x = anchorX;
            int below = selectionBottom + Gap;
            int above = selectionTop - Gap - height;
            int y = below;
            if (y + height > monitor.rcWork.Bottom && above >= monitor.rcWork.Top) y = above;
            x = Ui.Clamp(x, monitor.rcWork.Left, monitor.rcWork.Right - width);
            y = Ui.Clamp(y, monitor.rcWork.Top, monitor.rcWork.Bottom - height);

            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            _shownRect = new Rect(x, y, width, height);
            Logger.Debug("toolbar placed at " + x + "," + y + " size " + width + "x" + height);
        }

        public void HideToolbar()
        {
            if (!IsVisible) return;
            StopCopyFeedback();
            try { Hide(); }
            catch (Exception error) { Logger.Error("failed to hide toolbar: " + error); }
        }

        private void OnHandleMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try
            {
                _dragging = true;
                _dragStart = _handle.PointToScreen(e.GetPosition(_handle));
                Rect rect = PhysicalRect;
                _dragWindowX = (int)rect.X;
                _dragWindowY = (int)rect.Y;
                _handle.CaptureMouse();
                e.Handled = true;
            }
            catch (Exception error)
            {
                _dragging = false;
                Logger.Error("toolbar drag failed: " + error);
            }
        }

        private void OnHandleMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            try
            {
                Point current = _handle.PointToScreen(e.GetPosition(_handle));
                int x = _dragWindowX + (int)(current.X - _dragStart.X);
                int y = _dragWindowY + (int)(current.Y - _dragStart.Y);
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                Native.RECT rect;
                if (Native.TryGetWindowRect(hwnd, out rect)) _shownRect = new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                if (DragMoved != null) DragMoved();
            }
            catch (Exception error)
            {
                Logger.Error("toolbar drag move failed: " + error);
            }
        }

        private void OnHandleMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            try { _handle.ReleaseMouseCapture(); }
            catch { }
        }
    }
}
