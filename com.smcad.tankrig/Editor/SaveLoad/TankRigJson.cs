using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TankRig.Editor.SaveLoad
{
    /// <summary>
    /// A small JSON reader / writer for the tank files (no package dependency). Objects are
    /// <see cref="Dictionary{TKey,TValue}"/> (string, object) that keep their key order, arrays are
    /// <see cref="List{T}"/> (object), numbers are double, plus string, bool and null.
    /// </summary>
    public static class TankRigJson
    {
        /// <summary>An object that keeps the order its keys were added in (so the files read top to bottom).</summary>
        public class Obj : Dictionary<string, object>
        {
            readonly List<string> order = new List<string>();
            public new object this[string key]
            {
                get => TryGetValue(key, out var v) ? v : null;
                set { if (!ContainsKey(key)) order.Add(key); base[key] = value; }
            }
            public new void Add(string key, object value) => this[key] = value;
            public new bool Remove(string key) { order.Remove(key); return base.Remove(key); }
            public IEnumerable<string> OrderedKeys => order;

            public string Str(string key, string fallback = null) => this[key] as string ?? fallback;
            public double Num(string key, double fallback = 0) => this[key] is double d ? d : fallback;
            public int Int(string key, int fallback = 0) => this[key] is double d ? (int)Math.Round(d) : fallback;
            public bool Bool(string key, bool fallback = false) => this[key] is bool b ? b : fallback;
            public Obj O(string key) => this[key] as Obj;
            public List<object> A(string key) => this[key] as List<object>;
        }

        // ------------------------------------------------------------------ write

        public static string Write(object value, bool pretty = true)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, pretty, 0);
            if (pretty) sb.Append('\n');
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, bool pretty, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case float f: WriteNumber(sb, f); break;
                case double d: WriteNumber(sb, d); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
                case uint u: sb.Append(u.ToString(CultureInfo.InvariantCulture)); break;
                case ulong ul: sb.Append(ul.ToString(CultureInfo.InvariantCulture)); break;
                case Obj o: WriteObject(sb, o.OrderedKeys, k => o[k], o.Count, pretty, depth); break;
                case IDictionary<string, object> d2: WriteObject(sb, d2.Keys, k => d2[k], d2.Count, pretty, depth); break;
                case System.Collections.IList list:
                {
                    if (list.Count == 0) { sb.Append("[]"); break; }
                    // short lists of numbers (vectors, colours) stay on one line
                    bool inline = !pretty || list.Count <= 4 && AllScalars(list);
                    sb.Append('[');
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (i > 0) sb.Append(inline && pretty ? ", " : ",");
                        if (!inline) NewLine(sb, depth + 1);
                        WriteValue(sb, list[i], pretty, depth + 1);
                    }
                    if (!inline) NewLine(sb, depth);
                    sb.Append(']');
                    break;
                }
                default: WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); break;
            }
        }

        static bool AllScalars(System.Collections.IList list)
        {
            foreach (var x in list) if (x is Obj || x is System.Collections.IList || x is IDictionary<string, object>) return false;
            return true;
        }

        static void WriteObject(StringBuilder sb, IEnumerable<string> keys, Func<string, object> get, int count, bool pretty, int depth)
        {
            if (count == 0) { sb.Append("{}"); return; }
            sb.Append('{');
            bool first = true;
            foreach (var k in keys)
            {
                if (!first) sb.Append(',');
                first = false;
                if (pretty) NewLine(sb, depth + 1);
                WriteString(sb, k);
                sb.Append(pretty ? ": " : ":");
                WriteValue(sb, get(k), pretty, depth + 1);
            }
            if (pretty) NewLine(sb, depth);
            sb.Append('}');
        }

        static void NewLine(StringBuilder sb, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        static void WriteNumber(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { WriteString(sb, d.ToString(CultureInfo.InvariantCulture)); return; }
            sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        static void WriteNumber(StringBuilder sb, float f)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) { WriteString(sb, f.ToString(CultureInfo.InvariantCulture)); return; }
            // the shortest text that reads back as the same float
            sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
        }

        static void WriteString(StringBuilder sb, string s)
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

        // ------------------------------------------------------------------ read

        public class ParseException : Exception
        {
            public ParseException(string message) : base(message) { }
        }

        public static object Parse(string text)
        {
            int i = 0;
            if (text.Length > 0 && text[0] == '﻿') i = 1;
            var v = ReadValue(text, ref i);
            SkipWs(text, ref i);
            if (i != text.Length) throw new ParseException($"JSON の {i} 文字目の後に余分な文字があります");
            return v;
        }

        public static Obj ParseObject(string text) => Parse(text) as Obj ?? throw new ParseException("JSON がオブジェクト（{ }）ではありません");

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object ReadValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new ParseException("JSON が途中で終わっています");
            char c = s[i];
            if (c == '{')
            {
                var o = new Obj();
                i++;
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return o; }
                while (true)
                {
                    SkipWs(s, ref i);
                    if (i >= s.Length || s[i] != '"') throw new ParseException($"JSON の {i} 文字目: キーがありません");
                    string key = ReadString(s, ref i);
                    SkipWs(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new ParseException($"JSON の {i} 文字目: ':' がありません");
                    i++;
                    o[key] = ReadValue(s, ref i);
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return o; }
                    throw new ParseException($"JSON の {i} 文字目: ',' か '}}' がありません");
                }
            }
            if (c == '[')
            {
                var list = new List<object>();
                i++;
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return list; }
                while (true)
                {
                    list.Add(ReadValue(s, ref i));
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return list; }
                    throw new ParseException($"JSON の {i} 文字目: ',' か ']' がありません");
                }
            }
            if (c == '"') return ReadString(s, ref i);
            if (Match(s, ref i, "true")) return true;
            if (Match(s, ref i, "false")) return false;
            if (Match(s, ref i, "null")) return null;
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (start == i) throw new ParseException($"JSON の {i} 文字目: 読めない文字 '{c}'");
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static bool Match(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        static string ReadString(string s, ref int i)
        {
            i++; // opening quote
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new ParseException("JSON の \\u が途中で終わっています");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new ParseException("JSON の文字列が閉じていません");
        }

        /// <summary>A number read from JSON (also "NaN" / "Infinity" written as strings).</summary>
        public static bool TryNumber(object v, out double d)
        {
            if (v is double x) { d = x; return true; }
            // values not yet written out (a document built in memory)
            if (v is float || v is int || v is long || v is uint || v is ulong || v is short || v is byte) { d = Convert.ToDouble(v, CultureInfo.InvariantCulture); return true; }
            if (v is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return true;
            d = 0;
            return false;
        }
    }
}
