// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KineForge.CreatorSuite
{
    /// <summary>Small JSON reader/writer: objects are Dictionary&lt;string, object&gt; (insertion order kept), arrays List&lt;object&gt;, numbers double.</summary>
    public static class Json
    {
        public sealed class Obj : Dictionary<string, object>
        {
            public readonly List<string> Order = new List<string>();
            public new object this[string k]
            {
                get { TryGetValue(k, out var v); return v; }
                set { if (!ContainsKey(k)) Order.Add(k); base[k] = value; }
            }
            public new bool Remove(string k) { Order.Remove(k); return base.Remove(k); }
        }

        public static string Write(object v, bool indent = true)
        {
            var sb = new StringBuilder();
            WriteValue(sb, v, indent, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, bool indent, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case Obj o:
                    sb.Append('{');
                    for (int i = 0; i < o.Order.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Newline(sb, indent, depth + 1);
                        WriteString(sb, o.Order[i]);
                        sb.Append(indent ? ": " : ":");
                        WriteValue(sb, o[o.Order[i]], indent, depth + 1);
                    }
                    if (o.Order.Count > 0) Newline(sb, indent, depth);
                    sb.Append('}');
                    break;
                case System.Collections.IList l:
                    sb.Append('[');
                    for (int i = 0; i < l.Count; i++)
                    {
                        if (i > 0) sb.Append(indent ? ", " : ",");
                        WriteValue(sb, l[i], indent, depth + 1);
                    }
                    sb.Append(']');
                    break;
                case float f: WriteNumber(sb, f); break;
                case double d: WriteNumber(sb, d); break;
                case int n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case long n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                default: WriteString(sb, v.ToString()); break;
            }
        }

        private static void WriteNumber(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
            sb.Append(Math.Round(d, 5).ToString("R", CultureInfo.InvariantCulture));
        }

        private static void Newline(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append('\n').Append(' ', depth * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static object Parse(string text)
        {
            int i = 0;
            var v = ParseValue(text, ref i);
            Skip(text, ref i);
            if (i != text.Length) throw new FormatException("Unexpected text after JSON value at " + i);
            return v;
        }

        private static void Skip(string t, ref int i) { while (i < t.Length && char.IsWhiteSpace(t[i])) i++; }

        private static object ParseValue(string t, ref int i)
        {
            Skip(t, ref i);
            if (i >= t.Length) throw new FormatException("Unexpected end of JSON");
            char c = t[i];
            if (c == '{')
            {
                var o = new Obj(); i++;
                Skip(t, ref i);
                if (i < t.Length && t[i] == '}') { i++; return o; }
                while (true)
                {
                    Skip(t, ref i);
                    if (i >= t.Length || t[i] != '"') throw new FormatException("Expected a property name at " + i);
                    string k = ParseString(t, ref i);
                    Skip(t, ref i);
                    if (i >= t.Length || t[i] != ':') throw new FormatException("Expected ':' at " + i);
                    i++;
                    o[k] = ParseValue(t, ref i);
                    Skip(t, ref i);
                    if (i < t.Length && t[i] == ',') { i++; continue; }
                    if (i < t.Length && t[i] == '}') { i++; return o; }
                    throw new FormatException("Expected ',' or '}' at " + i);
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++;
                Skip(t, ref i);
                if (i < t.Length && t[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(ParseValue(t, ref i));
                    Skip(t, ref i);
                    if (i < t.Length && t[i] == ',') { i++; continue; }
                    if (i < t.Length && t[i] == ']') { i++; return l; }
                    throw new FormatException("Expected ',' or ']' at " + i);
                }
            }
            if (c == '"') return ParseString(t, ref i);
            if (t.Length - i >= 4 && string.CompareOrdinal(t, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (t.Length - i >= 5 && string.CompareOrdinal(t, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (t.Length - i >= 4 && string.CompareOrdinal(t, i, "null", 0, 4) == 0) { i += 4; return null; }
            int start = i;
            while (i < t.Length && "+-0123456789.eE".IndexOf(t[i]) >= 0) i++;
            if (start == i) throw new FormatException("Unexpected character '" + c + "' at " + i);
            return double.Parse(t.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static string ParseString(string t, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < t.Length)
            {
                char c = t[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= t.Length) break;
                char e = t[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > t.Length) throw new FormatException("Bad escape");
                        sb.Append((char)Convert.ToInt32(t.Substring(i, 4), 16)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("Unterminated string");
        }

        public static double? Num(object o, string key) => o is Obj d && d[key] is double v ? v : (double?)null;
        public static string Str(object o, string key) => o is Obj d ? d[key] as string : null;
    }
}
