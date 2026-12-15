// Розпізнавання людей, авто й тварин силами самої камери: програма лише слухає її події ONVIF (PullPoint).
// Власної нейромережі немає, тож навантаження на комп'ютер — один короткий HTTP-запит до камери раз на ~10 секунд.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

enum Detection { Person, Vehicle, Animal }

class EventWatcher
{
    const string PullAction = "http://www.onvif.org/ver10/events/wsdl/PullPointSubscription/PullMessagesRequest";
    const string UnsubAction = "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/UnsubscribeRequest";
    // Секунд; підписку оновлюємо раніше. Коротко, бо камера має кілька місць для підписок,
    // і загублена підписка (програму вбили, світло зникло) займає місце, доки не спливе її час.
    const int Lifetime = 120;

    public readonly Camera Cam;
    // Викликається з фонового потоку: тип, чи є об'єкт у кадрі зараз.
    public event Action<EventWatcher, Detection, bool> Detected;
    public volatile bool Working;      // камера віддає події
    public volatile bool Unsupported;  // служби подій немає або камера рве з'єднання (як C530WS з прошивкою 1.4.1)
    public static string LogPath;      // журнал подій для діагностики (без паролів)

    volatile bool stop;
    Thread thread;
    string events, pullPoint;
    DateTime renewAt;

    public EventWatcher(Camera cam) { Cam = cam; }

    public void Start()
    {
        if (thread != null) return;
        thread = new Thread(Run) { IsBackground = true, Name = "events " + Cam.Host };
        thread.Start();
    }

    public void Stop()
    {
        stop = true;
        // Відписка у фоні, щоб камера не тримала зайву підписку.
        string pp = pullPoint; pullPoint = null;
        if (pp != null) ThreadPool.QueueUserWorkItem(_ => Unsubscribe(pp));
    }

    void Run()
    {
        int fails = 0;
        while (!stop)
        {
            try
            {
                if (events == null) events = FindEvents();
                if (events == null) { Unsupported = true; Log("служби подій немає"); Sleep(600); continue; }
                if (pullPoint == null || DateTime.Now >= renewAt)
                {
                    if (pullPoint != null) Unsubscribe(pullPoint);
                    pullPoint = null;
                    var r = Onvif.Send(events, Cam.User, Cam.Password, "<CreatePullPointSubscription xmlns=\"http://www.onvif.org/ver10/events/wsdl\"><InitialTerminationTime>PT"
                        + Lifetime + "S</InitialTerminationTime></CreatePullPointSubscription>", 5000);
                    var m = Regex.Match(r, @"Address>\s*([^<\s]+)\s*<");
                    if (!m.Success) throw new Exception("камера не дала адреси підписки");
                    pullPoint = Rehost(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
                    renewAt = DateTime.Now.AddSeconds(Lifetime - 60);
                    Sleep(1);
                }
                // Довге опитування: камера відповідає, щойно з'явиться подія, або через 10 секунд порожнім списком.
                string resp = Onvif.Send(pullPoint, Cam.User, Cam.Password, "<PullMessages xmlns=\"http://www.onvif.org/ver10/events/wsdl\"><Timeout>PT10S</Timeout><MessageLimit>32</MessageLimit></PullMessages>", 20000, PullAction);
                if (!Working) Log("події отримуються");
                fails = 0; Working = true; Unsupported = false;
                int before = repeats;
                Parse(resp);
                // Камера відповіла лише повторами: не смикаємо її десятки разів на секунду.
                if (repeats != before) Thread.Sleep(700);
            }
            catch (Exception ex)
            {
                if (stop) break;
                fails++; Working = false;
                if (pullPoint != null) { Unsubscribe(pullPoint); pullPoint = null; }
                if (fails <= 3 || fails % 20 == 0) Log("помилка: " + Short(ex.Message));
                if (Onvif.IsAuthError(ex)) { Unsupported = true; Sleep(600); continue; }
                if (fails >= 3) Unsupported = true;
                // Пауза зростає: 5 с, 10 с, 20 с… до 5 хвилин, щоб не смикати камеру, яка подій не віддає.
                Sleep(Math.Min(300, 5 << Math.Min(6, fails - 1)));
            }
        }
    }

    string FindEvents()
    {
        int port = Cam.OnvifPort > 0 ? Cam.OnvifPort : 2020;
        foreach (var path in new[] { Cam.OnvifPath, "onvif/device_service", "onvif/service" })
        {
            if (string.IsNullOrEmpty(path)) continue;
            try
            {
                var caps = Onvif.Send("http://" + Cam.Host + ":" + port + "/" + path.TrimStart('/'), Cam.User, Cam.Password,
                    "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>Events</Category></GetCapabilities>", 5000);
                var x = Detector.XAddr(caps, "Events", Cam.Host, port);
                if (x != null) return x;
            }
            catch (Exception ex) { if (Onvif.IsAuthError(ex)) throw; }
        }
        return null;
    }

    // Камера може назвати в адресі іншу IP (наприклад, за NAT) — беремо нашу.
    string Rehost(string url)
    {
        Uri u;
        if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return url;
        return "http://" + Cam.Host + ":" + u.Port + u.PathAndQuery;
    }

    void Unsubscribe(string pp)
    {
        try { Onvif.Send(pp, Cam.User, Cam.Password, "<Unsubscribe xmlns=\"http://docs.oasis-open.org/wsn/b-2\"/>", 3000, UnsubAction); } catch { }
    }

    void Parse(string resp)
    {
        foreach (Match n in Regex.Matches(resp, @"NotificationMessage>(.*?)</(?:[\w-]+:)?NotificationMessage>", RegexOptions.Singleline))
        {
            string body = n.Groups[1].Value;
            string topic = Regex.Match(body, @"Topic[^>]*>\s*([^<]+?)\s*<").Groups[1].Value;
            var items = new List<KeyValuePair<string, string>>();
            // Порядок атрибутів у різних камер різний (Name="…" Value="…" чи навпаки).
            foreach (Match it in Regex.Matches(body, @"<(?:[\w-]+:)?SimpleItem\s[^>]*>"))
            {
                var name = Regex.Match(it.Value, @"\bName=""([^""]*)""");
                var value = Regex.Match(it.Value, @"\bValue=""([^""]*)""");
                if (name.Success) items.Add(new KeyValuePair<string, string>(name.Groups[1].Value, value.Groups[1].Value));
            }
            if (topic.IndexOf("Motion", StringComparison.OrdinalIgnoreCase) >= 0 && topic.IndexOf("Tamper", StringComparison.OrdinalIgnoreCase) < 0)
                continue; // звичайний рух нас не цікавить
            var sb = new StringBuilder(topic);
            foreach (var kv in items) if (kv.Key != "VideoSourceConfigurationToken" && kv.Key != "VideoAnalyticsConfigurationToken") sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
            Detection kind; bool on;
            if (!Classify(topic, items, out kind, out on))
            {
                // Невідома подія: у журнал раз, щоб знати, що ще надсилає камера.
                string text = sb.ToString();
                if (unknown.Add(text)) Log("невідома подія: " + text);
                continue;
            }
            // Поки об'єкт у кадрі, C520WS повторює ту саму подію кілька разів на секунду.
            // Далі передаємо лише зміну стану (і нагадування раз на 20 с, щоб позначка не згасла).
            int k = (int)kind;
            if (state[k] == on && (DateTime.Now - reported[k]).TotalSeconds < 20) { repeats++; continue; }
            state[k] = on; reported[k] = DateTime.Now; // самі події в журнал не пишемо: вони видні в програмі
            if (Detected != null) Detected(this, kind, on);
        }
    }

    readonly bool[] state = new bool[3];
    readonly DateTime[] reported = new DateTime[3];
    readonly HashSet<string> unknown = new HashSet<string>();
    int repeats;

    // Tapo: тема PeopleDetector/People з IsPeople, тема TPSmartEventDetector/TPSmartEvent з IsVehicle / IsPet тощо.
    // Інші виробники називають схоже (Human, Car, Animal…), тож дивимося на назви полів, тему й правило.
    static bool Classify(string topic, List<KeyValuePair<string, string>> items, out Detection kind, out bool on)
    {
        kind = Detection.Person; on = false;
        string rule = "";
        foreach (var kv in items)
        {
            if (kv.Key.Equals("Rule", StringComparison.OrdinalIgnoreCase)) { rule = kv.Value; continue; }
            bool val = kv.Value.Equals("true", StringComparison.OrdinalIgnoreCase) || kv.Value == "1";
            bool isFlag = kv.Value.Equals("false", StringComparison.OrdinalIgnoreCase) || kv.Value == "0" || val;
            if (!isFlag) continue;
            Detection k;
            if (Kind(kv.Key, out k)) { kind = k; on = val; return true; }
            // Загальний прапорець (IsTPSmartEvent, State, IsInside…): тип — з назви правила або теми.
            if (Kind(rule, out k) || Kind(topic, out k)) { kind = k; on = val; return true; }
        }
        return false;
    }

    static bool Kind(string s, out Detection k)
    {
        k = Detection.Person;
        if (string.IsNullOrEmpty(s)) return false;
        // Окремі слова: «IsPeople» → is, people; «tns1:RuleEngine/PetDetector» → rule, engine, pet, detector.
        // Так «cat» не знайдеться в «Notification», а «pet» — у «Competition».
        foreach (var w in Regex.Split(Regex.Replace(s, "([a-z])([A-Z])", "$1 $2"), "[^A-Za-z]+"))
        {
            switch (w.ToLowerInvariant())
            {
                case "people": case "person": case "human": case "pedestrian": case "face": k = Detection.Person; return true;
                case "vehicle": case "car": case "truck": case "bus": case "motor": case "motorcycle": case "bike": case "bicycle": k = Detection.Vehicle; return true;
                case "pet": case "animal": case "dog": case "cat": k = Detection.Animal; return true;
            }
        }
        return false;
    }

    void Sleep(int seconds)
    {
        for (int i = 0; i < seconds * 4 && !stop; i++) Thread.Sleep(250);
    }

    static string Short(string s)
    {
        s = Regex.Replace(s, @"<[^>]+>", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 160 ? s.Substring(0, 160) + "…" : s;
    }

    static readonly object logLock = new object();
    string lastLog; DateTime lastLogAt;
    // Журнал лише для діагностики зв'язку: той самий запис повторюється не частіше ніж раз на годину.
    void Log(string text)
    {
        if (LogPath == null) return;
        if (text == lastLog && (DateTime.Now - lastLogAt).TotalHours < 1) return;
        lastLog = text; lastLogAt = DateTime.Now;
        try
        {
            lock (logLock)
            {
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 256 << 10) { File.Delete(LogPath + ".old"); File.Move(LogPath, LogPath + ".old"); }
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + Cam.Name + " (" + Cam.Host + ")  " + text + "\r\n", Encoding.UTF8);
            }
        }
        catch { }
    }
}
