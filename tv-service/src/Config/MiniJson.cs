using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TizenHueSync.Config
{
    /// <summary>
    /// Zero-dependency, lightweight JSON parser and serializer for Tizen .NET (tizen60).
    /// Avoids out-of-band System.Text.Json and its transitive dependencies, keeping
    /// the TPK package tiny (~50 KB) and 100% native to Tizen 6.5 CoreCLR runtime.
    /// </summary>
    public static class MiniJson
    {
        public static object? Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int idx = 0;
            return ParseValue(json, ref idx);
        }

        public static ServiceBootstrapConfig ParseBootstrap(string json)
        {
            var cfg = new ServiceBootstrapConfig();
            if (Parse(json) is Dictionary<string, object?> dict)
            {
                if (dict.TryGetValue("tv_model", out var v) && v is string s) cfg.TvModel = s;
                if (dict.TryGetValue("control_ws_url", out v) && v is string ws) cfg.ControlWsUrl = ws;
                if (dict.TryGetValue("hyperhdr_host", out v) && v is string h) cfg.HyperHdrHost = h;
                if (dict.TryGetValue("hyperhdr_flatbuf_port", out v) && v != null) cfg.HyperHdrFlatBufPort = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("hyperhdr_priority", out v) && v != null) cfg.HyperHdrPriority = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("hyperhdr_origin", out v) && v is string o) cfg.HyperHdrOrigin = o;
                if (dict.TryGetValue("frame_width", out v) && v != null) cfg.FrameWidth = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("frame_height", out v) && v != null) cfg.FrameHeight = Convert.ToInt32(v, CultureInfo.InvariantCulture);
            }
            return cfg;
        }

        public static SyncConfig ParseSyncConfig(string json)
        {
            var cfg = new SyncConfig();
            object? parsed = Parse(json);
            if (parsed is Dictionary<string, object?> root)
            {
                // Check if wrapped in "config" property
                if (root.TryGetValue("config", out var cVal) && cVal is Dictionary<string, object?> cDict)
                {
                    root = cDict;
                }

                if (root.TryGetValue("enabled", out var v) && v is bool b) cfg.Enabled = b;
                if (root.TryGetValue("capture_backend", out v) && v is string cb) cfg.CaptureBackend = cb;
                if (root.TryGetValue("edge_mode", out v) && v is string em) cfg.EdgeMode = em;
                if (root.TryGetValue("brightness", out v) && v != null) cfg.Brightness = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (root.TryGetValue("gamma", out v) && v != null) cfg.Gamma = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (root.TryGetValue("black_crush_threshold", out v) && v != null) cfg.BlackCrushThreshold = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (root.TryGetValue("smoothing_ms", out v) && v != null) cfg.SmoothingMs = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                if (root.TryGetValue("auto_release_on_standby", out v) && v is bool ar) cfg.AutoReleaseOnStandby = ar;

                if (root.TryGetValue("edge_distribution", out v) && v is Dictionary<string, object?> ed)
                {
                    if (ed.TryGetValue("left", out var ev) && ev != null) cfg.EdgeDistribution.Left = Convert.ToInt32(ev, CultureInfo.InvariantCulture);
                    if (ed.TryGetValue("top", out ev) && ev != null) cfg.EdgeDistribution.Top = Convert.ToInt32(ev, CultureInfo.InvariantCulture);
                    if (ed.TryGetValue("right", out ev) && ev != null) cfg.EdgeDistribution.Right = Convert.ToInt32(ev, CultureInfo.InvariantCulture);
                    if (ed.TryGetValue("bottom", out ev) && ev != null) cfg.EdgeDistribution.Bottom = Convert.ToInt32(ev, CultureInfo.InvariantCulture);
                }

                if (root.TryGetValue("edge_inset_percent", out v) && v is Dictionary<string, object?> ei)
                {
                    if (ei.TryGetValue("horizontal", out var iv) && iv != null) cfg.EdgeInsetPercent.Horizontal = Convert.ToInt32(iv, CultureInfo.InvariantCulture);
                    if (ei.TryGetValue("vertical", out iv) && iv != null) cfg.EdgeInsetPercent.Vertical = Convert.ToInt32(iv, CultureInfo.InvariantCulture);
                }

                if (root.TryGetValue("custom_points", out v) && v is List<object?> cplist)
                {
                    cfg.CustomPoints = new List<CustomPointConfig>();
                    foreach (var item in cplist)
                    {
                        if (item is Dictionary<string, object?> pd)
                        {
                            var pt = new CustomPointConfig();
                            if (pd.TryGetValue("x", out var pv) && pv != null) pt.X = Convert.ToDouble(pv, CultureInfo.InvariantCulture);
                            if (pd.TryGetValue("y", out pv) && pv != null) pt.Y = Convert.ToDouble(pv, CultureInfo.InvariantCulture);
                            if (pd.TryGetValue("weight", out pv) && pv != null) pt.Weight = Convert.ToDouble(pv, CultureInfo.InvariantCulture);
                            cfg.CustomPoints.Add(pt);
                        }
                    }
                }
            }
            return cfg;
        }

        public static string SerializeTelemetry(TelemetrySnapshot snap)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"type\":\"telemetry\",\"payload\":{");
            sb.Append("\"tv_model\":\"").Append(Escape(snap.TvModel)).Append("\",");
            sb.Append("\"tv_power_state\":\"").Append(Escape(snap.TvPowerState)).Append("\",");
            sb.Append("\"active_capture_backend\":\"").Append(Escape(snap.ActiveCaptureBackend)).Append("\",");
            sb.Append("\"actual_fps\":").Append(snap.ActualFps.ToString("F1", CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"total_sample_points\":").Append(snap.TotalSamplePoints).Append(',');
            sb.Append("\"last_rc\":").Append(snap.LastRc).Append(',');
            sb.Append("\"last_error\":").Append(snap.LastError != null ? "\"" + Escape(snap.LastError) + "\"" : "null").Append(',');
            sb.Append("\"hyperhdr_flatbuf_connected\":").Append(snap.HyperHdrFlatBufConnected ? "true" : "false");
            sb.Append("}}");
            return sb.ToString();
        }

        public static string SerializePowerState(string state)
        {
            return "{\"type\":\"power_state\",\"state\":\"" + Escape(state) + "\"}";
        }

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.AppendFormat("\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static object? ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;

            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' || c == 'f') return ParseBool(s, ref i);
            if (c == 'n') return ParseNull(s, ref i);
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);

            return null;
        }

        private static Dictionary<string, object?> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            i++; // skip '{'
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return dict; }

            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != '"') break;
                string key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object? val = ParseValue(s, ref i);
                dict[key] = val;

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
                else if (i < s.Length && s[i] == '}') { i++; break; }
                else break;
            }
            return dict;
        }

        private static List<object?> ParseArray(string s, ref int i)
        {
            var list = new List<object?>();
            i++; // skip '['
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }

            while (i < s.Length)
            {
                object? val = ParseValue(s, ref i);
                list.Add(val);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
                else if (i < s.Length && s[i] == ']') { i++; break; }
                else break;
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            i++; // skip '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                string hex = s.Substring(i, 4);
                                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                {
                                    sb.Append((char)code);
                                }
                                i += 4;
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool ParseBool(string s, ref int i)
        {
            if (s.IndexOf("true", i, StringComparison.OrdinalIgnoreCase) == i)
            {
                i += 4;
                return true;
            }
            if (s.IndexOf("false", i, StringComparison.OrdinalIgnoreCase) == i)
            {
                i += 5;
                return false;
            }
            return false;
        }

        private static object? ParseNull(string s, ref int i)
        {
            if (s.IndexOf("null", i, StringComparison.OrdinalIgnoreCase) == i)
            {
                i += 4;
            }
            return null;
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && s[i] == '-') i++;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-'))
            {
                i++;
            }
            string numStr = s.Substring(start, i - start);
            if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double result))
            {
                return result;
            }
            return 0.0;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }
    }
}
