// Entry point and message dispatch: wires IPC, hooks, the toolbar and the result window together.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SelectionHelper
{
    internal sealed class PendingSelection
    {
        public string Text;
        public string App;
        public int StartX;
        public int StartY;
        public int EndX;
        public int EndY;
        public int SelectionTop;
        public int SelectionBottom;
    }

    /// <summary>The action behind one result window, kept so that window can regenerate its own answer.</summary>
    internal sealed class ResultContext
    {
        public ActionItem Action;
        public string Text = string.Empty;
        public string App = string.Empty;
        public string RequestId = string.Empty;
        public int AnchorX;
        public int AnchorY;
        public Rect ToolbarRect;
    }

    internal static class ShortcutParser
    {
        public static bool TryParse(string shortcut, out uint modifiers, out uint virtualKey, out string error)
        {
            modifiers = 0;
            virtualKey = 0;
            error = null;
            if (string.IsNullOrEmpty(shortcut))
            {
                error = "empty shortcut";
                return false;
            }
            string main = null;
            string[] parts = shortcut.Split('+');
            foreach (string part in parts)
            {
                string token = part.Trim();
                if (token.Length == 0) continue;
                string lower = token.ToLowerInvariant();
                if (lower == "ctrl" || lower == "control") modifiers |= Native.MOD_CONTROL;
                else if (lower == "alt") modifiers |= Native.MOD_ALT;
                else if (lower == "shift") modifiers |= Native.MOD_SHIFT;
                else if (lower == "win" || lower == "meta" || lower == "super") modifiers |= Native.MOD_WIN;
                else if (main == null) main = token;
                else
                {
                    error = "unexpected token '" + token + "'";
                    return false;
                }
            }
            if (main == null)
            {
                error = "no main key";
                return false;
            }
            if (main.Length == 1)
            {
                char c = char.ToUpperInvariant(main[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    virtualKey = c;
                    return true;
                }
                error = "unsupported key '" + main + "'";
                return false;
            }
            string key = main.ToLowerInvariant();
            if (key == "space") { virtualKey = 0x20; return true; }
            if (key == "enter" || key == "return") { virtualKey = 0x0D; return true; }
            if (key.Length >= 2 && key[0] == 'f')
            {
                int number;
                if (int.TryParse(key.Substring(1), out number) && number >= 1 && number <= 12)
                {
                    virtualKey = (uint)(0x70 + number - 1);
                    return true;
                }
            }
            error = "unsupported key '" + main + "'";
            return false;
        }
    }

    internal sealed class HelperApp
    {
        private const string Version = "1.0.0";
        private const int HotkeyId = 0x5A11;
        private const int PendingMs = 5000;
        private const int RegenerateDelayMs = 200;

        private static readonly Regex UrlRegex = new Regex(@"^[a-zA-Z][a-zA-Z0-9+.-]*://");
        private static readonly Regex WindowsPathRegex = new Regex(@"^[a-zA-Z]:[/\\]");
        private static readonly Regex UnixPathRegex = new Regex(@"^/[^/]");

        private readonly Ipc _ipc;
        private readonly Dispatcher _dispatcher;
        private readonly int _selfPid;

        private Settings _settings = new Settings();
        private SelectionCapture _capture;
        private ToolbarWindow _toolbar;
        private ResultWindow _result;
        // Pinned result windows stay open and keep their answer, so a new AI action opens another window
        // instead of overwriting them. Unpinned windows are scratch space and get reused.
        private readonly List<ResultWindow> _resultWindows = new List<ResultWindow>();
        private readonly Dictionary<string, ResultWindow> _windowsByRequest = new Dictionary<string, ResultWindow>();
        private readonly Dictionary<ResultWindow, ResultContext> _resultContexts = new Dictionary<ResultWindow, ResultContext>();
        private HwndSource _messageWindow;
        private HwndSourceHook _messageHook;
        private bool _hotkeyRegistered;
        private PendingSelection _pending;
        private DispatcherTimer _pendingTimer;

        private int _lastAnchorX;
        private int _lastAnchorY;
        private IntPtr _toolbarForeground = IntPtr.Zero;
        private DispatcherTimer _foregroundTimer;
        private bool _stopping;

        public HelperApp(Ipc ipc, Dispatcher dispatcher)
        {
            _ipc = ipc;
            _dispatcher = dispatcher;
            _selfPid = Process.GetCurrentProcess().Id;
        }

        public void Start()
        {
            _toolbar = new ToolbarWindow();
            _result = CreateResultWindow();
            _toolbar.ActionClicked += OnToolbarAction;
            _toolbar.DragMoved += delegate
            {
                if (_result != null && _result.IsVisible) _result.FollowToolbar(_toolbar.PhysicalRect);
            };

            _capture = new SelectionCapture(_dispatcher);
            _capture.IsOwnWindowPoint = IsOwnWindowPoint;
            _capture.GestureEnded += OnGestureEnded;
            _capture.MouseDown += OnMouseDown;
            _capture.MouseWheel += OnMouseWheel;
            _capture.KeyDown += OnKeyDown;
            _capture.ForegroundChanged += OnForegroundChanged;
            _capture.CtrlLongPress += OnCtrlLongPress;
            _capture.Install();

            _pendingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PendingMs) };
            _pendingTimer.Tick += delegate
            {
                _pendingTimer.Stop();
                if (_pending != null)
                {
                    Logger.Debug("pending selection expired after " + PendingMs + " ms");
                    _pending = null;
                }
            };

            CreateMessageWindow();
            UpdateHotkey();

            var ready = Json.New("ready");
            ready["version"] = Version;
            ready["pid"] = _selfPid;
            _ipc.Send(ready);
            Logger.Info("selection helper " + Version + " ready (pid " + _selfPid + ")");
        }

        public void Stop()
        {
            if (_stopping) return;
            _stopping = true;
            try { if (_capture != null) _capture.Dispose(); }
            catch { }
            try
            {
                if (_hotkeyRegistered && _messageWindow != null)
                {
                    Native.UnregisterHotKey(_messageWindow.Handle, HotkeyId);
                    _hotkeyRegistered = false;
                }
            }
            catch { }
            try { if (_toolbar != null) _toolbar.HideToolbar(); }
            catch { }
            try
            {
                foreach (ResultWindow window in _resultWindows)
                {
                    window.AllowClose();
                    window.CloseResult();
                }
            }
            catch { }
            try { SpeechHelper.Shutdown(); }
            catch { }
            try
            {
                if (_messageWindow != null)
                {
                    if (_messageHook != null) _messageWindow.RemoveHook(_messageHook);
                    _messageWindow.Dispose();
                    _messageWindow = null;
                }
            }
            catch { }
            try { if (_toolbar != null) _toolbar.Close(); }
            catch { }
            foreach (ResultWindow window in _resultWindows)
            {
                try { window.Close(); }
                catch { }
            }
        }

        /// <summary>Creates a result window wired to this helper's events (one per pinned answer, plus scratch).</summary>
        private ResultWindow CreateResultWindow()
        {
            var window = new ResultWindow();
            window.ApplySettings(_settings);
            window.CancelRequested += delegate(string requestId) { SendCancel(requestId); };
            window.RegenerateRequested += delegate { OnRegenerateRequested(window); };
            window.SizeChangedByUser += delegate(double width, double height) { SendWindowSize(width, height); };
            window.LostFocusHideToolbar += delegate { HideToolbar("result window lost focus"); };
            _resultWindows.Add(window);
            return window;
        }

        public void Shutdown()
        {
            Stop();
            try { Application.Current.Shutdown(); }
            catch { }
            // Hard fallback so a stubborn window can never keep the helper alive after stdin EOF.
            var watchdog = new Thread((ThreadStart)delegate
            {
                try { Thread.Sleep(1200); }
                catch { }
                Environment.Exit(0);
            });
            watchdog.IsBackground = true;
            watchdog.Name = "shutdown-watchdog";
            watchdog.Start();
        }

        public void OnStdinClosed()
        {
            Logger.Info("stdin closed; shutting down");
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, (Delegate)(Action)delegate { Shutdown(); });
            }
            catch
            {
                Environment.Exit(0);
            }
        }

        // ------------------------------------------------------------ messages

        public void HandleMessage(Dictionary<string, object> message)
        {
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, (Delegate)(Action)delegate
                {
                    try { Dispatch(message); }
                    catch (Exception error) { Logger.Error("failed to handle message: " + error); }
                });
            }
            catch (Exception error)
            {
                Logger.Error("failed to post message to the UI thread: " + error);
            }
        }

        private void Dispatch(Dictionary<string, object> message)
        {
            string type = Json.Str(message, "type", string.Empty);
            switch (type)
            {
                case "settings":
                    ApplySettings(message);
                    break;
                case "result":
                    OnResultMessage(message);
                    break;
                case "show":
                    OnShowMessage(message);
                    break;
                case "hide":
                    HideToolbar("hide command");
                    break;
                case "ping":
                {
                    var pong = Json.New("pong");
                    object id;
                    pong["id"] = message.TryGetValue("id", out id) ? id : null;
                    _ipc.Send(pong);
                    break;
                }
                case "quit":
                    Logger.Info("quit command received");
                    Shutdown();
                    break;
                default:
                    Logger.Warn("unknown message type '" + type + "'");
                    break;
            }
        }

        private void ApplySettings(Dictionary<string, object> message)
        {
            Settings next = Settings.FromMessage(message);
            string oldMode = _settings.TriggerMode;
            string oldShortcut = _settings.Shortcut;
            _settings = next;

            _toolbar.Rebuild(_settings);
            foreach (ResultWindow window in _resultWindows) window.ApplySettings(_settings);

            if (!_settings.Enabled)
            {
                HideToolbar("disabled by settings");
                foreach (ResultWindow window in _resultWindows) window.CloseResult();
                ClearPending("disabled by settings");
            }
            if (oldMode != _settings.TriggerMode)
            {
                ClearPending("trigger mode changed");
                UpdateHotkey();
            }
            else if (oldShortcut != _settings.Shortcut || (!_hotkeyRegistered && _settings.TriggerMode == "shortcut"))
            {
                UpdateHotkey();
            }

            Logger.Info("settings applied: enabled=" + _settings.Enabled
                + " trigger=" + _settings.TriggerMode
                + " shortcut='" + _settings.Shortcut + "'"
                + " compact=" + _settings.Compact
                + " theme=" + _settings.Theme
                + " actions=" + _settings.Actions.Count
                + " opacity=" + _settings.Opacity
                + " size=" + _settings.WindowWidth + "x" + _settings.WindowHeight);
        }

        private void OnResultMessage(Dictionary<string, object> message)
        {
            string requestId = Json.Str(message, "requestId", string.Empty);
            ResultWindow window;
            if (requestId.Length == 0 || !_windowsByRequest.TryGetValue(requestId, out window))
            {
                Logger.Debug("ignored result for unknown request '" + requestId + "'");
                return;
            }
            string eventName = Json.Str(message, "event", string.Empty);
            switch (eventName)
            {
                case "start":
                    window.OnStart();
                    break;
                case "delta":
                    window.OnDelta(Json.Str(message, "text", string.Empty));
                    break;
                case "done":
                    window.OnDone(Json.Str(message, "text", null));
                    break;
                case "error":
                    window.OnError(Json.Str(message, "message", "unknown error"));
                    break;
                case "abort":
                    window.OnAbort();
                    break;
                default:
                    Logger.Warn("unknown result event '" + eventName + "'");
                    break;
            }
        }

        private void OnShowMessage(Dictionary<string, object> message)
        {
            string text = Json.Str(message, "text", string.Empty);
            double x = Json.Num(message, "x", double.NaN);
            double y = Json.Num(message, "y", double.NaN);
            int px;
            int py;
            if (double.IsNaN(x) || double.IsNaN(y))
            {
                Native.POINT point;
                if (!Native.GetCursorPos(out point)) point = new Native.POINT { X = 200, Y = 200 };
                px = point.X;
                py = point.Y;
            }
            else
            {
                px = (int)x;
                py = (int)y;
            }
            string app = Native.GetForegroundProcessName();
            _toolbar.HideToolbar();
            ShowToolbar(text, app, px, py, py, py);
            Logger.Debug("show command: toolbar at " + px + "," + py + " for app '" + app + "'");
        }

        // -------------------------------------------------------------- triggers

        private void OnGestureEnded(int startX, int startY, int endX, int endY, bool textCursor)
        {
            if (!_settings.Enabled)
            {
                Logger.Debug("gesture ignored: helper is disabled");
                return;
            }
            if (_toolbar.IsShowing)
            {
                Logger.Debug("gesture ignored: toolbar is already visible");
                return;
            }
            string app = Native.GetForegroundProcessName();
            if (!_settings.IsAppAllowed(app))
            {
                Logger.Debug("gesture ignored: app '" + app + "' is filtered out");
                return;
            }

            _capture.BeginCapture(startX, startY, endX, endY, textCursor, app, delegate(CaptureResult result)
            {
                if (string.IsNullOrEmpty(result.Text))
                {
                    Logger.Debug("no selected text; nothing to show");
                    return;
                }
                if (_toolbar.IsShowing)
                {
                    Logger.Debug("capture discarded: toolbar is already visible");
                    return;
                }
                SendSelection(result.Text, app, result.Method);

                int selectionTop;
                int selectionBottom;
                if (result.HasRect && !result.Rect.IsEmpty)
                {
                    selectionTop = (int)result.Rect.Top;
                    selectionBottom = (int)result.Rect.Bottom;
                }
                else
                {
                    selectionTop = Math.Min(startY, endY);
                    selectionBottom = Math.Max(startY, endY);
                }

                if (_settings.TriggerMode == "selected")
                {
                    ShowToolbar(result.Text, app, endX, endY, selectionTop, selectionBottom);
                }
                else
                {
                    var pending = new PendingSelection
                    {
                        Text = result.Text,
                        App = app,
                        StartX = startX,
                        StartY = startY,
                        EndX = endX,
                        EndY = endY,
                        SelectionTop = selectionTop,
                        SelectionBottom = selectionBottom
                    };
                    _pending = pending;
                    _pendingTimer.Stop();
                    _pendingTimer.Start();
                    Logger.Debug("pending selection stored (" + result.Text.Length + " chars, mode " + _settings.TriggerMode + ")");
                }
            });
        }

        private void FirePending(string trigger)
        {
            PendingSelection pending = _pending;
            if (pending == null) return;
            _pending = null;
            _pendingTimer.Stop();
            Logger.Debug("pending selection fired by " + trigger);
            ShowToolbar(pending.Text, pending.App, pending.EndX, pending.EndY, pending.SelectionTop, pending.SelectionBottom);
        }

        private void ClearPending(string reason)
        {
            if (_pending == null) return;
            _pending = null;
            _pendingTimer.Stop();
            Logger.Debug("pending selection cancelled: " + reason);
        }

        private void OnCtrlLongPress()
        {
            if (_settings.TriggerMode != "ctrlkey") return;
            if (_pending == null)
            {
                Logger.Debug("ctrl long press ignored: no pending selection");
                return;
            }
            FirePending("ctrl long press");
        }

        private void OnHotkey()
        {
            if (_settings.TriggerMode != "shortcut") return;
            if (_pending == null)
            {
                Logger.Debug("hotkey ignored: no pending selection");
                return;
            }
            FirePending("hotkey");
        }

        private void OnMouseDown(int x, int y, bool insideOwnWindow)
        {
            if (!insideOwnWindow) HideToolbar("mouse press outside the toolbar");
            ClearPending("mouse press");
        }

        private void OnMouseWheel()
        {
            HideToolbar("mouse wheel");
            ClearPending("mouse wheel");
        }

        private void OnKeyDown(int vk)
        {
            if (Native.IsShiftKey(vk) || Native.IsAltKey(vk)) return;
            if (Native.IsControlKey(vk) && _settings.TriggerMode == "ctrlkey") return;

            // The result window shortcuts are handled here because an active IME turns letter keys into
            // Key.ImeProcessed before WPF ever sees them.
            ResultWindow focused = ResultWindowAtForeground();
            if (focused != null && !Native.IsKeyDown(Native.VK_CONTROL) && !Native.IsKeyDown(Native.VK_SHIFT) && !Native.IsKeyDown(Native.VK_MENU))
            {
                if (vk == Native.VK_ESCAPE) { focused.HandleShortcut("esc"); return; }
                if (vk == Native.VK_C) { focused.HandleShortcut("c"); return; }
                if (vk == Native.VK_R) { focused.HandleShortcut("r"); return; }
            }
            HideToolbar(vk == Native.VK_ESCAPE ? "Esc" : "key press");
        }

        /// <summary>The visible result window that currently owns the foreground, if any.</summary>
        private ResultWindow ResultWindowAtForeground()
        {
            try
            {
                IntPtr foreground = Native.GetForegroundWindow();
                if (foreground == IntPtr.Zero) return null;
                foreach (ResultWindow window in _resultWindows)
                {
                    if (window.IsVisible && window.Handle == foreground) return window;
                }
            }
            catch { }
            return null;
        }

        private void OnForegroundChanged()
        {
            try
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == (uint)_selfPid) return;
                if (hwnd == _toolbarForeground) return;
                // Overlays, IME helper windows and clicks on our own WS_EX_NOACTIVATE toolbar can raise this
                // event for a few milliseconds. Only hide once the foreground has settled on another window.
                if (_foregroundTimer == null)
                {
                    _foregroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    _foregroundTimer.Tick += delegate { OnForegroundSettled(); };
                }
                _foregroundTimer.Stop();
                _foregroundTimer.Start();
            }
            catch { }
        }

        private void OnForegroundSettled()
        {
            _foregroundTimer.Stop();
            try
            {
                IntPtr current = Native.GetForegroundWindow();
                if (current == IntPtr.Zero) return;
                if (current == _toolbarForeground) return;
                uint pid;
                Native.GetWindowThreadProcessId(current, out pid);
                if (pid == (uint)_selfPid) return;
                HideToolbar("foreground window changed (pid " + pid + ")");
            }
            catch { }
        }

        // -------------------------------------------------------------- actions

        private void ShowToolbar(string text, string app, int anchorX, int anchorY, int selectionTop, int selectionBottom)
        {
            _lastAnchorX = anchorX;
            _lastAnchorY = anchorY;
            _toolbarForeground = Native.GetForegroundWindow();
            _toolbar.ShowAt(text, app, anchorX, anchorY, selectionTop, selectionBottom);
        }

        private void HideToolbar(string reason)
        {
            if (_toolbar == null || !_toolbar.IsShowing) return;
            Logger.Debug("toolbar hidden: " + reason);
            _toolbar.HideToolbar();
        }

        private void OnToolbarAction(ActionItem item, string text, string app)
        {
            switch (item.Kind)
            {
                case "ai":
                    RunAiAction(item, text, app);
                    break;
                case "search":
                    RunSearch(text);
                    break;
                case "quote":
                    RunQuote(text, app);
                    break;
                default:
                    Logger.Warn("unsupported action kind '" + item.Kind + "'");
                    break;
            }
        }

        /// <summary>
        /// Picks the window a new AI action should use: the latest result window while it is not pinned,
        /// otherwise any unpinned scratch window, otherwise a fresh window so pinned answers stay put.
        /// </summary>
        private ResultWindow ChooseResultWindow()
        {
            if (_result != null && !_result.IsPinned) return _result;
            foreach (ResultWindow window in _resultWindows)
            {
                if (!window.IsPinned) return window;
            }
            return CreateResultWindow();
        }

        private void RunAiAction(ActionItem item, string text, string app)
        {
            if (item == null) return;
            Rect toolbarRect = _toolbar.PhysicalRect;
            RunAiAction(item, text, app, ChooseResultWindow(), _lastAnchorX, _lastAnchorY, toolbarRect);
        }

        /// <summary>Starts one model request for one specific result window.</summary>
        private void RunAiAction(ActionItem item, string text, string app, ResultWindow target, int anchorX, int anchorY, Rect toolbarRect)
        {
            if (item == null || target == null) return;
            // A request still streaming into this window is abandoned: its late chunks must not reach the new answer.
            ResultContext previous;
            if (_resultContexts.TryGetValue(target, out previous) && previous.RequestId.Length > 0)
            {
                _windowsByRequest.Remove(previous.RequestId);
                if (target.IsStreaming) SendCancel(previous.RequestId);
            }
            string requestId = Guid.NewGuid().ToString("D");
            var context = new ResultContext
            {
                Action = item,
                Text = text ?? string.Empty,
                App = app ?? string.Empty,
                RequestId = requestId,
                AnchorX = anchorX,
                AnchorY = anchorY,
                ToolbarRect = toolbarRect
            };
            _resultContexts[target] = context;
            _windowsByRequest[requestId] = target;
            _result = target;
            int pinnedVisible = 0;
            foreach (ResultWindow window in _resultWindows)
            {
                if (window.IsVisible && window.IsPinned) pinnedVisible++;
            }
            Logger.Debug("AI action " + item.Id + " -> window #" + _resultWindows.IndexOf(target) + " (windows=" + _resultWindows.Count + ", pinned visible=" + pinnedVisible + ")");
            SendAction(requestId, item, context.Text, context.App);
            _toolbar.HideToolbar();
            target.OpenFor(item.Name, requestId, context.Text, context.App, toolbarRect, anchorX, anchorY);
            // A pinned window is topmost; keep the newly opened answer visible above it until the user moves on.
            if (!target.IsPinned)
            {
                foreach (ResultWindow window in _resultWindows)
                {
                    if (!ReferenceEquals(window, target) && window.IsVisible && window.IsPinned)
                    {
                        target.RaiseAbovePinned();
                        break;
                    }
                }
            }
        }

        private void OnRegenerateRequested(ResultWindow window)
        {
            if (window == null) return;
            ResultContext context;
            if (!_resultContexts.TryGetValue(window, out context) || context.Action == null)
            {
                Logger.Warn("regenerate ignored: no previous action for this window");
                return;
            }
            if (window.IsStreaming)
            {
                SendCancel(context.RequestId);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RegenerateDelayMs) };
                timer.Tick += delegate
                {
                    timer.Stop();
                    if (!window.IsVisible) return; // the window was closed while the cancel settled
                    RunAiAction(context.Action, context.Text, context.App, window, context.AnchorX, context.AnchorY, context.ToolbarRect);
                };
                timer.Start();
                return;
            }
            RunAiAction(context.Action, context.Text, context.App, window, context.AnchorX, context.AnchorY, context.ToolbarRect);
        }

        private void RunSearch(string text)
        {
            string query = (text ?? string.Empty).Trim();
            string url;
            if (IsUrlOrPath(query))
            {
                url = query;
            }
            else
            {
                string template = _settings.SearchEngine ?? string.Empty;
                int bar = template.IndexOf('|');
                string urlTemplate = bar >= 0 ? template.Substring(bar + 1) : template;
                if (urlTemplate.Length == 0)
                {
                    Logger.Warn("search engine template is empty; nothing opened");
                    _toolbar.HideToolbar();
                    return;
                }
                url = urlTemplate.Replace("{{queryString}}", Uri.EscapeDataString(query));
            }
            Logger.Info("search url: " + url);
            // ShellExecute can block (protocol handlers, "pick an app" dialogs), so never run it on the UI thread.
            string target = url;
            var worker = new Thread((ThreadStart)delegate
            {
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch (Exception error) { Logger.Error("failed to open the search url: " + error.Message); }
            });
            worker.IsBackground = true;
            worker.Name = "open-search-url";
            worker.Start();
            _toolbar.HideToolbar();
        }

        private static bool IsUrlOrPath(string text)
        {
            if (text.Length == 0) return false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c)) return false;
            }
            return UrlRegex.IsMatch(text) || WindowsPathRegex.IsMatch(text) || UnixPathRegex.IsMatch(text);
        }

        private void RunQuote(string text, string app)
        {
            var message = Json.New("quote");
            message["requestId"] = Guid.NewGuid().ToString("D");
            message["text"] = text;
            message["app"] = app;
            _ipc.Send(message);
            _toolbar.HideToolbar();
            // Enumerating processes and calling SetForegroundWindow can take a moment; keep the UI thread free.
            var worker = new Thread((ThreadStart)delegate
            {
                try { BringHostToFront(); }
                catch (Exception error) { Logger.Error("failed to focus the host window: " + error); }
            });
            worker.IsBackground = true;
            worker.Name = "focus-host";
            worker.Start();
        }

        private void BringHostToFront()
        {
            string name = _settings.HostProcessName ?? string.Empty;
            if (name.Length == 0)
            {
                Logger.Warn("hostProcessName is empty; cannot focus the host window");
                return;
            }
            try
            {
                string lookup = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring(0, name.Length - 4)
                    : name;
                IntPtr target = IntPtr.Zero;
                foreach (Process process in Process.GetProcessesByName(lookup))
                {
                    try
                    {
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            target = process.MainWindowHandle;
                            break;
                        }
                    }
                    catch { }
                }
                if (target == IntPtr.Zero)
                {
                    foreach (Process process in Process.GetProcesses())
                    {
                        try
                        {
                            if (process.ProcessName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0
                                && process.MainWindowHandle != IntPtr.Zero)
                            {
                                target = process.MainWindowHandle;
                                break;
                            }
                        }
                        catch { }
                    }
                }
                if (target == IntPtr.Zero)
                {
                    Logger.Warn("no main window found for host process '" + name + "'");
                    return;
                }
                bool focused = Native.ForceForeground(target);
                Logger.Debug("host window brought to front: " + focused);
            }
            catch (Exception error)
            {
                Logger.Error("failed to focus the host window: " + error);
            }
        }

        // ------------------------------------------------------------- plumbing

        private bool IsOwnWindowPoint(int x, int y)
        {
            try
            {
                if (_toolbar != null && _toolbar.IsPointInside(x, y)) return true;
                foreach (ResultWindow window in _resultWindows)
                {
                    if (window.IsPointInside(x, y)) return true;
                }
            }
            catch { }
            return false;
        }

        private void CreateMessageWindow()
        {
            var parameters = new HwndSourceParameters("DshSelectionHelperMessageWindow");
            parameters.ParentWindow = Native.HWND_MESSAGE;
            parameters.Width = 0;
            parameters.Height = 0;
            parameters.WindowStyle = 0;
            _messageWindow = new HwndSource(parameters);
            _messageHook = MessageHook;
            _messageWindow.AddHook(_messageHook);
        }

        private IntPtr MessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                try { OnHotkey(); }
                catch (Exception error) { Logger.Error("hotkey handling failed: " + error); }
            }
            return IntPtr.Zero;
        }

        private void UpdateHotkey()
        {
            if (_messageWindow == null) return;
            IntPtr hwnd = _messageWindow.Handle;
            if (_hotkeyRegistered)
            {
                try { Native.UnregisterHotKey(hwnd, HotkeyId); }
                catch { }
                _hotkeyRegistered = false;
            }
            if (_settings.TriggerMode != "shortcut")
            {
                // 不使用快捷键：上报「无错误」，让 Host 清掉之前的注册失败提示。
                ReportHotkey(true, string.Empty, string.Empty);
                return;
            }
            if (string.IsNullOrEmpty(_settings.Shortcut))
            {
                Logger.Warn("triggerMode is 'shortcut' but no shortcut is configured");
                ReportHotkey(true, string.Empty, string.Empty);
                return;
            }
            uint modifiers;
            uint virtualKey;
            string error;
            if (!ShortcutParser.TryParse(_settings.Shortcut, out modifiers, out virtualKey, out error))
            {
                Logger.Warn("cannot parse shortcut '" + _settings.Shortcut + "': " + error);
                ReportHotkey(false, _settings.Shortcut, "无法解析快捷键「" + _settings.Shortcut + "」");
                return;
            }
            if (Native.RegisterHotKey(hwnd, HotkeyId, modifiers | Native.MOD_NOREPEAT, virtualKey))
            {
                _hotkeyRegistered = true;
                Logger.Info("registered global hotkey " + _settings.Shortcut);
                ReportHotkey(true, _settings.Shortcut, string.Empty);
            }
            else
            {
                int code = Marshal.GetLastWin32Error();
                Logger.Warn("RegisterHotKey failed for '" + _settings.Shortcut + "', error " + code);
                // 1409 = ERROR_HOTKEY_ALREADY_REGISTERED：被别的程序占用是最常见的原因。
                ReportHotkey(false, _settings.Shortcut, "系统错误码 " + code
                    + (code == 1409 ? "，该快捷键可能已被其他程序占用" : string.Empty));
            }
        }

        /// <summary>Report the global hotkey registration result to the Host (new "hotkey" message).</summary>
        private void ReportHotkey(bool ok, string shortcut, string message)
        {
            var report = Json.New("hotkey");
            report["ok"] = ok;
            report["shortcut"] = shortcut ?? string.Empty;
            report["message"] = message ?? string.Empty;
            _ipc.Send(report);
        }

        private void SendSelection(string text, string app, string method)
        {
            var message = Json.New("selection");
            message["text"] = text;
            message["app"] = app;
            message["method"] = method;
            _ipc.Send(message);
            Logger.Debug("selection captured via " + method + " (" + text.Length + " chars) in '" + app + "'");
        }

        private void SendAction(string requestId, ActionItem item, string text, string app)
        {
            var message = Json.New("action");
            message["requestId"] = requestId;
            message["actionId"] = item.Id;
            message["text"] = text;
            message["app"] = app;
            _ipc.Send(message);
        }

        private void SendCancel(string requestId)
        {
            if (string.IsNullOrEmpty(requestId)) return;
            var message = Json.New("cancel");
            message["requestId"] = requestId;
            _ipc.Send(message);
            Logger.Debug("cancel sent for request " + requestId);
        }

        private void SendWindowSize(double width, double height)
        {
            var message = Json.New("window-size");
            message["width"] = Math.Round(width);
            message["height"] = Math.Round(height);
            _ipc.Send(message);
            Logger.Debug("window-size reported: " + Math.Round(width) + "x" + Math.Round(height));
        }
    }

    internal static class Program
    {
        private const string MutexName = @"Local\DshSelectionAssistantHelper";

        [STAThread]
        private static void Main(string[] args)
        {
            Native.EnableDpiAwareness();

            bool createdNew = true;
            Mutex mutex = null;
            try { mutex = new Mutex(true, MutexName, out createdNew); }
            catch { createdNew = true; }
            if (!createdNew)
            {
                try { Logger.WriteFileOnly("warn", "another helper instance is already running; exiting"); }
                catch { }
                return;
            }

            HelperApp helper = null;
            try
            {
                var application = new Application();
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                application.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                {
                    try { Logger.Error("dispatcher exception: " + e.Exception); }
                    catch { }
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    try { Logger.Error("unhandled exception: " + e.ExceptionObject); }
                    catch { }
                };

                Ipc ipc = new Ipc(
                    delegate(Dictionary<string, object> message)
                    {
                        if (helper != null) helper.HandleMessage(message);
                    },
                    delegate
                    {
                        if (helper != null) helper.OnStdinClosed();
                        else Environment.Exit(0);
                    });
                Logger.Init(ipc);
                ClipboardWriter.Start(application.Dispatcher);
                helper = new HelperApp(ipc, application.Dispatcher);
                ipc.Start();
                helper.Start();
                application.Run();
            }
            catch (Exception error)
            {
                try { Logger.Error("fatal error: " + error); }
                catch { }
            }
            finally
            {
                try { if (helper != null) helper.Stop(); }
                catch { }
                try { if (mutex != null) mutex.ReleaseMutex(); }
                catch { }
            }
            Environment.Exit(0);
        }
    }
}
