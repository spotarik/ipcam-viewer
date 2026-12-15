// Невеликий JSON без залежностей: однаково працює і в .NET Framework, і в .NET для macOS.
// Об'єкти читаються як Dictionary<string, object>, масиви — як ArrayList, числа — int, long, decimal або double.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

static class MiniJson
{
    public static string Serialize(object o)
    {
        var sb = new StringBuilder();
        Write(sb, o);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, object o)
    {
        if (o == null) { sb.Append("null"); return; }
        var s = o as string;
        if (s != null) { WriteString(sb, s); return; }
        if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
        if (o is int || o is long || o is uint || o is ulong || o is short || o is ushort || o is byte || o is sbyte)
        { sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
        if (o is double || o is float || o is decimal)
        { sb.Append(Convert.ToDouble(o, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)); return; }
        var d = o as IDictionary;
        if (d != null)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry kv in d)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture));
                sb.Append(':');
                Write(sb, kv.Value);
            }
            sb.Append('}');
            return;
        }
        var e = o as IEnumerable;
        if (e != null)
        {
            sb.Append('[');
            bool first = true;
            foreach (var x in e) { if (!first) sb.Append(','); first = false; Write(sb, x); }
            sb.Append(']');
            return;
        }
        WriteString(sb, o.ToString());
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
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    public static Dictionary<string, object> ParseObject(string s)
    {
        int i = 0;
        var v = Parse(s, ref i);
        Skip(s, ref i);
        if (i != s.Length) throw new ArgumentException("JSON: зайві символи в кінці");
        var d = v as Dictionary<string, object>;
        if (d == null) throw new ArgumentException("JSON: очікувався об'єкт");
        return d;
    }

    static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    static object Parse(string s, ref int i)
    {
        Skip(s, ref i);
        if (i >= s.Length) throw new ArgumentException("JSON: несподіваний кінець");
        char c = s[i];
        if (c == '{')
        {
            i++;
            var d = new Dictionary<string, object>();
            Skip(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Skip(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new ArgumentException("JSON: очікувалась назва поля");
                string key = ParseString(s, ref i);
                Skip(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new ArgumentException("JSON: очікувалась двокрапка");
                i++;
                d[key] = Parse(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new ArgumentException("JSON: очікувалась кома або }");
            }
        }
        if (c == '[')
        {
            i++;
            var a = new ArrayList();
            Skip(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return a; }
            while (true)
            {
                a.Add(Parse(s, ref i));
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return a; }
                throw new ArgumentException("JSON: очікувалась кома або ]");
            }
        }
        if (c == '"') return ParseString(s, ref i);
        if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
        if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
        if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
        int start = i;
        while (i < s.Length && ("+-0123456789.eE".IndexOf(s[i]) >= 0)) i++;
        if (i == start) throw new ArgumentException("JSON: несподіваний символ «" + c + "»");
        string num = s.Substring(start, i - start);
        int iv; long lv; decimal dv;
        if (int.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out iv)) return iv;
        if (long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out lv)) return lv;
        if (decimal.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
        return double.Parse(num, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    static string ParseString(string s, ref int i)
    {
        i++; // "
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
                    if (i + 4 > s.Length) throw new ArgumentException("JSON: неповний \\u");
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4; break;
                default: sb.Append(e); break;
            }
        }
        throw new ArgumentException("JSON: незакритий рядок");
    }
}
