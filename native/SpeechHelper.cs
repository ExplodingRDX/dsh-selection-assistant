// Text-to-speech helper. Isolated in its own class so a missing System.Speech assembly only fails here.
using System;
using System.Collections.ObjectModel;
using System.Speech.Synthesis;

namespace SelectionHelper
{
    internal static class SpeechHelper
    {
        private static SpeechSynthesizer _synth;

        public static bool TryInit()
        {
            try
            {
                var synth = new SpeechSynthesizer();
                ReadOnlyCollection<InstalledVoice> voices = synth.GetInstalledVoices();
                if (voices == null || voices.Count == 0)
                {
                    synth.Dispose();
                    return false;
                }
                _synth = synth;
                return true;
            }
            catch (Exception error)
            {
                Logger.Debug("speech synthesis unavailable: " + error);
                _synth = null;
                return false;
            }
        }

        public static void Speak(string text)
        {
            if (_synth == null || string.IsNullOrEmpty(text)) return;
            try
            {
                _synth.SpeakAsyncCancelAll();
                _synth.SpeakAsync(text);
            }
            catch (Exception error)
            {
                Logger.Warn("speech failed: " + error.Message);
            }
        }

        public static void Stop()
        {
            if (_synth == null) return;
            try { _synth.SpeakAsyncCancelAll(); }
            catch { }
        }

        public static void Shutdown()
        {
            if (_synth == null) return;
            try
            {
                _synth.SpeakAsyncCancelAll();
                _synth.Dispose();
            }
            catch { }
            _synth = null;
        }
    }
}
