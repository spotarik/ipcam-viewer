// Камери, файл налаштувань, ONVIF і автовизначення протоколу.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

class Camera
{
    public string Name = "", Host = "", Protocol = "rtsp", User = "", Password = "";
    public string Main = "stream1", Sub = "stream2", OnvifPath = "onvif/service";
    public int Port = 554, OnvifPort = 2020;
    public bool Enabled = true;
    // Пароль акаунта Tapo лише для цієї камери (наприклад, старий, якщо камера ще не отримала новий). Порожній — загальний.
    public string TapoPassword = "";

    public string Ip { get { return Host; } }
    public Camera Clone() { return (Camera)MemberwiseClone(); }
    public override string ToString()
    {
        return (Enabled ? "" : "(вимк.) ") + (Name.Length > 0 ? Name : "Без назви") + (Host.Length > 0 ? "  ·  " + Host : "");
    }

    public static int DefaultPort(string protocol)
    {
        switch (protocol) { case "rtmp": return 1935; case "http": return 80; case "url": return 0; default: return 554; }
    }
}

class Config
{
    // Буфер кадру RTSP. Ключові кадри основного потоку C530WS бувають ~800 КБ, а типово VLC бере 250 КБ:
    // кадр обрізався, і картинка «розсипалася» до наступного ключового кадру (кілька секунд).
    public const int RtspFrameBuffer = 4000000;

    public const int MaxCameras = 10;
    public List<Camera> Cameras = new List<Camera>();
    public string Path;
    public bool NeedsSave; // у файлі був пароль відкритим текстом — перезаписати зашифрованим
    // Розпізнавання камерою: які позначки показувати і чи сповіщати у Windows.
    public bool ShowPeople = true, ShowVehicles = true, ShowAnimals = true, Notify = true;
    // Пароль акаунта Tapo (TP-Link ID) для записів з карти пам'яті; зберігається зашифрованим, як паролі камер.
    public string CloudPassword = "";
    // Попередні паролі акаунта: камера отримує новий пароль не одразу, тож програма пробує й ці (найновіші першими).
    public List<string> OldCloudPasswords = new List<string>();
    const int MaxOldPasswords = 3;

    // Усі паролі акаунта Tapo, від поточного до найстарішого.
    public List<string> TapoPasswords()
    {
        var l = new List<string>();
        if (CloudPassword.Length > 0) l.Add(CloudPassword);
        foreach (var p in OldCloudPasswords) if (p.Length > 0 && !l.Contains(p)) l.Add(p);
        return l;
    }

    // Новий пароль акаунта: колишній іде в попередні; previous — пароль, який люди вписали як «попередній».
    public void SetCloudPassword(string pw, string previous)
    {
        var old = new List<string>();
        if (!string.IsNullOrEmpty(previous)) old.Add(previous);
        if (CloudPassword.Length > 0) old.Add(CloudPassword);
        old.AddRange(OldCloudPasswords);
        CloudPassword = pw ?? "";
        OldCloudPasswords = new List<string>();
        foreach (var o in old) if (o.Length > 0 && o != CloudPassword && !OldCloudPasswords.Contains(o) && OldCloudPasswords.Count < MaxOldPasswords) OldCloudPasswords.Add(o);
    }

    public bool Shows(Detection d)
    {
        return d == Detection.Person ? ShowPeople : d == Detection.Vehicle ? ShowVehicles : ShowAnimals;
    }

    public void SetShows(Detection d, bool on)
    {
        if (d == Detection.Person) ShowPeople = on; else if (d == Detection.Vehicle) ShowVehicles = on; else ShowAnimals = on;
    }

    // Формат: секції [camera] з ключами name, host, protocol, port, user, password, main, sub, onvif_port, onvif_path, enabled.
    // Старий формат (user=, password=, port=, grid_stream=, full_stream=, camera=Назва;IP[;off]) теж читається.
    public static Config Load(string path)
    {
        var c = new Config { Path = path };
        if (!File.Exists(path)) return c;
        string gUser = "", gPass = "", gGrid = "stream2", gFull = "stream1";
        int gPort = 554, gOnvif = 2020;
        var legacy = new List<Camera>();
        Camera cur = null;
        bool detection = false;
        bool playback = false;
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
            if (line.StartsWith("["))
            {
                cur = line.ToLowerInvariant() == "[camera]" ? new Camera() : null;
                if (cur != null) c.Cameras.Add(cur);
                detection = line.ToLowerInvariant() == "[detection]";
                playback = line.ToLowerInvariant() == "[playback]";
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line.Substring(0, eq).Trim().ToLowerInvariant(), val = line.Substring(eq + 1).Trim();
            if (playback)
            {
                if (key == "cloud_password") c.CloudPassword = Unprotect(val, ref c.NeedsSave);
                else if (key == "old_password") { var o = Unprotect(val, ref c.NeedsSave); if (o.Length > 0) c.OldCloudPasswords.Add(o); }
                continue;
            }
            if (detection)
            {
                bool on = !(val == "0" || val.ToLowerInvariant() == "false" || val.ToLowerInvariant() == "off");
                switch (key)
                {
                    case "people": c.ShowPeople = on; break;
                    case "vehicles": c.ShowVehicles = on; break;
                    case "animals": c.ShowAnimals = on; break;
                    case "notify": c.Notify = on; break;
                }
                continue;
            }
            if (cur != null)
            {
                switch (key)
                {
                    case "name": cur.Name = val; break;
                    case "host": cur.Host = val; break;
                    case "protocol": cur.Protocol = val.ToLowerInvariant(); break;
                    case "port": int.TryParse(val, out cur.Port); break;
                    case "user": cur.User = val; break;
                    case "password": cur.Password = Unprotect(val, ref c.NeedsSave); break;
                    case "tapo_password": cur.TapoPassword = Unprotect(val, ref c.NeedsSave); break;
                    case "main": cur.Main = val; break;
                    case "sub": cur.Sub = val; break;
                    case "onvif_port": int.TryParse(val, out cur.OnvifPort); break;
                    case "onvif_path": cur.OnvifPath = val; break;
                    case "enabled": cur.Enabled = !(val == "0" || val.ToLowerInvariant() == "false" || val.ToLowerInvariant() == "off"); break;
                }
                continue;
            }
            switch (key)
            {
                case "user": gUser = val; break;
                case "password": gPass = Unprotect(val, ref c.NeedsSave); break;
                case "port": int.TryParse(val, out gPort); break;
                case "onvif_port": int.TryParse(val, out gOnvif); break;
                case "grid_stream": gGrid = val; break;
                case "full_stream": gFull = val; break;
                case "camera":
                    var parts = val.Split(';');
                    if (parts.Length >= 2)
                    {
                        var cam = new Camera { Name = parts[0].Trim(), Host = parts[1].Trim(), Enabled = !(parts.Length >= 3 && parts[2].Trim().ToLowerInvariant() == "off") };
                        legacy.Add(cam); c.Cameras.Add(cam);
                    }
                    break;
            }
        }
        foreach (var cam in legacy)
        {
            cam.User = gUser; cam.Password = gPass; cam.Port = gPort; cam.OnvifPort = gOnvif; cam.Main = gFull; cam.Sub = gGrid;
            c.NeedsSave = true; // переводимо у новий формат
        }
        if (c.Cameras.Count > MaxCameras) c.Cameras.RemoveRange(MaxCameras, c.Cameras.Count - MaxCameras);
        // Окремі паролі камер (версії 1.8.5–1.8.8) переходять у попередні паролі акаунта: вони діють для всіх камер.
        foreach (var cam in c.Cameras)
            if (cam.TapoPassword.Length > 0)
            {
                if (cam.TapoPassword != c.CloudPassword && !c.OldCloudPasswords.Contains(cam.TapoPassword)) c.OldCloudPasswords.Insert(0, cam.TapoPassword);
                cam.TapoPassword = ""; c.NeedsSave = true;
            }
        if (c.OldCloudPasswords.Count > MaxOldPasswords) c.OldCloudPasswords.RemoveRange(MaxOldPasswords, c.OldCloudPasswords.Count - MaxOldPasswords);
        return c;
    }

    public void Save()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Камери. Файл змінює програма (кнопка «Налаштування»).");
        sb.AppendLine("# Паролі зашифровані для поточного користувача Windows (DPAPI) і на іншому комп'ютері не прочитаються.");
        sb.AppendLine("# Пароль можна вписати й відкритим текстом: програма зашифрує його під час наступного запуску.");
        sb.AppendLine();
        sb.AppendLine("# Розпізнавання камерою: позначки на відео (1 — показувати, 0 — ні) і сповіщення у Windows.");
        sb.AppendLine("[detection]");
        sb.AppendLine("people=" + (ShowPeople ? "1" : "0"));
        sb.AppendLine("vehicles=" + (ShowVehicles ? "1" : "0"));
        sb.AppendLine("animals=" + (ShowAnimals ? "1" : "0"));
        sb.AppendLine("notify=" + (Notify ? "1" : "0"));
        if (CloudPassword.Length > 0 || OldCloudPasswords.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# Записи з карти пам'яті: пароль акаунта Tapo (TP-Link ID) і попередні паролі акаунта, зашифровані.");
            sb.AppendLine("[playback]");
            if (CloudPassword.Length > 0) sb.AppendLine("cloud_password=" + Protect(CloudPassword));
            foreach (var o in OldCloudPasswords) sb.AppendLine("old_password=" + Protect(o));
        }
        foreach (var cam in Cameras)
        {
            sb.AppendLine();
            sb.AppendLine("[camera]");
            sb.AppendLine("name=" + cam.Name);
            sb.AppendLine("host=" + cam.Host);
            sb.AppendLine("protocol=" + cam.Protocol);
            sb.AppendLine("port=" + cam.Port);
            sb.AppendLine("user=" + cam.User);
            sb.AppendLine("password=" + Protect(cam.Password));
            sb.AppendLine("main=" + cam.Main);
            sb.AppendLine("sub=" + cam.Sub);
            sb.AppendLine("onvif_port=" + cam.OnvifPort);
            sb.AppendLine("onvif_path=" + cam.OnvifPath);
            sb.AppendLine("enabled=" + (cam.Enabled ? "1" : "0"));
        }
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(true));
        if (File.Exists(Path)) File.Replace(tmp, Path, null); else File.Move(tmp, Path);
        NeedsSave = false;
    }

    static string Protect(string pass) { return Secrets.Protect(pass); }
    static string Unprotect(string val, ref bool plain) { return Secrets.Unprotect(val, ref plain); }

    // sub: потік для сітки (менша роздільність). Порожній — береться основний.
    public static string Url(Camera cam, bool sub)
    {
        string path = (sub && cam.Sub.Trim().Length > 0 ? cam.Sub : cam.Main).Trim();
        if (cam.Protocol == "url") return path;
        path = path.TrimStart('/');
        string creds = cam.User.Length > 0 ? Uri.EscapeDataString(cam.User) + ":" + Uri.EscapeDataString(cam.Password) + "@" : "";
        string scheme = cam.Protocol == "rtmp" ? "rtmp" : cam.Protocol == "http" ? "http" : "rtsp";
        if (scheme == "rtmp") creds = ""; // у RTMP ключ доступу зазвичай входить у шлях
        int port = cam.Port > 0 ? cam.Port : Camera.DefaultPort(cam.Protocol);
        return scheme + "://" + creds + cam.Host + ":" + port + "/" + path;
    }
}

// Запит ONVIF (SOAP) з WS-Security UsernameToken (PasswordDigest).
static class Onvif
{
    // Різниця годинників камери й комп'ютера: Dahua, Hikvision та інші відхиляють запит, якщо час у підписі «не той».
    static readonly Dictionary<string, TimeSpan> clockOffset = new Dictionary<string, TimeSpan>();

    static TimeSpan Offset(string url, int timeout)
    {
        string key = new Uri(url).Host; // одна камера — один годинник, хоч служби й на різних портах
        lock (clockOffset) { TimeSpan o; if (clockOffset.TryGetValue(key, out o)) return o; }
        var off = TimeSpan.Zero;
        try
        {
            var r = Post(url, "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><GetSystemDateAndTime xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>", Math.Min(timeout, 2000));
            var m = Regex.Match(r, @"UTCDateTime>(.*?)</(?:\w+:)?UTCDateTime>", RegexOptions.Singleline);
            if (m.Success)
            {
                string b = m.Groups[1].Value;
                Func<string, int> n = tag => int.Parse(Regex.Match(b, @"<(?:\w+:)?" + tag + @">(\d+)<").Groups[1].Value);
                var cam = new DateTime(n("Year"), n("Month"), n("Day"), n("Hour"), n("Minute"), n("Second"), DateTimeKind.Utc);
                off = cam - DateTime.UtcNow;
            }
        }
        catch { }
        lock (clockOffset) clockOffset[key] = off;
        return off;
    }

    public static string Send(string url, string user, string pass, string body, int timeout)
    {
        return Send(url, user, pass, body, timeout, null);
    }

    // action — для служби подій: її адреси (PullPoint) вимагають заголовків WS-Addressing.
    public static string Send(string url, string user, string pass, string body, int timeout, string action)
    {
        var nonce = new byte[16]; new Random().NextBytes(nonce);
        // Мітка часу трохи в минулому: служба подій Tapo рве з'єднання, якщо мітка хоч на мить «з майбутнього» за її годинником.
        string created = (DateTime.UtcNow + Offset(url, timeout) - TimeSpan.FromSeconds(3)).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var c = Encoding.UTF8.GetBytes(created); var p = Encoding.UTF8.GetBytes(pass ?? "");
        var buf = new byte[nonce.Length + c.Length + p.Length];
        Buffer.BlockCopy(nonce, 0, buf, 0, nonce.Length); Buffer.BlockCopy(c, 0, buf, nonce.Length, c.Length); Buffer.BlockCopy(p, 0, buf, nonce.Length + c.Length, p.Length);
        string digest;
        using (var sha = SHA1.Create()) digest = Convert.ToBase64String(sha.ComputeHash(buf));
        string env = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:tt=\"http://www.onvif.org/ver10/schema\"><s:Header>"
            // Префікси wsse:/wsu: обов'язкові: служба подій Tapo без них мовчки рве з'єднання.
            + "<wsse:Security s:mustUnderstand=\"1\" xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\""
            + " xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><wsse:UsernameToken>"
            + "<wsse:Username>" + System.Security.SecurityElement.Escape(user ?? "") + "</wsse:Username>"
            + "<wsse:Password Type=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest\">" + digest + "</wsse:Password>"
            + "<wsse:Nonce EncodingType=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary\">" + Convert.ToBase64String(nonce) + "</wsse:Nonce>"
            + "<wsu:Created>" + created + "</wsu:Created>"
            + "</wsse:UsernameToken></wsse:Security>"
            + (action == null ? "" : "<a:Action xmlns:a=\"http://www.w3.org/2005/08/addressing\">" + action + "</a:Action><a:To xmlns:a=\"http://www.w3.org/2005/08/addressing\">"
                + System.Security.SecurityElement.Escape(url) + "</a:To>")
            + "</s:Header><s:Body>" + body + "</s:Body></s:Envelope>";
        return Post(url, env, timeout, action);
    }

    public static string Post(string url, string env, int timeout) { return Post(url, env, timeout, null); }

    // Простий HTTP POST через сокет. HttpWebRequest не годиться: служба подій Tapo (порт 1024) обриває його з'єднання.
    public static string Post(string url, string env, int timeout, string action)
    {
        var u = new Uri(url);
        var data = Encoding.UTF8.GetBytes(env);
        string head = "POST " + u.PathAndQuery + " HTTP/1.1\r\nHost: " + u.Authority + "\r\nContent-Type: application/soap+xml; charset=utf-8"
            + (action != null ? "; action=\"" + action + "\"" : "") + "\r\n"
            + "Content-Length: " + data.Length + "\r\nConnection: close\r\n\r\n";
        byte[] raw;
        using (var tcp = new TcpClient())
        {
            var ar = tcp.BeginConnect(u.Host, u.Port > 0 ? u.Port : 80, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeout)) throw new TimeoutException("ONVIF: камера не відповідає");
            tcp.EndConnect(ar);
            var s = tcp.GetStream(); s.ReadTimeout = timeout; s.WriteTimeout = timeout;
            // Заголовок і тіло одним шматком: деякі камери читають запит одним викликом.
            var h = Encoding.ASCII.GetBytes(head);
            var all1 = new byte[h.Length + data.Length];
            Buffer.BlockCopy(h, 0, all1, 0, h.Length); Buffer.BlockCopy(data, 0, all1, h.Length, data.Length);
            s.Write(all1, 0, all1.Length);
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384]; int n, need = -1;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (need < 0)
                    {
                        // Деякі камери не закривають з'єднання: дочитуємо рівно Content-Length.
                        string sofar = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                        int end = sofar.IndexOf("\r\n\r\n");
                        var cl = Regex.Match(sofar, @"\r\nContent-Length:\s*(\d+)", RegexOptions.IgnoreCase);
                        if (end > 0 && cl.Success && cl.Index < end) need = end + 4 + int.Parse(cl.Groups[1].Value);
                    }
                    if (need > 0 && ms.Length >= need) break;
                }
                raw = ms.ToArray();
            }
        }
        string all = Encoding.UTF8.GetString(raw);
        int split = all.IndexOf("\r\n\r\n");
        if (split < 0) throw new IOException("ONVIF: порожня відповідь");
        string headers = all.Substring(0, split), body = all.Substring(split + 4);
        if (Regex.IsMatch(headers, @"Transfer-Encoding:\s*chunked", RegexOptions.IgnoreCase)) body = Unchunk(body);
        int code = int.Parse(Regex.Match(headers, @"^HTTP/\d\.\d (\d+)").Groups[1].Value);
        if (code >= 400) throw new Exception("ONVIF " + code + ": " + body);
        return body;
    }

    static string Unchunk(string s)
    {
        var sb = new StringBuilder(); int i = 0;
        while (i < s.Length)
        {
            int eol = s.IndexOf("\r\n", i); if (eol < 0) break;
            int len = Convert.ToInt32(s.Substring(i, eol - i).Split(';')[0].Trim(), 16);
            if (len == 0) break;
            sb.Append(s, eol + 2, Math.Min(len, s.Length - eol - 2));
            i = eol + 2 + len + 2;
        }
        return sb.ToString();
    }

    public static bool IsAuthError(Exception ex)
    {
        var m = ex.Message;
        return m.Contains("NotAuthorized") || m.Contains("ONVIF 401") || m.Contains("not Authorized") || m.Contains("Unauthorized");
    }
}

// Автовизначення: ONVIF (адреси потоків від самої камери), потім перебір типових RTSP-шляхів, потім RTMP / HTTP.
static class Detector
{
    static readonly int[] OnvifPorts = { 2020, 80, 8000, 8080, 8899 };
    static readonly string[] OnvifPaths = { "onvif/device_service", "onvif/service" };
    static readonly string[][] RtspPaths =
    {
        new[] { "stream1", "stream2" },                                                   // TP-Link Tapo
        new[] { "Streaming/Channels/101", "Streaming/Channels/102" },                     // Hikvision
        new[] { "cam/realmonitor?channel=1&subtype=0", "cam/realmonitor?channel=1&subtype=1" }, // Dahua, Imou
        new[] { "h264Preview_01_main", "h264Preview_01_sub" },                            // Reolink
        new[] { "live/ch00_0", "live/ch00_1" },                                           // Yi, Xiaomi з прошивкою
        new[] { "11", "12" },                                                             // багато китайських IP-камер
        new[] { "live", "live" },
        new[] { "", "" },
    };

    // Змінює cam і повертає опис результату. Викликати не з UI-потоку.
    public static string Run(Camera cam)
    {
        if (cam.Host.Trim().Length == 0) return "Вкажіть адресу камери.";
        cam.Host = cam.Host.Trim();
        var open = OpenPorts(cam.Host, new[] { 554, 2020, 80, 8000, 8080, 8899, 1935, 443, 37777 }, 1200);
        if (open.Count == 0) return "Камера не відповідає (вимкнена чи інша адреса). Налаштування не змінено.";
        bool dahua = open.Contains(37777); // власний порт Dahua та Imou

        bool authFailed = false;
        foreach (int port in OnvifPorts)
        {
            if (!open.Contains(port)) continue;
            foreach (var p in OnvifPaths)
            {
                string r = TryOnvif(cam, port, p, ref authFailed);
                if (r != null) return r + SecondLens(cam);
                // Не повторюємо невдалі входи: деякі камери блокують обліковий запис після кількох спроб.
                if (authFailed) return "Логін або пароль не підходить (камера відповіла через ONVIF, порт " + port + ").";
            }
        }

        int rtspPort = cam.Protocol == "rtsp" && cam.Port > 0 && cam.Port != 554 && OpenPorts(cam.Host, new[] { cam.Port }, 1200).Count > 0 ? cam.Port : 554;
        if (open.Contains(rtspPort) || rtspPort != 554)
        {
            var order = new List<string[]>(RtspPaths);
            if (dahua) { var d = order.Find(x => x[0].StartsWith("cam/realmonitor")); order.Remove(d); order.Insert(0, d); }
            foreach (var pair in order)
            {
                int code = Rtsp.Describe(cam.Host, rtspPort, pair[0], cam.User, cam.Password);
                if (code == 200)
                {
                    int sub = pair[1] == pair[0] ? 200 : Rtsp.Describe(cam.Host, rtspPort, pair[1], cam.User, cam.Password);
                    cam.Protocol = "rtsp"; cam.Port = rtspPort; cam.Main = pair[0]; cam.Sub = sub == 200 ? pair[1] : pair[0];
                    if (dahua && open.Contains(80)) { cam.OnvifPort = 80; cam.OnvifPath = "onvif/device_service"; }
                    return "Знайдено RTSP, порт " + rtspPort + ", потоки «" + cam.Main + "» і «" + cam.Sub + "»." + SecondLens(cam);
                }
                if (code == 401 || code == 403) return "RTSP є, але логін або пароль не підходить.";
                if (code < 0) break; // з'єднання обірвалось
            }
            if (authFailed) return "Логін або пароль не підходить.";
            cam.Protocol = "rtsp"; cam.Port = rtspPort;
            return "RTSP-порт " + rtspPort + " відкритий, але типовий шлях потоку не підійшов. Впишіть шлях з інструкції до камери.";
        }
        if (authFailed) return "Логін або пароль не підходить.";
        if (open.Contains(1935)) { cam.Protocol = "rtmp"; cam.Port = 1935; return "Відкритий RTMP-порт 1935. Впишіть шлях потоку (наприклад live/main)."; }
        foreach (int hp in new[] { 80, 8080 })
            if (open.Contains(hp)) { cam.Protocol = "http"; cam.Port = hp; return "Відкритий HTTP-порт " + hp + ". Впишіть шлях потоку (MJPEG, HLS чи FLV)."; }
        return "Камера відповідає, але відомого відеопотоку не знайдено.";
    }

    // «Опитати ONVIF»: лише вказаний ONVIF-порт (як «Загрузить конфигурации» в інших програмах).
    // З камери беруться адреси RTSP основного й додаткового потоків (GetStreamUri) і адреса служби повороту. Не з UI-потоку.
    public static string FromOnvif(Camera cam)
    {
        if (cam.Host.Trim().Length == 0) return "Вкажіть адресу камери.";
        cam.Host = cam.Host.Trim();
        int port = cam.OnvifPort;
        if (port <= 0) return "Вкажіть ONVIF-порт камери (часто 80, 8000, 8080 або 2020 у Tapo).";
        if (OpenPorts(cam.Host, new[] { port }, 2000).Count == 0) return "ONVIF-порт " + port + " закритий або камера не відповідає.";
        var paths = new List<string>();
        if (!string.IsNullOrEmpty(cam.OnvifPath)) paths.Add(cam.OnvifPath.TrimStart('/'));
        foreach (var p in OnvifPaths) if (!paths.Contains(p)) paths.Add(p);
        bool authFailed = false;
        foreach (var p in paths)
        {
            string r = TryOnvif(cam, port, p, ref authFailed);
            if (r != null) return r;
            if (authFailed) return "Камера відповіла через ONVIF, але логін або пароль не підходить.";
        }
        return "На порту " + port + " не знайдено ONVIF (або камера не віддала адрес потоків).";
    }

    // Камери з двома об'єктивами (як Dahua P5D, Imou Cruiser Dual) віддають другий як channel=2.
    static string SecondLens(Camera cam)
    {
        if (cam.Protocol != "rtsp" || !cam.Main.Contains("channel=1")) return "";
        string second = cam.Main.Replace("channel=1", "channel=2");
        if (Rtsp.Describe(cam.Host, cam.Port, second, cam.User, cam.Password) != 200) return "";
        return " У камери є другий об'єктив: щоб бачити його, додайте ще одну камеру з цією ж адресою і виберіть тип «Dahua / Imou, другий об'єктив».";
    }

    static string TryOnvif(Camera cam, int port, string path, ref bool authFailed)
    {
        string device = "http://" + cam.Host + ":" + port + "/" + path;
        string media = device, ptz = null;
        try
        {
            var caps = Onvif.Send(device, cam.User, cam.Password, "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>All</Category></GetCapabilities>", 2500);
            media = XAddr(caps, "Media", cam.Host, port) ?? device;
            ptz = XAddr(caps, "PTZ", cam.Host, port);
        }
        catch (Exception ex)
        {
            if (Onvif.IsAuthError(ex)) { authFailed = true; return null; }
            if (!ex.Message.StartsWith("ONVIF")) return null; // тут ONVIF немає
        }
        try
        {
            var prof = Onvif.Send(media, cam.User, cam.Password, "<GetProfiles xmlns=\"http://www.onvif.org/ver10/media/wsdl\"/>", 2500);
            var tokens = new List<string>();
            foreach (Match m in Regex.Matches(prof, "Profiles[^>]*token=\"([^\"]+)\"")) tokens.Add(m.Groups[1].Value);
            if (tokens.Count == 0) return null;
            var uris = new List<Uri>();
            for (int i = 0; i < Math.Min(2, tokens.Count); i++)
            {
                var r = Onvif.Send(media, cam.User, cam.Password,
                    "<GetStreamUri xmlns=\"http://www.onvif.org/ver10/media/wsdl\"><StreamSetup><tt:Stream>RTP-Unicast</tt:Stream><tt:Transport><tt:Protocol>RTSP</tt:Protocol></tt:Transport></StreamSetup><ProfileToken>"
                    + tokens[i] + "</ProfileToken></GetStreamUri>", 2500);
                var m = Regex.Match(r, "<(?:\\w+:)?Uri>([^<]+)<");
                Uri u;
                if (m.Success && Uri.TryCreate(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim()), UriKind.Absolute, out u)) uris.Add(u);
            }
            if (uris.Count == 0) return null;
            cam.Protocol = "rtsp";
            cam.Port = uris[0].Port > 0 ? uris[0].Port : 554;
            cam.Main = uris[0].PathAndQuery.TrimStart('/');
            cam.Sub = uris.Count > 1 ? uris[1].PathAndQuery.TrimStart('/') : cam.Main;
            Uri pu = new Uri(ptz ?? media);
            cam.OnvifPort = pu.Port > 0 ? pu.Port : port;
            cam.OnvifPath = pu.PathAndQuery.TrimStart('/');
            return "Знайдено через ONVIF (порт " + port + "): RTSP, порт " + cam.Port + ", потоки «" + cam.Main + "» і «" + cam.Sub + "»"
                + (ptz != null ? ", є поворот камери." : ".");
        }
        catch (Exception ex)
        {
            if (Onvif.IsAuthError(ex)) authFailed = true;
            return null;
        }
    }

    // Адреса служби з GetCapabilities; хост замінюємо на наш (камера може називати іншу адресу).
    public static string XAddr(string caps, string service, string host, int port)
    {
        var m = Regex.Match(caps, "<(?:\\w+:)?" + service + ">\\s*<(?:\\w+:)?XAddr>([^<]+)<");
        Uri u;
        if (!m.Success || !Uri.TryCreate(m.Groups[1].Value.Trim(), UriKind.Absolute, out u)) return null;
        return "http://" + host + ":" + (u.Port > 0 ? u.Port : port) + u.PathAndQuery;
    }

    public static HashSet<int> OpenPorts(string host, int[] ports, int timeout)
    {
        var open = new HashSet<int>();
        var clients = new List<KeyValuePair<int, TcpClient>>();
        var results = new List<IAsyncResult>();
        foreach (int p in ports)
        {
            var tc = new TcpClient();
            try { results.Add(tc.BeginConnect(host, p, null, null)); clients.Add(new KeyValuePair<int, TcpClient>(p, tc)); }
            catch { tc.Close(); }
        }
        var deadline = DateTime.Now.AddMilliseconds(timeout);
        for (int i = 0; i < clients.Count; i++)
        {
            int left = Math.Max(0, (int)(deadline - DateTime.Now).TotalMilliseconds);
            try
            {
                if (results[i].AsyncWaitHandle.WaitOne(left)) { clients[i].Value.EndConnect(results[i]); open.Add(clients[i].Key); }
            }
            catch { }
            clients[i].Value.Close();
        }
        return open;
    }
}

// Мінімальний RTSP-клієнт для перевірки шляху: DESCRIBE з Basic або Digest на тому ж з'єднанні.
static class Rtsp
{
    // Код відповіді (200, 401, 404…) або -1, якщо з'єднання не вдалося.
    public static int Describe(string host, int port, string path, string user, string pass)
    {
        string url = "rtsp://" + host + ":" + port + "/" + path;
        try
        {
            using (var tc = new TcpClient())
            {
                var ar = tc.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1500)) return -1;
                tc.EndConnect(ar);
                var s = tc.GetStream(); s.ReadTimeout = 3000; s.WriteTimeout = 3000;
                string head = "DESCRIBE " + url + " RTSP/1.0\r\nAccept: application/sdp\r\nUser-Agent: CctvViewer\r\n";
                string resp = Exchange(s, head + "CSeq: 1\r\n\r\n");
                int code = Code(resp);
                if (code != 401 || (user ?? "").Length == 0) return code;
                string auth = Authorization(resp, "DESCRIBE", url, user, pass);
                if (auth == null) return code;
                return Code(Exchange(s, head + "CSeq: 2\r\n" + auth + "\r\n\r\n"));
            }
        }
        catch { return -1; }
    }

    static string Exchange(NetworkStream s, string req)
    {
        var b = Encoding.ASCII.GetBytes(req);
        s.Write(b, 0, b.Length);
        var sb = new StringBuilder();
        while (!sb.ToString().EndsWith("\r\n\r\n"))
        {
            int ch = s.ReadByte();
            if (ch < 0) break;
            sb.Append((char)ch);
            if (sb.Length > 16384) break;
        }
        var head = sb.ToString();
        var m = Regex.Match(head, @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int len = int.Parse(m.Groups[1].Value), got = 0; var body = new byte[Math.Min(len, 65536)];
            while (got < body.Length) { int n = s.Read(body, got, body.Length - got); if (n <= 0) break; got += n; }
        }
        return head;
    }

    static int Code(string resp)
    {
        var m = Regex.Match(resp, @"^RTSP/\d\.\d\s+(\d{3})");
        return m.Success ? int.Parse(m.Groups[1].Value) : -1;
    }

    static string Authorization(string resp, string method, string url, string user, string pass)
    {
        var dm = Regex.Match(resp, @"WWW-Authenticate:\s*Digest\s+([^\r\n]+)", RegexOptions.IgnoreCase);
        if (dm.Success)
        {
            string realm = Param(dm.Groups[1].Value, "realm"), nonce = Param(dm.Groups[1].Value, "nonce"), qop = Param(dm.Groups[1].Value, "qop");
            string ha1 = Md5(user + ":" + realm + ":" + pass), ha2 = Md5(method + ":" + url);
            string h = "Authorization: Digest username=\"" + user + "\", realm=\"" + realm + "\", nonce=\"" + nonce + "\", uri=\"" + url + "\"";
            if (qop != null && qop.Contains("auth"))
            {
                string cnonce = Guid.NewGuid().ToString("N").Substring(0, 16);
                return h + ", qop=auth, nc=00000001, cnonce=\"" + cnonce + "\", response=\"" + Md5(ha1 + ":" + nonce + ":00000001:" + cnonce + ":auth:" + ha2) + "\"";
            }
            return h + ", response=\"" + Md5(ha1 + ":" + nonce + ":" + ha2) + "\"";
        }
        if (Regex.IsMatch(resp, @"WWW-Authenticate:\s*Basic", RegexOptions.IgnoreCase))
            return "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
        return null;
    }

    static string Param(string s, string name)
    {
        var m = Regex.Match(s, name + "=\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    static string Md5(string s)
    {
        using (var md5 = MD5.Create())
        {
            var sb = new StringBuilder();
            foreach (var b in md5.ComputeHash(Encoding.UTF8.GetBytes(s))) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}

// Розбір діапазону адрес: 192.168.1.10-13, 192.168.1.10-192.168.1.13, список через кому чи пробіл.
static class IpRange
{
    public static List<string> Parse(string text, out string error)
    {
        error = null;
        var list = new List<string>();
        foreach (var partRaw in text.Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var part = partRaw.Trim();
            int dash = part.IndexOf('-');
            if (dash < 0) { list.Add(part); continue; }
            string a = part.Substring(0, dash), b = part.Substring(dash + 1);
            var pa = a.Split('.');
            if (pa.Length != 4) { error = "Не розумію діапазон «" + part + "»."; return null; }
            string prefix = pa[0] + "." + pa[1] + "." + pa[2] + ".";
            int from, to;
            string last = b.Contains(".") ? (b.StartsWith(prefix) ? b.Substring(prefix.Length) : null) : b;
            if (last == null) { error = "У діапазоні «" + part + "» мають збігатися перші три числа адреси."; return null; }
            if (!int.TryParse(pa[3], out from) || !int.TryParse(last, out to) || from < 0 || to > 255 || to < from)
            { error = "Не розумію діапазон «" + part + "»."; return null; }
            for (int i = from; i <= to; i++) { list.Add(prefix + i); if (list.Count > 64) { error = "Забагато адрес у діапазоні."; return null; } }
        }
        if (list.Count == 0) error = "Вкажіть адресу або діапазон.";
        return list;
    }
}
