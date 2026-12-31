// Settings snapshot (read-only for the helper) plus small helpers for the loosely typed JSON dictionaries.
using System;
using System.Collections;
using System.Collections.Generic;

namespace SelectionHelper
{
    internal static class Json
    {
        public static string Str(Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            return v.ToString();
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            string s = v.ToString();
            if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return false;
            double n;
            if (double.TryParse(s, out n)) return n != 0;
            return fallback;
        }

        public static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            if (v is double) return (double)v;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            if (v is decimal) return (double)(decimal)v;
            double n;
            if (double.TryParse(v.ToString(), out n)) return n;
            return fallback;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            var result = new List<object>();
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return result;
            var list = v as IEnumerable;
            if (list == null || v is string) return result;
            foreach (object item in list) result.Add(item);
            return result;
        }

        public static Dictionary<string, object> New(string type)
        {
            var d = new Dictionary<string, object>();
            d["type"] = type;
            return d;
        }
    }

    internal sealed class ActionItem
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string Icon = string.Empty;
        public string Kind = "ai";

        public static ActionItem From(object raw)
        {
            var d = raw as Dictionary<string, object>;
            if (d == null) return null;
            var item = new ActionItem();
            item.Id = Json.Str(d, "id", string.Empty);
            item.Name = Json.Str(d, "name", item.Id);
            item.Icon = Json.Str(d, "icon", string.Empty);
            item.Kind = Json.Str(d, "kind", "ai");
            if (item.Id.Length == 0) return null;
            return item;
        }
    }

    internal sealed class Settings
    {
        public bool Enabled = true;
        public string TriggerMode = "selected";
        public string Shortcut = string.Empty;
        public bool Compact;
        public bool FollowToolbar = true;
        public bool RememberSize = true;
        public bool AutoClose;
        public bool AutoPin;
        public double Opacity = 1.0;
        public double WindowWidth = 500;
        public double WindowHeight = 400;
        public string Theme = "system";
        public string FilterMode = "default";
        public List<string> FilterList = new List<string>();
        public List<ActionItem> Actions = new List<ActionItem>();
        public string SearchEngine = "Google|https://www.google.com/search?q={{queryString}}";
        public string HostProcessName = "DeepSeek Harness";
        public bool Debug;

        public static Settings FromMessage(Dictionary<string, object> message)
        {
            var s = new Settings();
            var d = Json.Obj(message, "settings");
            if (d == null) return s;

            s.Enabled = Json.Bool(d, "enabled", true);
            s.TriggerMode = Json.Str(d, "triggerMode", "selected");
            s.Shortcut = Json.Str(d, "shortcut", string.Empty);
            s.Compact = Json.Bool(d, "compact", false);
            s.FollowToolbar = Json.Bool(d, "followToolbar", true);
            s.RememberSize = Json.Bool(d, "rememberSize", true);
            s.AutoClose = Json.Bool(d, "autoClose", false);
            s.AutoPin = Json.Bool(d, "autoPin", false);
            s.Opacity = Clamp(Json.Num(d, "opacity", 1.0), 0.2, 1.0);
            s.WindowWidth = Json.Num(d, "windowWidth", 500);
            s.WindowHeight = Json.Num(d, "windowHeight", 400);
            if (s.WindowWidth < 300) s.WindowWidth = 300;
            if (s.WindowHeight < 200) s.WindowHeight = 200;
            s.Theme = Json.Str(d, "theme", "system");
            s.FilterMode = Json.Str(d, "filterMode", "default");
            s.SearchEngine = Json.Str(d, "searchEngine", s.SearchEngine);
            s.HostProcessName = Json.Str(d, "hostProcessName", s.HostProcessName);
            s.Debug = Json.Bool(d, "debug", false);

            s.FilterList = new List<string>();
            foreach (object raw in Json.Arr(d, "filterList"))
            {
                if (raw == null) continue;
                string item = raw.ToString().Trim().ToLowerInvariant();
                if (item.Length > 0) s.FilterList.Add(item);
            }

            s.Actions = new List<ActionItem>();
            foreach (object raw in Json.Arr(d, "actions"))
            {
                ActionItem item = ActionItem.From(raw);
                if (item != null) s.Actions.Add(item);
            }
            return s;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        /// <summary>Whether the given foreground application may be captured.</summary>
        public bool IsAppAllowed(string programName)
        {
            if (string.IsNullOrEmpty(programName)) return true;
            string lower = programName.ToLowerInvariant();

            foreach (string terminal in AppFilter.Terminals)
            {
                if (lower == terminal) return false;
            }
            if (TriggerMode == "selected")
            {
                foreach (string blocked in AppFilter.DefaultExcludedApps)
                {
                    if (lower == blocked) return false;
                }
            }
            if (FilterMode == "whitelist")
            {
                foreach (string item in FilterList)
                {
                    if (lower.Contains(item)) return true;
                }
                return false;
            }
            if (FilterMode == "blacklist")
            {
                foreach (string item in FilterList)
                {
                    if (lower.Contains(item)) return false;
                }
                return true;
            }
            return true;
        }
    }

    internal static class AppFilter
    {
        /// <summary>Terminals never receive a synthesized Ctrl+C, in any mode.</summary>
        public static readonly string[] Terminals =
        {
            "windowsterminal.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "conhost.exe",
            "mintty.exe", "hyper.exe", "alacritty.exe", "wezterm-gui.exe", "kitty.exe"
        };

        /// <summary>
        /// Default exclusions for the "selected" trigger mode: apps where dragging usually selects an
        /// object or region instead of text, such as screenshot / recording tools, office suites,
        /// image / video / audio editors, 3D / CAD software, File Explorer and Remote Desktop.
        /// </summary>
        public static readonly string[] DefaultExcludedApps =
        {
            // Screenshot and screen-recording tools
            "snippingtool.exe", "screenclippinghost.exe", "snipaste.exe", "pixpin.exe", "sharex.exe", "obs64.exe",
            // Spreadsheets and presentations
            "excel.exe", "powerpnt.exe",
            // Image, video and audio editors
            "photoshop.exe", "illustrator.exe", "afterfx.exe", "adobe premiere pro.exe", "adobe audition.exe",
            // 3D modelling and CAD
            "blender.exe", "3dsmax.exe", "maya.exe", "acad.exe", "sldworks.exe",
            // File manager and Remote Desktop
            "explorer.exe", "mstsc.exe"
        };

        /// <summary>
        /// Apps that paint their own text-selection cursor instead of the system I-beam, so the cursor
        /// check cannot tell a text drag from any other drag. Acrobat is the main one; its PDF page view
        /// also exposes no TextPattern, so UI Automation cannot read the selection either.
        /// </summary>
        public static readonly string[] CustomTextCursorApps =
        {
            "acrobat.exe", "acrord32.exe", "acrord64.exe", "acrobatdc.exe"
        };

        public static bool UsesCustomTextCursor(string programName)
        {
            if (string.IsNullOrEmpty(programName)) return false;
            string lower = programName.ToLowerInvariant();
            foreach (string app in CustomTextCursorApps)
            {
                if (lower == app) return true;
            }
            return false;
        }
    }
}
