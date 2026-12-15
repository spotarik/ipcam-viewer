// Подія з карти пам'яті камери: час (на ПК), тривалість, хто був у кадрі. Спільне для Windows і macOS.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

class SdEvent
{
    public DateTime Start, End;
    public int Kind; // 0 людина, 1 авто, 2 тварина, 3 інше (рух, звук…) — головний (людина важливіша)
    public List<int> Kinds = new List<int>(); // усі, кого бачила камера, у порядку важливості
    public string Name;
    public static readonly string[] Names = { "Людина", "Авто", "Тварина", "Подія" };

    public static SdEvent FromTapo(TapoClient cl, Dictionary<string, object> d)
    {
        if (!d.ContainsKey("start_time")) return null;
        long s = Convert.ToInt64(d["start_time"], CultureInfo.InvariantCulture);
        long e = d.ContainsKey("end_time") ? Convert.ToInt64(d["end_time"], CultureInfo.InvariantCulture) : s;
        var ev = new SdEvent { Start = cl.CamToLocal(s), End = cl.CamToLocal(Math.Max(s, e)), Kind = 3 };
        // Числові коди Tapo (звірено із застосунком на C520WS): events_1 — бітова маска,
        // 32 = людина, 128 = авто, 64 = тварина (припущення); кілька бітів — кілька об'єктів («Людина, авто»).
        int mask = IntOf(d, "events_1");
        if (mask > 0)
        {
            var names = new List<string>();
            int[] bits = { 32, 128, 64 }, kinds = { 0, 1, 2 };
            for (int i = 0; i < bits.Length; i++)
                if ((mask & bits[i]) != 0) { names.Add(SdEvent.Names[kinds[i]]); ev.Kinds.Add(kinds[i]); if (ev.Kind == 3) ev.Kind = kinds[i]; }
            ev.Name = names.Count == 0 ? SdEvent.Names[3] : names[0] + string.Concat(names.Skip(1).Select(n => ", " + n.ToLowerInvariant()).ToArray());
            return ev;
        }
        // Інші моделі можуть віддавати назви: шукаємо їх у полях з «type» у назві.
        foreach (var kv in d)
        {
            if (kv.Key.IndexOf("type", StringComparison.OrdinalIgnoreCase) < 0) continue;
            var vals = kv.Value is System.Collections.ArrayList ? ((System.Collections.ArrayList)kv.Value).Cast<object>() : new[] { kv.Value };
            foreach (var v in vals)
            {
                int k = KindOf(Convert.ToString(v, CultureInfo.InvariantCulture));
                if (k >= 0 && (ev.Kind == 3 || k < ev.Kind)) ev.Kind = k;
            }
        }
        ev.Name = SdEvent.Names[ev.Kind];
        return ev;
    }

    static int IntOf(Dictionary<string, object> d, string key)
    {
        object v; int r;
        return d.TryGetValue(key, out v) && v != null && int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out r) ? r : -1;
    }

    static int KindOf(string v)
    {
        var s = v.ToLowerInvariant();
        if (s.Contains("person") || s.Contains("people") || s.Contains("human")) return 0;
        if (s.Contains("vehicle") || s.Contains("car")) return 1;
        if (s.Contains("pet") || s.Contains("animal")) return 2;
        return -1;
    }

}
