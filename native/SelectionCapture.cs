// Global low-level hooks, selection gesture detection and the two-stage text capture (UIA -> clipboard).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Threading;

namespace SelectionHelper
{
    internal sealed class CaptureResult
    {
        public string Text;
        public string Method;
        public bool HasRect;
        public Rect Rect;
    }

    internal sealed class SelectionCapture : IDisposable
    {
        private const int DragThreshold = 6;          // px
        private const int DoubleClickSlop = 4;        // px
        private const int UiaTimeoutMs = 400;
        private const int UiaPointTimeoutMs = 400;
        private const int UiaAncestorLevels = 24;
        private const int GestureMargin = 24;         // px, how far from the drag a selection may be
        private const int ClipboardTimeoutMs = 500;
        private const int ClipboardPollMs = 12;
        private const int ClipboardLockWaitMs = 1500;
        private const int CtrlHoldMs = 350;

        private static readonly object ClipboardGate = new object();

        private readonly Dispatcher _dispatcher;
        private readonly bool _allowInjected;
        private int _generation;

        private Native.HookProc _mouseProc;
        private Native.HookProc _keyboardProc;
        private Native.WinEventProc _winEventProc;
        private IntPtr _mouseHook;
        private IntPtr _keyboardHook;
        private IntPtr _winEventHook;
        private bool _installed;

        // Gesture state; only touched from the hook callbacks, which run on the UI thread.
        private bool _down;
        private bool _moved;
        private bool _suppress;
        private bool _haveLastUp;
        private bool _sawTextCursor;
        private int _downX;
        private int _downY;
        private int _lastUpX;
        private int _lastUpY;
        private uint _lastUpTime;

        private readonly Dictionary<int, bool> _ctrlDown = new Dictionary<int, bool>();
        private DispatcherTimer _ctrlTimer;
        private bool _ctrlFired;

        /// <summary>Returns true when the physical point belongs to one of our own windows.</summary>
        public Func<int, int, bool> IsOwnWindowPoint;

        public event Action<int, int, int, int, bool> GestureEnded;
        public event Action<int, int, bool> MouseDown;
        public event Action MouseWheel;
        public event Action<int> KeyDown;
        public event Action ForegroundChanged;
        public event Action CtrlLongPress;

        public SelectionCapture(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _allowInjected = string.Equals(Environment.GetEnvironmentVariable("DSH_SELECTION_HELPER_ALLOW_INJECTED"), "1", StringComparison.Ordinal);
        }

        public bool AllowInjected { get { return _allowInjected; } }

        public void Install()
        {
            if (_installed) return;
            IntPtr module = Native.GetModuleHandle(null);
            _mouseProc = MouseHookProc;
            _keyboardProc = KeyboardHookProc;
            _winEventProc = WinEventHookProc;

            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero) Logger.Error("SetWindowsHookEx(WH_MOUSE_LL) failed, error " + Marshal.GetLastWin32Error());
            _keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyboardProc, module, 0);
            if (_keyboardHook == IntPtr.Zero) Logger.Error("SetWindowsHookEx(WH_KEYBOARD_LL) failed, error " + Marshal.GetLastWin32Error());
            _winEventHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            if (_winEventHook == IntPtr.Zero) Logger.Error("SetWinEventHook(EVENT_SYSTEM_FOREGROUND) failed, error " + Marshal.GetLastWin32Error());

            _installed = true;
            if (_allowInjected) Logger.Warn("DSH_SELECTION_HELPER_ALLOW_INJECTED=1: injected input events are processed (test mode)");
        }

        public void Dispose()
        {
            try { if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook); }
            catch { }
            try { if (_keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyboardHook); }
            catch { }
            try { if (_winEventHook != IntPtr.Zero) Native.UnhookWinEvent(_winEventHook); }
            catch { }
            _mouseHook = IntPtr.Zero;
            _keyboardHook = IntPtr.Zero;
            _winEventHook = IntPtr.Zero;
            _installed = false;
        }

        // ---------------------------------------------------------------- hooks

        private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int message = wParam.ToInt32();
                    var data = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    if (_allowInjected || (data.flags & Native.LLMHF_INJECTED) == 0) HandleMouse(message, data);
                }
            }
            catch { }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int message = wParam.ToInt32();
                    var data = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    if (_allowInjected || (data.flags & Native.LLKHF_INJECTED) == 0)
                    {
                        int vk = (int)data.vkCode;
                        if (message == Native.WM_KEYDOWN || message == Native.WM_SYSKEYDOWN) HandleKeyDown(vk);
                        else if (message == Native.WM_KEYUP || message == Native.WM_SYSKEYUP) HandleKeyUp(vk);
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private void WinEventHookProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try { Post(delegate { if (ForegroundChanged != null) ForegroundChanged(); }); }
            catch { }
        }

        private void HandleMouse(int message, Native.MSLLHOOKSTRUCT data)
        {
            int x = data.pt.X;
            int y = data.pt.Y;
            switch (message)
            {
                case Native.WM_LBUTTONDOWN:
                {
                    bool inside = IsOwn(x, y);
                    if (inside)
                    {
                        _down = false;
                        _suppress = true;
                    }
                    else
                    {
                        _down = true;
                        _moved = false;
                        _suppress = false;
                        _sawTextCursor = Native.IsIBeamCursor();
                        _downX = x;
                        _downY = y;
                    }
                    Post(delegate { if (MouseDown != null) MouseDown(x, y, inside); });
                    break;
                }
                case Native.WM_MOUSEMOVE:
                    if (_down)
                    {
                        if (!_moved)
                        {
                            int dx = x - _downX;
                            int dy = y - _downY;
                            if (dx * dx + dy * dy >= DragThreshold * DragThreshold) _moved = true;
                        }
                        // The cursor can change to an arrow the moment the drag leaves the text, so remember
                        // that a text cursor was seen somewhere along the gesture.
                        if (!_sawTextCursor && Native.IsIBeamCursor()) _sawTextCursor = true;
                    }
                    break;
                case Native.WM_LBUTTONUP:
                {
                    bool wasDown = _down;
                    bool moved = _moved;
                    bool textCursor = _sawTextCursor || Native.IsIBeamCursor();
                    _down = false;
                    _sawTextCursor = false;
                    if (_suppress)
                    {
                        _suppress = false;
                        _haveLastUp = false;
                        break;
                    }
                    if (!wasDown) break;

                    bool gesture = moved || Native.IsKeyDown(Native.VK_SHIFT);
                    if (!gesture && _haveLastUp && data.time >= _lastUpTime
                        && data.time - _lastUpTime <= Native.GetDoubleClickTime())
                    {
                        int dx = x - _lastUpX;
                        int dy = y - _lastUpY;
                        if (dx * dx + dy * dy <= DoubleClickSlop * DoubleClickSlop) gesture = true;
                    }

                    _haveLastUp = true;
                    _lastUpX = x;
                    _lastUpY = y;
                    _lastUpTime = data.time;

                    if (gesture)
                    {
                        int startX = _downX;
                        int startY = _downY;
                        Post(delegate { if (GestureEnded != null) GestureEnded(startX, startY, x, y, textCursor); });
                    }
                    break;
                }
                case Native.WM_RBUTTONDOWN:
                case Native.WM_MBUTTONDOWN:
                    Post(delegate { if (MouseDown != null) MouseDown(x, y, IsOwn(x, y)); });
                    break;
                case Native.WM_MOUSEWHEEL:
                case Native.WM_MOUSEHWHEEL:
                    Post(delegate { if (MouseWheel != null) MouseWheel(); });
                    break;
            }
        }

        private void HandleKeyDown(int vk)
        {
            if (Native.IsControlKey(vk)) HandleCtrlDown(vk);
            Post(delegate { if (KeyDown != null) KeyDown(vk); });
        }

        private void HandleKeyUp(int vk)
        {
            if (Native.IsControlKey(vk)) HandleCtrlUp(vk);
        }

        private void HandleCtrlDown(int vk)
        {
            bool already;
            if (_ctrlDown.TryGetValue(vk, out already) && already) return; // auto-repeat
            bool anyBefore = AnyCtrlDown();
            _ctrlDown[vk] = true;
            if (!anyBefore)
            {
                _ctrlFired = false;
                StartCtrlTimer();
            }
        }

        private void HandleCtrlUp(int vk)
        {
            if (!_ctrlDown.ContainsKey(vk)) return;
            _ctrlDown[vk] = false;
            if (!AnyCtrlDown()) StopCtrlTimer();
        }

        private bool AnyCtrlDown()
        {
            foreach (KeyValuePair<int, bool> pair in _ctrlDown)
            {
                if (pair.Value) return true;
            }
            return false;
        }

        private void StartCtrlTimer()
        {
            if (_ctrlTimer == null)
            {
                _ctrlTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
                _ctrlTimer.Interval = TimeSpan.FromMilliseconds(CtrlHoldMs);
                _ctrlTimer.Tick += delegate { OnCtrlHoldTick(); };
            }
            _ctrlTimer.Stop();
            _ctrlTimer.Start();
        }

        private void StopCtrlTimer()
        {
            if (_ctrlTimer != null) _ctrlTimer.Stop();
            _ctrlFired = false;
        }

        private void OnCtrlHoldTick()
        {
            _ctrlTimer.Stop();
            if (_ctrlFired) return;
            if (!Native.IsKeyDown(Native.VK_CONTROL) && !Native.IsKeyDown(Native.VK_LCONTROL) && !Native.IsKeyDown(Native.VK_RCONTROL))
            {
                foreach (int key in new List<int>(_ctrlDown.Keys)) _ctrlDown[key] = false;
                _ctrlFired = false;
                return;
            }
            _ctrlFired = true;
            if (CtrlLongPress != null) CtrlLongPress();
        }

        private bool IsOwn(int x, int y)
        {
            Func<int, int, bool> probe = IsOwnWindowPoint;
            if (probe == null) return false;
            try { return probe(x, y); }
            catch { return false; }
        }

        private void Post(Action action)
        {
            try
            {
                Action guarded = delegate
                {
                    try { action(); }
                    catch (Exception error) { Logger.Error("hook event handler failed: " + error); }
                };
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, (Delegate)guarded);
            }
            catch { }
        }

        // -------------------------------------------------------------- capture

        /// <summary>
        /// Reads the selection the finished gesture produced. Only the newest gesture reports a result; an
        /// older one that is still running gives up so the toolbar never shows stale text.
        /// </summary>
        public void BeginCapture(int startX, int startY, int endX, int endY, bool textCursor, string app, Action<CaptureResult> completed)
        {
            int generation = Interlocked.Increment(ref _generation);
            var worker = new Thread((ThreadStart)delegate
            {
                var result = new CaptureResult();
                try
                {
                    if (!IsCurrent(generation)) return;
                    string text;
                    Rect? rect;
                    bool overTerminal;
                    if (TryUia(startX, startY, endX, endY, out text, out rect, out overTerminal))
                    {
                        result.Text = text;
                        result.Method = "uia";
                        result.HasRect = rect.HasValue;
                        if (rect.HasValue) result.Rect = rect.Value;
                    }
                    else
                    {
                        string copied;
                        if (overTerminal)
                        {
                            Logger.Debug("clipboard capture skipped: the gesture is over a terminal");
                        }
                        else if (IsCurrent(generation) && TryClipboard(textCursor, app, generation, out copied))
                        {
                            result.Text = copied;
                            result.Method = "clipboard";
                        }
                    }
                }
                catch (Exception error)
                {
                    Logger.Error("selection capture failed: " + error);
                }
                if (!IsCurrent(generation))
                {
                    Logger.Debug("capture superseded by a newer gesture");
                    return;
                }
                Post(delegate { completed(result); });
            });
            worker.IsBackground = true;
            worker.Name = "selection-capture";
            try { worker.SetApartmentState(ApartmentState.STA); }
            catch { }
            worker.Start();
        }

        private bool IsCurrent(int generation)
        {
            return Volatile.Read(ref _generation) == generation;
        }

        private static bool TryUia(int startX, int startY, int endX, int endY, out string text, out Rect? rect, out bool overTerminal)
        {
            text = null;
            rect = null;
            overTerminal = false;
            // Fast path: the focused control exposes its own selection (Word, Notepad, text boxes...).
            bool focusedTerminal;
            if (ProbeSelection(delegate { return AutomationElement.FocusedElement; }, false, startX, startY, endX, endY, UiaTimeoutMs, out text, out rect, out focusedTerminal))
            {
                overTerminal = focusedTerminal;
                return true;
            }
            // Chromium / Electron (VS Code forks such as Antigravity, browsers) keep the selection on the
            // element under the pointer or on the document node, not on the focused element.
            bool pointedTerminal;
            Rect? pointedRect;
            string pointedText;
            if (ProbeSelection(delegate { return AutomationElement.FromPoint(new Point(endX, endY)); }, true, startX, startY, endX, endY, UiaPointTimeoutMs, out pointedText, out pointedRect, out pointedTerminal))
            {
                text = pointedText;
                rect = pointedRect;
                overTerminal = focusedTerminal || pointedTerminal;
                return true;
            }
            overTerminal = focusedTerminal || pointedTerminal;
            Logger.Debug("UIA returned no selected text; falling back to the clipboard");
            return false;
        }

        /// <summary>
        /// Reads the selection of one element (and, when <paramref name="walkUp"/> is set, of its ancestors)
        /// on a worker thread, so a provider that never answers cannot stall the capture.
        /// </summary>
        private static bool ProbeSelection(Func<AutomationElement> target, bool walkUp, int startX, int startY, int endX, int endY, int timeoutMs, out string text, out Rect? rect, out bool overTerminal)
        {
            text = null;
            rect = null;
            overTerminal = false;
            string captured = null;
            Rect? capturedRect = null;
            bool terminal = false;
            var done = new ManualResetEvent(false);

            var worker = new Thread((ThreadStart)delegate
            {
                try
                {
                    AutomationElement element = target();
                    for (int level = 0; element != null && level <= UiaAncestorLevels; level++)
                    {
                        if (LooksLikeTerminal(element)) terminal = true;
                        string part;
                        Rect? partRect;
                        if (TryReadSelection(element, out part, out partRect) && !string.IsNullOrEmpty(part))
                        {
                            captured = part;
                            capturedRect = partRect;
                            return;
                        }
                        if (!walkUp) break;
                        element = TreeWalker.ControlViewWalker.GetParent(element);
                    }
                }
                catch { }
                finally
                {
                    try { done.Set(); }
                    catch { }
                }
            });
            worker.IsBackground = true;
            worker.Name = "selection-uia";
            try { worker.SetApartmentState(ApartmentState.MTA); }
            catch { }
            worker.Start();

            if (!done.WaitOne(timeoutMs))
            {
                Logger.Debug("UIA capture timed out after " + timeoutMs + " ms" + (walkUp ? " (element under the pointer)" : " (focused element)"));
                return false;
            }
            overTerminal = terminal;
            if (string.IsNullOrEmpty(captured)) return false;
            if (walkUp && !IsNearGesture(capturedRect, startX, startY, endX, endY))
            {
                // A document node can still hold a selection made somewhere else (an earlier drag in another
                // panel, say), so only trust one that is where this gesture happened.
                Logger.Debug("UIA selection is not where the gesture ended; ignoring it");
                return false;
            }
            text = captured;
            rect = capturedRect;
            return true;
        }

        private static bool TryReadSelection(AutomationElement element, out string text, out Rect? rect)
        {
            text = null;
            rect = null;
            object patternObject;
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out patternObject)) return false;
            var pattern = patternObject as TextPattern;
            if (pattern == null) return false;
            TextPatternRange[] ranges = pattern.GetSelection();
            if (ranges == null || ranges.Length == 0) return false;

            var builder = new StringBuilder();
            double left = double.MaxValue;
            double top = double.MaxValue;
            double right = double.MinValue;
            double bottom = double.MinValue;
            bool anyRect = false;
            foreach (TextPatternRange range in ranges)
            {
                if (range == null) continue;
                try
                {
                    string part = range.GetText(-1);
                    if (!string.IsNullOrEmpty(part)) builder.Append(part);
                }
                catch { }
                try
                {
                    Rect[] rects = range.GetBoundingRectangles();
                    if (rects == null) continue;
                    foreach (Rect candidate in rects)
                    {
                        if (candidate.IsEmpty || candidate.Width <= 0 || candidate.Height <= 0) continue;
                        anyRect = true;
                        if (candidate.Left < left) left = candidate.Left;
                        if (candidate.Top < top) top = candidate.Top;
                        if (candidate.Right > right) right = candidate.Right;
                        if (candidate.Bottom > bottom) bottom = candidate.Bottom;
                    }
                }
                catch { }
            }
            text = builder.ToString();
            if (anyRect) rect = new Rect(left, top, right - left, bottom - top);
            return true;
        }

        /// <summary>
        /// Whether a selection rectangle belongs to this gesture. A missing rectangle cannot be checked, so
        /// it is accepted; the gesture coordinates are then used to place the toolbar.
        /// </summary>
        private static bool IsNearGesture(Rect? selection, int startX, int startY, int endX, int endY)
        {
            if (!selection.HasValue || selection.Value.IsEmpty) return true;
            double left = Math.Min(startX, endX) - GestureMargin;
            double top = Math.Min(startY, endY) - GestureMargin;
            double right = Math.Max(startX, endX) + GestureMargin;
            double bottom = Math.Max(startY, endY) + GestureMargin;
            return new Rect(left, top, right - left, bottom - top).IntersectsWith(selection.Value);
        }

        /// <summary>
        /// Chromium exposes the DOM class as the automation class name, so an embedded terminal (xterm) is
        /// recognisable. Ctrl+C would interrupt whatever runs there, so the clipboard path must not fire.
        /// </summary>
        private static bool LooksLikeTerminal(AutomationElement element)
        {
            try
            {
                var info = element.Current;
                string className = info.ClassName ?? string.Empty;
                if (className.IndexOf("xterm", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                // A text node's name is its own text, which may well mention a terminal.
                if (info.ControlType == ControlType.Text || info.ControlType == ControlType.Document) return false;
                string name = info.Name ?? string.Empty;
                return name.IndexOf("terminal", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("终端", StringComparison.Ordinal) >= 0;
            }
            catch { return false; }
        }

        private bool TryClipboard(bool textCursor, string app, int generation, out string text)
        {
            text = null;
            // Synthesizing Ctrl+C is only safe where a text cursor was seen during the gesture: anywhere
            // else it could copy files or objects, or interrupt a command. Apps that draw their own text
            // cursor (Acrobat) never show the system I-beam, so for those the gesture itself is the signal:
            // pressing Ctrl+C with no selection there copies nothing.
            if (!textCursor && !Native.IsIBeamCursor() && !AppFilter.UsesCustomTextCursor(app))
            {
                Logger.Debug("clipboard capture skipped: no text cursor during the gesture (app '" + app + "')");
                return false;
            }
            bool acquired = false;
            try
            {
                acquired = Monitor.TryEnter(ClipboardGate, ClipboardLockWaitMs);
                if (!acquired)
                {
                    Logger.Debug("clipboard capture skipped: another capture is still running");
                    return false;
                }
                if (!IsCurrent(generation))
                {
                    Logger.Debug("clipboard capture skipped: a newer gesture started");
                    return false;
                }
                ClipboardSnapshot snapshot;
                string reason;
                if (!ClipboardUtil.Backup(out snapshot, out reason))
                {
                    Logger.Warn(reason);
                    return false;
                }

                uint before = Native.GetClipboardSequenceNumber();
                Native.SendCopy(Native.IsKeyDown(Native.VK_CONTROL));

                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < ClipboardTimeoutMs)
                {
                    Thread.Sleep(ClipboardPollMs);
                    if (Native.GetClipboardSequenceNumber() == before) continue;
                    string current = ClipboardUtil.TryGetText();
                    if (!string.IsNullOrEmpty(current))
                    {
                        text = current;
                        break;
                    }
                }

                string error;
                if (!ClipboardUtil.Restore(snapshot, out error)) Logger.Error("clipboard restore failed: " + error);
                if (text == null) Logger.Debug("clipboard capture found no new text within " + ClipboardTimeoutMs + " ms");
                return text != null;
            }
            finally
            {
                if (acquired) Monitor.Exit(ClipboardGate);
            }
        }
    }
}
