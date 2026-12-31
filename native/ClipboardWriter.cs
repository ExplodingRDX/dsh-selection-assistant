// Asynchronous plain-text clipboard writes on a dedicated thread.
// The UI thread never touches the clipboard here: WPF's Clipboard.SetText retries for about a second
// per call while another process holds the clipboard, so a click on "copy" used to freeze the toolbar
// (and the low-level input hooks) for several seconds.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace SelectionHelper
{
    internal sealed class ClipboardWriteRequest
    {
        public string Text;
        public Action<bool> Completed;
        public DispatcherTimer Watchdog;
        /// <summary>0 = pending, 1 = reported. Guards against the worker and the watchdog both reporting.</summary>
        public int State;
    }

    internal static class ClipboardWriter
    {
        /// <summary>How long to wait for another process to release the clipboard (30 x 40 ms).</summary>
        private const int OpenAttempts = 30;
        private const int OpenRetryMs = 40;
        /// <summary>A write that has not reported by then is shown as failed; the UI never waits longer.</summary>
        private const int TimeoutMs = 5000;

        private static readonly object Gate = new object();
        private static readonly Queue<ClipboardWriteRequest> Pending = new Queue<ClipboardWriteRequest>();
        private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        private static Dispatcher _dispatcher;
        private static Thread _worker;

        public static void Start(Dispatcher dispatcher)
        {
            if (_worker != null) return;
            _dispatcher = dispatcher;
            _worker = new Thread(Run) { IsBackground = true, Name = "clipboard-writer" };
            _worker.Start();
        }

        /// <summary>Queue a plain-text clipboard write; <paramref name="completed"/> always runs once on the UI thread.</summary>
        public static void Write(string text, Action<bool> completed)
        {
            if (completed == null) return;
            if (_dispatcher == null)
            {
                completed(false);
                return;
            }
            var request = new ClipboardWriteRequest { Text = text ?? string.Empty, Completed = completed };
            var watchdog = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(TimeoutMs) };
            watchdog.Tick += delegate
            {
                watchdog.Stop();
                Logger.Warn("clipboard write timed out after " + TimeoutMs + " ms");
                Report(request, false);
            };
            request.Watchdog = watchdog;
            lock (Gate) { Pending.Enqueue(request); }
            watchdog.Start();
            Wake.Set();
        }

        private static void Report(ClipboardWriteRequest request, bool ok)
        {
            if (Interlocked.CompareExchange(ref request.State, 1, 0) != 0) return;
            if (request.Watchdog != null) request.Watchdog.Stop();
            try { request.Completed(ok); }
            catch (Exception error) { Logger.Error("clipboard write callback failed: " + error); }
        }

        private static void Run()
        {
            for (;;)
            {
                ClipboardWriteRequest request = null;
                lock (Gate)
                {
                    if (Pending.Count > 0) request = Pending.Dequeue();
                }
                if (request == null)
                {
                    Wake.WaitOne();
                    continue;
                }
                if (Volatile.Read(ref request.State) != 0) continue; // already reported by the watchdog
                bool ok = WriteText(request.Text);
                try
                {
                    _dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate { Report(request, ok); });
                }
                catch { }
            }
        }

        /// <summary>Raw Win32 write: no OLE round-trips, no verification reads, a bounded wait for the clipboard.</summary>
        private static bool WriteText(string text)
        {
            bool opened = false;
            for (int attempt = 0; attempt < OpenAttempts && !opened; attempt++)
            {
                opened = Native.OpenClipboard(IntPtr.Zero);
                if (!opened) Thread.Sleep(OpenRetryMs);
            }
            if (!opened) return false;
            try
            {
                if (!Native.EmptyClipboard()) return false;
                if (text.Length == 0) return true;
                IntPtr memory = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (UIntPtr)((text.Length + 1) * 2));
                if (memory == IntPtr.Zero) return false;
                IntPtr buffer = Native.GlobalLock(memory);
                if (buffer == IntPtr.Zero)
                {
                    Native.GlobalFree(memory);
                    return false;
                }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, buffer, text.Length);
                    Marshal.WriteInt16(buffer, text.Length * 2, 0);
                }
                finally { Native.GlobalUnlock(memory); }
                if (Native.SetClipboardData(Native.CF_UNICODETEXT, memory) == IntPtr.Zero)
                {
                    Native.GlobalFree(memory);
                    return false;
                }
                return true;
            }
            catch (Exception error)
            {
                Logger.Error("clipboard write failed: " + error.Message);
                return false;
            }
            finally { Native.CloseClipboard(); }
        }
    }
}
