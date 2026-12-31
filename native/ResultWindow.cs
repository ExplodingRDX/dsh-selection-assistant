// Result window: streams the AI answer, renders Markdown, and hosts the title bar / action bar chrome.
using System;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace SelectionHelper
{
    internal sealed class ResultWindow : Window
    {
        private sealed class ChromeButton
        {
            public Button Button;
            public Viewbox Icon;
            public SolidColorBrush IconBrush;
            public SolidColorBrush BackgroundBrush;
        }

        private sealed class TextButton
        {
            public Button Button;
            public Border Host;
            public TextBlock Label;
            public SolidColorBrush TextBrush;
            public SolidColorBrush BackgroundBrush;
        }

        private const double MinWidthDip = 300;
        private const double MinHeightDip = 200;
        private const double TitleHeight = 32;
        private const double BarHeight = 32;
        private const double BarMaxWidth = 480;
        private const double BodyFontSize = 14;
        private const int AutoHideMs = 3000;
        private const int HoverShowMs = 2000;
        private const int RenderThrottleMs = 60;
        private const int ToastMs = 1300;
        private const int StopSpinnerMs = 2500;
        private const int WorkAreaMargin = 6;

        private Settings _settings = new Settings();
        private Palette _palette;

        private string _requestId = string.Empty;
        private string _title = string.Empty;
        private string _originalText = string.Empty;
        private string _app = string.Empty;
        private string _errorMessage;
        private readonly StringBuilder _raw = new StringBuilder();
        private bool _streaming;
        private bool _ready;
        private bool _pinned;
        private bool _temporaryTopmost;
        private bool _userScrolledUp;
        private bool _userWheel;
        private double _lastOffset;
        private int _anchorX;
        private int _anchorY;
        private Rect _toolbarRect;
        private bool _speechAvailable;
        private bool _speaking;
        private bool _stopping;

        private Grid _rootGrid;
        private Border _frame;
        private Grid _titleBar;
        private TextBlock _titleBlock;
        private ChromeButton _pin;
        private ChromeButton _droplet;
        private ChromeButton _close;
        private Grid _contentGrid;
        private Button _toggleOriginal;
        private SolidColorBrush _toggleForeground;
        private Border _originalPanel;
        private TextBlock _originalTextBlock;
        private Button _originalCopy;
        private SolidColorBrush _originalCopyForeground;
        private RichTextBox _rtb;
        private FlowDocument _document;
        private ScrollViewer _scroller;
        private Grid _overlay;
        private Border _bar;
        private StackPanel _barPanel;
        private TextButton _esc;
        private TextButton _regenerate;
        private TextButton _copy;
        private TextButton _speak;
        private Border _opacityPanel;
        private Slider _opacitySlider;
        private Border _toast;
        private TextBlock _toastText;
        private Border _grip;
        private Border _loadingHost;

        private DispatcherTimer _renderTimer;
        private DispatcherTimer _barTimer;
        private DispatcherTimer _toastTimer;
        private DispatcherTimer _stopTimer;

        private bool _resizing;
        private bool _allowClose;
        private DateTime _lastShortcut = DateTime.MinValue;
        private Point _resizeStart;
        private int _resizeStartW;
        private int _resizeStartH;
        private int _resizeStartX;
        private int _resizeStartY;

        public event Action<string> CancelRequested;
        public event Action RegenerateRequested;
        public event Action<double, double> SizeChangedByUser;
        public event Action LostFocusHideToolbar;

        public ResultWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Manual;
            MinWidth = MinWidthDip;
            MinHeight = MinHeightDip;
            Width = 500;
            Height = 400;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _palette = Palette.Create("system");
            BuildShell();
            ApplyTheme();

            _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RenderThrottleMs) };
            _renderTimer.Tick += delegate { _renderTimer.Stop(); Render(); };
            _barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoHideMs) };
            _barTimer.Tick += delegate { _barTimer.Stop(); FadeBar(false); };
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ToastMs) };
            _toastTimer.Tick += delegate { _toastTimer.Stop(); FadeElement(_toast, 0, 200); };
            _stopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StopSpinnerMs) };
            _stopTimer.Tick += delegate { _stopTimer.Stop(); _stopping = false; UpdateBarButtons(); };

            SourceInitialized += delegate { ApplyExtendedStyles(); };
            Deactivated += OnDeactivated;
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewMouseDown += OnPreviewMouseDown;
            MouseMove += OnWindowMouseMove;
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (_allowClose) return;
                args.Cancel = true;
                CloseResult();
            };

            try { _speechAvailable = SpeechHelper.TryInit(); }
            catch (Exception error)
            {
                _speechAvailable = false;
                Logger.Debug("speech unavailable: " + error.Message);
            }
        }

        public bool IsStreaming { get { return _streaming; } }
        public bool IsPinned { get { return _pinned; } }
        public string RequestId { get { return _requestId; } }
        public string ResultText { get { return _raw.ToString(); } }

        public IntPtr Handle
        {
            get
            {
                try { return new WindowInteropHelper(this).Handle; }
                catch { return IntPtr.Zero; }
            }
        }

        /// <summary>Lets Application.Shutdown() close the window instead of cancelling the close.</summary>
        public void AllowClose()
        {
            _allowClose = true;
        }

        public Rect PhysicalRect
        {
            get
            {
                Native.RECT rect;
                if (IsVisible && Native.TryGetWindowRect(new WindowInteropHelper(this).Handle, out rect))
                {
                    return new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                }
                return new Rect(0, 0, 0, 0);
            }
        }

        public bool IsPointInside(int x, int y)
        {
            if (!IsVisible) return false;
            Rect rect = PhysicalRect;
            return x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height;
        }

        // ------------------------------------------------------------------ build

        private void BuildShell()
        {
            _rootGrid = new Grid();

            _frame = new Border
            {
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true
            };
            _frame.Effect = new DropShadowEffect { BlurRadius = 2, ShadowDepth = 0, Direction = 0 };
            var inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleHeight) });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _frame.Child = inner;
            _rootGrid.Children.Add(_frame);

            _titleBar = new Grid { Background = Brushes.Transparent };
            _titleBar.MouseLeftButtonDown += OnTitleMouseDown;
            _titleBlock = new TextBlock
            {
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 78, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            _titleBar.Children.Add(_titleBlock);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            _pin = MakeChromeButton("pin", 14, "Pin");
            _pin.Button.Click += delegate { SetPinned(!_pinned); };
            _droplet = MakeChromeButton("droplet", 14, "Opacity");
            _droplet.Button.Click += delegate { ToggleOpacityPanel(); };
            // No minimize button: the window is a tool window (no taskbar / Alt+Tab entry), so a minimized
            // window could not be restored. OpenFor still un-minimizes in case the OS minimized it.
            _close = MakeChromeButton("close", 14, "Close");
            _close.Button.Click += delegate { CloseResult(); };
            buttons.Children.Add(_pin.Button);
            buttons.Children.Add(_droplet.Button);
            buttons.Children.Add(_close.Button);
            _titleBar.Children.Add(buttons);
            Grid.SetRow(_titleBar, 0);
            inner.Children.Add(_titleBar);

            _contentGrid = new Grid();
            _contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            _contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _toggleOriginal = Ui.FlatButton(new Thickness(6, 0, 6, 0), new CornerRadius(4));
            _toggleOriginal.FontSize = 12;
            _toggleOriginal.Content = "显示原文";
            _toggleOriginal.HorizontalAlignment = HorizontalAlignment.Right;
            _toggleOriginal.VerticalAlignment = VerticalAlignment.Center;
            _toggleOriginal.Margin = new Thickness(0, 2, 12, 0);
            _toggleForeground = new SolidColorBrush(Colors.Black);
            _toggleOriginal.Foreground = _toggleForeground;
            _toggleOriginal.Click += delegate { ToggleOriginal(); };
            Grid.SetRow(_toggleOriginal, 0);
            _contentGrid.Children.Add(_toggleOriginal);

            _originalPanel = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 8, 8),
                Margin = new Thickness(16, 0, 16, 8),
                Visibility = Visibility.Collapsed
            };
            var originalGrid = new Grid();
            originalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            originalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _originalTextBlock = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 140,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(_originalTextBlock, 0);
            originalGrid.Children.Add(_originalTextBlock);
            _originalCopy = Ui.FlatButton(new Thickness(4, 0, 4, 0), new CornerRadius(4));
            _originalCopy.Content = Icons.Create("copy", _originalCopyForeground = new SolidColorBrush(Colors.Black), 14);
            _originalCopy.VerticalAlignment = VerticalAlignment.Top;
            _originalCopy.ToolTip = "复制原文";
            _originalCopy.Click += delegate
            {
                string text = _originalText;
                ClipboardWriter.Write(text, delegate(bool ok) { ShowToast(ok ? "已复制原文" : "复制失败"); });
            };
            Grid.SetColumn(_originalCopy, 1);
            originalGrid.Children.Add(_originalCopy);
            _originalPanel.Child = originalGrid;
            Grid.SetRow(_originalPanel, 1);
            _contentGrid.Children.Add(_originalPanel);

            _document = new FlowDocument { PagePadding = new Thickness(0) };
            _rtb = new RichTextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                IsReadOnly = true,
                IsDocumentEnabled = true,
                Padding = new Thickness(16, 8, 16, 16),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                FontSize = BodyFontSize,
                IsInactiveSelectionHighlightEnabled = true,
                AutoWordSelection = true
            };
            _rtb.Document = _document;
            _rtb.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
            _rtb.PreviewMouseWheel += delegate { _userWheel = true; };
            Grid.SetRow(_rtb, 2);
            _contentGrid.Children.Add(_rtb);

            Grid.SetRow(_contentGrid, 1);
            inner.Children.Add(_contentGrid);

            _overlay = new Grid();
            _rootGrid.Children.Add(_overlay);

            _loadingHost = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = Icons.CreateSpinner(new SolidColorBrush(Colors.Gray), 26)
            };
            _overlay.Children.Add(_loadingHost);

            _bar = new Border
            {
                Height = BarHeight,
                MaxWidth = BarMaxWidth,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 11),
                Padding = new Thickness(6, 0, 6, 0)
            };
            _barPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _esc = MakeTextButton("Esc", "Esc：停止 / 关闭");
            _esc.Button.Click += delegate { DoEsc(); };
            _regenerate = MakeTextButton("R", "R：重新生成");
            _regenerate.Button.Click += delegate { DoRegenerate(); };
            _copy = MakeTextButton("C", "C：复制结果");
            _copy.Button.Click += delegate { DoCopy(); };
            _speak = MakeTextButton("朗读", "朗读结果");
            _speak.Button.Click += delegate { DoSpeak(); };
            _barPanel.Children.Add(_esc.Button);
            _barPanel.Children.Add(_regenerate.Button);
            _barPanel.Children.Add(_copy.Button);
            _barPanel.Children.Add(_speak.Button);
            _bar.Child = _barPanel;
            _bar.MouseEnter += delegate { ShowBar(HoverShowMs); };
            _bar.MouseLeave += delegate { ShowBar(AutoHideMs); };
            _overlay.Children.Add(_bar);

            _toast = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 52),
                Opacity = 0,
                IsHitTestVisible = false
            };
            _toastText = new TextBlock { FontSize = 12 };
            _toast.Child = _toastText;
            _overlay.Children.Add(_toast);

            _opacityPanel = new Border
            {
                Width = 44,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 12, 10, 12),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 39, 46, 0),
                Visibility = Visibility.Collapsed
            };
            _opacitySlider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = 20,
                Maximum = 100,
                Value = 100,
                Width = 20,
                Height = 110,
                IsSnapToTickEnabled = false,
                TickPlacement = TickPlacement.None,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _opacitySlider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> args)
            {
                double value = args.NewValue / 100.0;
                if (value < 0.2) value = 0.2;
                if (value > 1.0) value = 1.0;
                try { Opacity = value; }
                catch { }
            };
            _opacityPanel.Child = _opacitySlider;
            _overlay.Children.Add(_opacityPanel);

            _grip = new Border
            {
                Width = 16,
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 5),
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeNWSE,
                Child = Icons.Create("grip", new SolidColorBrush(Colors.Gray), 12)
            };
            _grip.MouseLeftButtonDown += OnGripMouseDown;
            _grip.MouseMove += OnGripMouseMove;
            _grip.MouseLeftButtonUp += OnGripMouseUp;
            _overlay.Children.Add(_grip);

            Content = _rootGrid;
        }

        private ChromeButton MakeChromeButton(string icon, double iconSize, string automationName)
        {
            var result = new ChromeButton();
            result.Button = Ui.FlatButton(new Thickness(0), new CornerRadius(5));
            result.Button.Width = 24;
            result.Button.Height = 24;
            result.Button.Margin = new Thickness(1, 0, 1, 0);
            result.Button.VerticalAlignment = VerticalAlignment.Center;
            result.Button.ToolTip = automationName;
            System.Windows.Automation.AutomationProperties.SetName(result.Button, automationName);
            result.BackgroundBrush = new SolidColorBrush(_palette.TransparentColor);
            result.Button.Background = result.BackgroundBrush;
            result.IconBrush = new SolidColorBrush(_palette.TextColor);
            result.Icon = Icons.Create(icon, result.IconBrush, iconSize);
            result.Button.Content = result.Icon;
            result.Button.MouseEnter += delegate
            {
                Color hover = icon == "close" ? _palette.CloseHover : _palette.TitleButtonHover;
                Ui.AnimateColor(result.BackgroundBrush, hover, 100);
                if (icon == "close") Ui.AnimateColor(result.IconBrush, Colors.White, 100);
            };
            result.Button.MouseLeave += delegate
            {
                if (icon == "pin" && _pinned) return;
                Ui.AnimateColor(result.BackgroundBrush, _palette.TransparentColor, 100);
                Ui.AnimateColor(result.IconBrush, _palette.TextColor, 100);
            };
            return result;
        }

        private TextButton MakeTextButton(string text, string tooltip)
        {
            var result = new TextButton();
            result.Button = Ui.FlatButton(new Thickness(8, 0, 8, 0), new CornerRadius(5));
            result.Button.Height = 22;
            result.Button.Margin = new Thickness(2, 0, 2, 0);
            result.Button.VerticalAlignment = VerticalAlignment.Center;
            result.Button.ToolTip = tooltip;
            System.Windows.Automation.AutomationProperties.SetName(result.Button, text);
            result.BackgroundBrush = new SolidColorBrush(_palette.TransparentColor);
            result.Button.Background = result.BackgroundBrush;
            result.TextBrush = new SolidColorBrush(_palette.TextColor);
            result.Label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontFamily = _palette.UiFont,
                Foreground = result.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            result.Host = new Border { Child = result.Label, VerticalAlignment = VerticalAlignment.Center };
            result.Button.Content = result.Host;
            result.Button.MouseEnter += delegate
            {
                Ui.AnimateColor(result.BackgroundBrush, _palette.BarButtonHover, 100);
                Ui.AnimateColor(result.TextBrush, _palette.PrimaryColor, 100);
            };
            result.Button.MouseLeave += delegate
            {
                Ui.AnimateColor(result.BackgroundBrush, _palette.TransparentColor, 100);
                Ui.AnimateColor(result.TextBrush, _palette.TextColor, 100);
            };
            return result;
        }

        private void ApplyExtendedStyles()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int style = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, style | Native.WS_EX_TOOLWINDOW);
            }
            catch (Exception error)
            {
                Logger.Error("failed to apply result window styles: " + error);
            }
        }

        public void ApplySettings(Settings settings)
        {
            _settings = settings ?? new Settings();
            _palette = Palette.Create(_settings.Theme);
            ApplyTheme();
            try
            {
                Opacity = _settings.Opacity;
                _opacitySlider.Value = _settings.Opacity * 100.0;
            }
            catch { }
            UpdateBarButtons();
        }

        private void ApplyTheme()
        {
            _frame.Background = _palette.Brush(_palette.WindowBackground);
            _frame.BorderBrush = _palette.Brush(_palette.WindowBorder);
            var shadow = _frame.Effect as DropShadowEffect;
            if (shadow != null) shadow.Color = _palette.WindowShadow;

            _titleBlock.Foreground = _palette.TextBrush();
            _titleBlock.FontFamily = _palette.UiFont;
            _document.FontFamily = _palette.UiFont;
            _document.FontSize = BodyFontSize;
            _document.Foreground = _palette.TextBrush();
            _rtb.FontFamily = _palette.UiFont;
            _rtb.FontSize = BodyFontSize;
            _rtb.Foreground = _palette.TextBrush();
            _rtb.SelectionBrush = _palette.Brush(_palette.PrimaryColor);

            _toggleForeground.Color = _palette.PrimaryColor;
            _originalPanel.Background = _palette.Brush(_palette.OriginalBackground);
            _originalTextBlock.Foreground = _palette.TextBrush();
            _originalTextBlock.FontFamily = _palette.UiFont;
            _originalCopyForeground.Color = _palette.MutedColor;

            _bar.Background = _palette.Brush(_palette.BarBackground);
            _bar.BorderBrush = _palette.Brush(_palette.BarBorder);
            _bar.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Color = Colors.Black, Opacity = 0.12 };

            _toast.Background = _palette.Brush(_palette.ToastBackground);
            _toastText.Foreground = _palette.Brush(_palette.ToastText);
            _toastText.FontFamily = _palette.UiFont;

            _opacityPanel.Background = _palette.Brush(_palette.BarBackground);
            _opacityPanel.BorderBrush = _palette.Brush(_palette.BarBorder);

            var gripIcon = _grip.Child as Viewbox;
            if (gripIcon != null) gripIcon.Child = Icons.CreateCanvas("grip", _palette.MutedBrush());
            _loadingHost.Child = Icons.CreateSpinner(_palette.MutedBrush(), 26);

            foreach (ChromeButton button in new[] { _pin, _droplet, _close })
            {
                Ui.SetColorNow(button.IconBrush, _palette.TextColor);
                Ui.SetColorNow(button.BackgroundBrush, _palette.TransparentColor);
            }
            foreach (TextButton button in new[] { _esc, _regenerate, _copy, _speak })
            {
                Ui.SetColorNow(button.TextBrush, _palette.TextColor);
                Ui.SetColorNow(button.BackgroundBrush, _palette.TransparentColor);
            }
            if (_pin != null) ApplyPinVisual();
        }

        // ------------------------------------------------------------- lifecycle

        public void OpenFor(string title, string requestId, string originalText, string app, Rect toolbarRect, int anchorX, int anchorY)
        {
            _title = title ?? string.Empty;
            _requestId = requestId ?? string.Empty;
            _originalText = originalText ?? string.Empty;
            _app = app ?? string.Empty;
            _toolbarRect = toolbarRect;
            _anchorX = anchorX;
            _anchorY = anchorY;
            _errorMessage = null;
            _raw.Length = 0;
            _streaming = true;
            _ready = false;
            _stopping = false;
            _userScrolledUp = false;
            _lastOffset = 0;
            StopSpeech();

            _titleBlock.Text = _title;
            _originalTextBlock.Text = _originalText;
            _originalPanel.Visibility = Visibility.Collapsed;
            _toggleOriginal.Content = "显示原文";
            _opacityPanel.Visibility = Visibility.Collapsed;
            _renderTimer.Stop();
            _stopTimer.Stop();
            Markdown.Render(_document, string.Empty, _palette, BodyFontSize, OnNavigate);
            _loadingHost.Visibility = Visibility.Visible;
            SetPinned(_settings.AutoPin);
            UpdateBarButtons();

            try
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                if (!IsVisible) Show();
                Place();
                Activate();
                Focus();
            }
            catch (Exception error)
            {
                Logger.Error("failed to show the result window: " + error);
            }
            ShowBar(AutoHideMs);
        }

        public void OnStart()
        {
            _raw.Length = 0;
            _errorMessage = null;
            _streaming = true;
            _ready = false;
            _stopping = false;
            _stopTimer.Stop();
            _userScrolledUp = false;
            Markdown.Render(_document, string.Empty, _palette, BodyFontSize, OnNavigate);
            _loadingHost.Visibility = Visibility.Visible;
            UpdateBarButtons();
            ShowBar(AutoHideMs);
        }

        public void OnDelta(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _raw.Append(text);
            _loadingHost.Visibility = Visibility.Collapsed;
            if (!_renderTimer.IsEnabled) _renderTimer.Start();
            ShowBar(AutoHideMs);
        }

        public void OnDone(string text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                _raw.Length = 0;
                _raw.Append(text);
            }
            _streaming = false;
            _ready = true;
            _stopping = false;
            _stopTimer.Stop();
            _renderTimer.Stop();
            _loadingHost.Visibility = Visibility.Collapsed;
            Render();
            UpdateBarButtons();
            ShowBar(AutoHideMs);
        }

        public void OnError(string message)
        {
            _streaming = false;
            _ready = false;
            _stopping = false;
            _stopTimer.Stop();
            _renderTimer.Stop();
            _errorMessage = string.IsNullOrEmpty(message) ? "未知错误" : message;
            _loadingHost.Visibility = Visibility.Collapsed;
            Render();
            UpdateBarButtons();
            ShowBar(AutoHideMs);
        }

        public void OnAbort()
        {
            _streaming = false;
            _ready = false;
            _stopping = false;
            _stopTimer.Stop();
            _renderTimer.Stop();
            _loadingHost.Visibility = Visibility.Collapsed;
            Render();
            UpdateBarButtons();
            ShowBar(AutoHideMs);
        }

        public void CloseResult()
        {
            if (!IsVisible) return;
            if (_streaming)
            {
                if (CancelRequested != null) CancelRequested(_requestId);
                _streaming = false;
            }
            StopSpeech();
            _renderTimer.Stop();
            _stopTimer.Stop();
            _barTimer.Stop();
            // A closed window is no longer pinned; it can be reopened for a later result and must not stay topmost.
            SetPinned(false);
            if (_settings.RememberSize && SizeChangedByUser != null) SizeChangedByUser(ActualWidth, ActualHeight);
            Logger.Debug("result window closed (request " + _requestId + ")");
            try { Hide(); }
            catch (Exception error) { Logger.Error("failed to hide the result window: " + error); }
        }

        // ---------------------------------------------------------------- render

        private void Render()
        {
            try
            {
                double keepOffset = _userScrolledUp ? _lastOffset : -1;
                Markdown.Render(_document, _raw.ToString(), _palette, BodyFontSize, OnNavigate);
                if (_errorMessage != null) _document.Blocks.Add(MakeErrorBlock(_errorMessage));
                if (keepOffset >= 0)
                {
                    if (_scroller == null) _scroller = Ui.FindChild<ScrollViewer>(_rtb);
                    if (_scroller != null) _scroller.ScrollToVerticalOffset(keepOffset);
                }
                else
                {
                    _rtb.ScrollToEnd();
                }
            }
            catch (Exception error)
            {
                Logger.Error("failed to render the result: " + error);
            }
        }

        private Block MakeErrorBlock(string message)
        {
            var paragraph = new Paragraph
            {
                Background = _palette.Brush(_palette.ErrorBackground),
                Foreground = _palette.Brush(_palette.ErrorText),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 6, 0, 6)
            };
            paragraph.Inlines.Add(new Run(message));
            return paragraph;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            try
            {
                double offset = e.VerticalOffset;
                bool atBottom = offset >= e.ExtentHeight - e.ViewportHeight - 1.5;
                bool userDriven = _userWheel || Mouse.LeftButton == MouseButtonState.Pressed;
                if (atBottom) _userScrolledUp = false;
                else if (userDriven && offset < _lastOffset - 0.5) _userScrolledUp = true;
                _userWheel = false;
                _lastOffset = offset;
            }
            catch { }
        }

        // ----------------------------------------------------------------- chrome

        private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (IsInsideButton(e.OriginalSource)) return;
            try { DragMove(); }
            catch (Exception error) { Logger.Debug("DragMove failed: " + error.Message); }
        }

        private static bool IsInsideButton(object source)
        {
            var element = source as DependencyObject;
            int guard = 0;
            while (element != null && guard++ < 40)
            {
                if (element is Button) return true;
                DependencyObject parent = null;
                try { parent = VisualTreeHelper.GetParent(element); }
                catch { }
                if (parent == null)
                {
                    try { parent = LogicalTreeHelper.GetParent(element); }
                    catch { }
                }
                element = parent;
            }
            return false;
        }

        private void SetPinned(bool pinned)
        {
            _pinned = pinned;
            _temporaryTopmost = false;
            try { Topmost = pinned; }
            catch { }
            ApplyPinVisual();
        }

        /// <summary>
        /// Keeps this freshly opened answer above any pinned (topmost) result window until the window loses
        /// activation; pinned windows stay above everything else again once the user moves on.
        /// </summary>
        public void RaiseAbovePinned()
        {
            try
            {
                _temporaryTopmost = true;
                Topmost = true;
            }
            catch { }
        }

        private void ApplyPinVisual()
        {
            if (_pin == null) return;
            _pin.Icon.RenderTransformOrigin = new Point(0.5, 0.5);
            _pin.Icon.RenderTransform = new RotateTransform(_pinned ? 45 : 0);
            Ui.SetColorNow(_pin.BackgroundBrush, _pinned ? _palette.PinActiveBackground : _palette.TransparentColor);
            Ui.SetColorNow(_pin.IconBrush, _pinned ? _palette.PrimaryColor : _palette.TextColor);
        }

        private void ToggleOpacityPanel()
        {
            if (_opacityPanel.Visibility == Visibility.Visible)
            {
                _opacityPanel.Visibility = Visibility.Collapsed;
                return;
            }
            try { _opacitySlider.Value = Math.Max(20, Math.Min(100, Opacity * 100.0)); }
            catch { }
            _opacityPanel.Visibility = Visibility.Visible;
        }

        private void ToggleOriginal()
        {
            bool show = _originalPanel.Visibility != Visibility.Visible;
            _originalPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _toggleOriginal.Content = show ? "隐藏原文" : "显示原文";
        }

        private void UpdateBarButtons()
        {
            if (_esc == null) return;
            if (_stopping)
            {
                if (!(_esc.Host.Child is Viewbox)) _esc.Host.Child = Icons.CreateSpinner(_palette.MutedBrush(), 14);
            }
            else if (!ReferenceEquals(_esc.Host.Child, _esc.Label))
            {
                _esc.Host.Child = _esc.Label;
            }
            _speak.Button.Visibility = _ready && _speechAvailable ? Visibility.Visible : Visibility.Collapsed;
            _speak.Label.Text = _speaking ? "停止" : "朗读";
            System.Windows.Automation.AutomationProperties.SetName(_speak.Button, _speak.Label.Text);
        }

        private void ShowBar(int hideAfterMs)
        {
            if (_bar == null) return;
            _bar.Visibility = Visibility.Visible;
            _bar.IsHitTestVisible = true;
            FadeElement(_bar, 1, 120);
            _barTimer.Stop();
            _barTimer.Interval = TimeSpan.FromMilliseconds(hideAfterMs);
            _barTimer.Start();
        }

        private void FadeBar(bool show)
        {
            if (_bar == null) return;
            if (show)
            {
                _bar.IsHitTestVisible = true;
                FadeElement(_bar, 1, 120);
            }
            else
            {
                _bar.IsHitTestVisible = false;
                FadeElement(_bar, 0, 220);
            }
        }

        private static void FadeElement(UIElement element, double to, int milliseconds)
        {
            if (element == null) return;
            var animation = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(milliseconds)));
            element.BeginAnimation(UIElement.OpacityProperty, animation);
        }

        private void ShowToast(string message)
        {
            if (_toast == null) return;
            _toastText.Text = message;
            _toast.Visibility = Visibility.Visible;
            FadeElement(_toast, 1, 120);
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // --------------------------------------------------------------- actions

        private void DoEsc()
        {
            if (_streaming)
            {
                if (CancelRequested != null) CancelRequested(_requestId);
                _stopping = true;
                UpdateBarButtons();
                _stopTimer.Stop();
                _stopTimer.Start();
                return;
            }
            CloseResult();
        }

        private void DoRegenerate()
        {
            if (RegenerateRequested != null) RegenerateRequested();
        }

        private void DoCopy()
        {
            string text = _raw.ToString();
            ClipboardWriter.Write(text, delegate(bool ok) { ShowToast(ok ? "已复制" : "复制失败"); });
        }

        private void DoSpeak()
        {
            if (_speaking)
            {
                StopSpeech();
            }
            else
            {
                try { SpeechHelper.Speak(_raw.ToString()); _speaking = true; }
                catch (Exception error) { Logger.Warn("speech failed: " + error.Message); _speaking = false; }
            }
            UpdateBarButtons();
        }

        private void StopSpeech()
        {
            if (!_speaking) return;
            _speaking = false;
            try { SpeechHelper.Stop(); }
            catch { }
        }

        /// <summary>Entry point for the c / r / esc shortcuts, called from the keyboard hook and from WPF.</summary>
        public void HandleShortcut(string name)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastShortcut).TotalMilliseconds < 250) return;
            _lastShortcut = now;
            switch (name)
            {
                case "esc": DoEsc(); break;
                case "r": DoRegenerate(); break;
                case "c": DoCopy(); break;
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None)
            {
                Logger.Debug("result window ignored key " + e.Key + " with modifiers " + Keyboard.Modifiers);
                return;
            }
            if (e.Key == Key.Escape) { HandleShortcut("esc"); e.Handled = true; }
            else if (e.Key == Key.R) { HandleShortcut("r"); e.Handled = true; }
            else if (e.Key == Key.C) { HandleShortcut("c"); e.Handled = true; }
            else Logger.Debug("result window ignored key " + e.Key);
        }

        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_opacityPanel != null && _opacityPanel.Visibility == Visibility.Visible
                && !_opacityPanel.IsMouseOver && !_droplet.Button.IsMouseOver)
            {
                _opacityPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void OnWindowMouseMove(object sender, MouseEventArgs e)
        {
            if (_bar == null) return;
            if (_bar.Opacity < 0.5) ShowBar(AutoHideMs);
        }

        private void OnDeactivated(object sender, EventArgs e)
        {
            try
            {
                if (_temporaryTopmost && !_pinned)
                {
                    _temporaryTopmost = false;
                    Topmost = false;
                }
                if (_settings.AutoClose && !_pinned) CloseResult();
                if (LostFocusHideToolbar != null) LostFocusHideToolbar();
            }
            catch (Exception error)
            {
                Logger.Error("result window deactivation failed: " + error);
            }
        }

        // ----------------------------------------------------------- placement

        public void Place()
        {
            double dpi = Native.GetDpiScaleForPoint(_anchorX, _anchorY);
            if (dpi <= 0) dpi = 1.0;
            int width = (int)Math.Round(_settings.WindowWidth * dpi);
            int height = (int)Math.Round(_settings.WindowHeight * dpi);
            int minW = (int)Math.Round(MinWidthDip * dpi);
            int minH = (int)Math.Round(MinHeightDip * dpi);
            if (width < minW) width = minW;
            if (height < minH) height = minH;

            Native.MONITORINFO monitor = Native.GetMonitorInfoForPoint(_anchorX, _anchorY);
            int x;
            int y;
            if (_settings.FollowToolbar && _toolbarRect.Width > 0)
            {
                x = (int)(_toolbarRect.X + (_toolbarRect.Width - width) / 2);
                y = (int)_toolbarRect.Y;
            }
            else
            {
                x = monitor.rcWork.Left + (monitor.rcWork.Right - monitor.rcWork.Left - width) / 2;
                y = monitor.rcWork.Top + (monitor.rcWork.Bottom - monitor.rcWork.Top - height) / 2;
            }
            x = Ui.Clamp(x, monitor.rcWork.Left + WorkAreaMargin, monitor.rcWork.Right - WorkAreaMargin - width);
            y = Ui.Clamp(y, monitor.rcWork.Top + WorkAreaMargin, monitor.rcWork.Bottom - WorkAreaMargin - height);
            PlaceWindow(x, y, width, height);
            Logger.Debug("result window placed at " + x + "," + y + " size " + width + "x" + height
                + " (follow=" + _settings.FollowToolbar + ")");
        }

        public void FollowToolbar(Rect toolbarRect)
        {
            if (!IsVisible || !_settings.FollowToolbar) return;
            _toolbarRect = toolbarRect;
            Rect current = PhysicalRect;
            if (current.Width <= 0) return;
            int x = (int)(toolbarRect.X + (toolbarRect.Width - current.Width) / 2);
            int y = (int)toolbarRect.Y;
            Native.MONITORINFO monitor = Native.GetMonitorInfoForPoint((int)toolbarRect.X, (int)toolbarRect.Y);
            x = Ui.Clamp(x, monitor.rcWork.Left + WorkAreaMargin, monitor.rcWork.Right - WorkAreaMargin - (int)current.Width);
            y = Ui.Clamp(y, monitor.rcWork.Top + WorkAreaMargin, monitor.rcWork.Bottom - WorkAreaMargin - (int)current.Height);
            PlaceWindow(x, y, 0, 0);
        }

        private void PlaceWindow(int x, int y, int width, int height)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            double dpi = Native.GetDpiScaleForPoint(x, y);
            if (dpi <= 0) dpi = 1.0;
            Left = x / dpi;
            Top = y / dpi;
            if (width > 0 && height > 0)
            {
                Width = width / dpi;
                Height = height / dpi;
            }
            uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
            if (width <= 0 || height <= 0) flags |= Native.SWP_NOSIZE;
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, flags);
        }

        // ---------------------------------------------------------------- resize

        private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try
            {
                _resizing = true;
                _resizeStart = _grip.PointToScreen(e.GetPosition(_grip));
                Native.RECT rect;
                if (Native.TryGetWindowRect(new WindowInteropHelper(this).Handle, out rect))
                {
                    _resizeStartW = rect.Right - rect.Left;
                    _resizeStartH = rect.Bottom - rect.Top;
                    _resizeStartX = rect.Left;
                    _resizeStartY = rect.Top;
                }
                _grip.CaptureMouse();
                e.Handled = true;
            }
            catch (Exception error)
            {
                _resizing = false;
                Logger.Error("result window resize failed: " + error);
            }
        }

        private void OnGripMouseMove(object sender, MouseEventArgs e)
        {
            if (!_resizing) return;
            try
            {
                Point current = _grip.PointToScreen(e.GetPosition(_grip));
                int width = _resizeStartW + (int)(current.X - _resizeStart.X);
                int height = _resizeStartH + (int)(current.Y - _resizeStart.Y);
                double dpi = Native.GetDpiScaleForPoint(_resizeStartX, _resizeStartY);
                if (dpi <= 0) dpi = 1.0;
                int minW = (int)Math.Round(MinWidthDip * dpi);
                int minH = (int)Math.Round(MinHeightDip * dpi);
                if (width < minW) width = minW;
                if (height < minH) height = minH;
                Width = width / dpi;
                Height = height / dpi;
            }
            catch (Exception error)
            {
                Logger.Error("result window resize move failed: " + error);
            }
        }

        private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_resizing) return;
            _resizing = false;
            try { _grip.ReleaseMouseCapture(); }
            catch { }
            if (_settings.RememberSize && SizeChangedByUser != null) SizeChangedByUser(ActualWidth, ActualHeight);
        }

        private void OnNavigate(string url)
        {
            try
            {
                Logger.Info("opening link: " + url);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                Logger.Warn("failed to open link '" + url + "': " + error.Message);
            }
        }
    }
}
