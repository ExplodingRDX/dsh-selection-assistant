// Log sink: every entry goes to the local helper.log and to the parent process over IPC.
using System;
using System.IO;
using System.Text;

namespace SelectionHelper
{
    internal static class Logger
    {
        private const long MaxBytes = 256 * 1024;
        private const int KeepBytes = 96 * 1024;
        private static readonly object Gate = new object();
        private static Ipc _ipc;
        private static string _path;
        private static bool _fileReady;

        public static void Init(Ipc ipc)
        {
            _ipc = ipc;
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = Path.Combine(root, "DSH", "selection-assistant");
                Directory.CreateDirectory(dir);
                _path = Path.Combine(dir, "helper.log");
                _fileReady = true;
            }
            catch (Exception error)
            {
                _fileReady = false;
                _path = null;
                try { if (_ipc != null) _ipc.Log("warn", "file logging unavailable: " + error.Message); }
                catch { }
            }
        }

        public static void Debug(string message) { Write("debug", message); }
        public static void Info(string message) { Write("info", message); }
        public static void Warn(string message) { Write("warn", message); }
        public static void Error(string message) { Write("error", message); }

        public static void Write(string level, string message)
        {
            try { WriteFileOnly(level, message); }
            catch { }
            try { if (_ipc != null) _ipc.Log(level, message); }
            catch { }
        }

        public static void WriteFileOnly(string level, string message)
        {
            if (!_fileReady || _path == null) return;
            lock (Gate)
            {
                try
                {
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + message + Environment.NewLine;
                    FileInfo info = new FileInfo(_path);
                    if (info.Exists && info.Length > MaxBytes) Truncate();
                    File.AppendAllText(_path, line, new UTF8Encoding(false));
                }
                catch (Exception error)
                {
                    if (_fileReady)
                    {
                        _fileReady = false;
                        try { if (_ipc != null) _ipc.Log("warn", "helper.log write failed (" + _path + "): " + error.Message); }
                        catch { }
                    }
                }
            }
        }

        private static void Truncate()
        {
            try
            {
                byte[] all = File.ReadAllBytes(_path);
                int keep = all.Length > KeepBytes ? KeepBytes : all.Length;
                int start = all.Length - keep;
                // Align to the start of a line so the kept tail is readable.
                while (start < all.Length && all[start] != (byte)'\n') start++;
                if (start < all.Length) start++;
                var head = new UTF8Encoding(false).GetBytes("--- log truncated at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ---" + Environment.NewLine);
                using (var stream = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                {
                    stream.Write(head, 0, head.Length);
                    if (start < all.Length) stream.Write(all, start, all.Length - start);
                }
            }
            catch { }
        }
    }
}
