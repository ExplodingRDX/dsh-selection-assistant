// JSON-lines transport between the DSH Host plugin (parent) and this helper (child) over stdin/stdout.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SelectionHelper
{
    internal sealed class Ipc
    {
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 100 };
        private readonly StreamWriter _output;
        private readonly object _gate = new object();
        private readonly Action<Dictionary<string, object>> _handler;
        private readonly Action _onClosed;
        private Thread _reader;

        public Ipc(Action<Dictionary<string, object>> handler, Action onClosed)
        {
            _handler = handler;
            _onClosed = onClosed;
            _output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        }

        public void Start()
        {
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "ipc-reader" };
            _reader.Start();
        }

        private void ReadLoop()
        {
            try
            {
                var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
                string line;
                while ((line = input.ReadLine()) != null)
                {
                    if (line.Trim().Length == 0) continue;
                    Dictionary<string, object> message = null;
                    try
                    {
                        message = _serializer.Deserialize<Dictionary<string, object>>(line);
                    }
                    catch (Exception error)
                    {
                        Logger.Warn("malformed message: " + error.Message);
                        continue;
                    }
                    if (message == null) continue;
                    try { _handler(message); }
                    catch (Exception error) { Logger.Error("message handler failed: " + error); }
                }
            }
            catch (Exception error)
            {
                Logger.Error("ipc reader stopped: " + error);
            }
            try { _onClosed(); }
            catch { }
        }

        public void Send(Dictionary<string, object> message)
        {
            string json;
            try { json = _serializer.Serialize(message); }
            catch (Exception error)
            {
                Logger.WriteFileOnly("error", "failed to serialize message: " + error.Message);
                return;
            }
            lock (_gate)
            {
                try
                {
                    _output.Write(json);
                    _output.Write('\n');
                    _output.Flush();
                }
                catch
                {
                    // The parent is gone; the reader thread will notice through EOF.
                }
            }
        }

        public void Log(string level, string message)
        {
            Send(new Dictionary<string, object>
            {
                { "type", "log" },
                { "level", level },
                { "message", message }
            });
        }
    }
}
