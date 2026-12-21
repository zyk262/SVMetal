using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SVMetalManager.Services
{
    public static class JsonHelper
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        }

        public static Dictionary<string, object> ParseDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var raw = CreateSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (raw == null) return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            return new Dictionary<string, object>(raw, StringComparer.OrdinalIgnoreCase);
        }

        public static Dictionary<string, object> ReadDictFile(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            string text = File.ReadAllText(path, Encoding.UTF8);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            return ParseDict(text);
        }

        public static string SerializePretty(object obj)
        {
            var sb = new StringBuilder();
            WriteValue(sb, obj, 0);
            sb.Append("\r\n");
            return sb.ToString();
        }

        public static void WriteJsonFile(string path, object obj)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, SerializePretty(obj), Utf8NoBom);
        }

        public static string GetStr(Dictionary<string, object> d, string key, string def = "")
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null) return Convert.ToString(v, CultureInfo.InvariantCulture);
            return def;
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool def = false)
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null)
            {
                if (v is bool b) return b;
                if (bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out bool parsed)) return parsed;
            }
            return def;
        }

        public static int GetInt(Dictionary<string, object> d, string key, int def = 0)
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null)
            {
                if (v is int i) return i;
                if (v is long l) return (int)l;
                if (v is double db) return (int)Math.Round(db);
                if (int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out int p)) return p;
            }
            return def;
        }

        public static long GetLong(Dictionary<string, object> d, string key, long def = 0)
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null)
            {
                if (v is long l) return l;
                if (v is int i) return i;
                if (v is double db) return (long)Math.Round(db);
                if (long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out long p)) return p;
            }
            return def;
        }

        public static double GetDouble(Dictionary<string, object> d, string key, double def = 0.0)
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null)
            {
                if (v is double db) return db;
                if (v is decimal dm) return (double)dm;
                if (v is int i) return i;
                if (v is long l) return l;
                if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out double p)) return p;
            }
            return def;
        }

        public static double? GetNullableDouble(Dictionary<string, object> d, string key)
        {
            if (d != null && d.TryGetValue(key, out object v) && v != null)
                return GetDouble(d, key, 0.0);
            return null;
        }

        public static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            var list = new List<string>();
            if (d != null && d.TryGetValue(key, out object v) && v is IEnumerable en && !(v is string))
            {
                foreach (var item in en)
                {
                    if (item != null)
                    {
                        var s = Convert.ToString(item, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                    }
                }
            }
            return list;
        }

        public static Dictionary<string, object> GetSubDict(Dictionary<string, object> d, string key)
        {
            if (d != null && d.TryGetValue(key, out object v) && v is Dictionary<string, object> sub)
                return new Dictionary<string, object>(sub, StringComparer.OrdinalIgnoreCase);
            return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        private static void WriteIndent(StringBuilder sb, int indent)
        {
            for (int i = 0; i < indent; i++) sb.Append("  ");
        }

        private static void WriteEscaped(StringBuilder sb, string s)
        {
            sb.Append('"');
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
                        if (c < 0x20) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private static void WriteValue(StringBuilder sb, object val, int indent)
        {
            if (val == null) { sb.Append("null"); return; }
            if (val is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (val is string s) { WriteEscaped(sb, s); return; }
            if (val is int || val is long || val is uint || val is ulong || val is short || val is byte)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is double d)
            {
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("G", CultureInfo.InvariantCulture));
                return;
            }
            if (val is float f)
            {
                sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("G", CultureInfo.InvariantCulture));
                return;
            }
            if (val is IDictionary dict)
            {
                sb.Append('{');
                int count = 0;
                foreach (DictionaryEntry de in dict)
                {
                    if (count > 0) sb.Append(',');
                    sb.Append("\r\n");
                    WriteIndent(sb, indent + 1);
                    WriteEscaped(sb, Convert.ToString(de.Key, CultureInfo.InvariantCulture));
                    sb.Append(": ");
                    WriteValue(sb, de.Value, indent + 1);
                    count++;
                }
                if (count > 0) { sb.Append("\r\n"); WriteIndent(sb, indent); }
                sb.Append('}');
                return;
            }
            if (val is IEnumerable en)
            {
                sb.Append('[');
                int count = 0;
                foreach (var item in en)
                {
                    if (count > 0) sb.Append(',');
                    sb.Append("\r\n");
                    WriteIndent(sb, indent + 1);
                    WriteValue(sb, item, indent + 1);
                    count++;
                }
                if (count > 0) { sb.Append("\r\n"); WriteIndent(sb, indent); }
                sb.Append(']');
                return;
            }
            WriteEscaped(sb, Convert.ToString(val, CultureInfo.InvariantCulture));
        }
    }
}
