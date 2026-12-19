// Оновлення програми з GitHub Releases: перевірка нової версії і завантаження файлу з перевіркою розміру й SHA-256.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static class AppInfo
{
    public const string Version = "2.6.0";
    // Назва програми у вікнах і ярликах; у заголовку головного вікна — з версією.
    public const string Name = "Мої камери";
    public static string Title { get { return Name + " (версія " + Version + ")"; } }
    // Репозиторій «власник/назва» на GitHub, де лежать випуски (Releases). Порожньо — оновлення вимкнені.
    public const string Repo = "spotarik/ipcam-viewer";
    public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases/latest"; } }
}

class UpdateInfo
{
    public Version Version;
    public string Tag, PageUrl, Notes;
    public string AssetName, AssetUrl, Sha256;
    public long Size;
}

static class Updater
{
    public static bool Enabled { get { return AppInfo.Repo.Contains("/"); } }

    public static Version Current { get { return Parse(AppInfo.Version); } }

    static Version Parse(string tag)
    {
        tag = (tag ?? "").Trim().TrimStart('v', 'V');
        int dash = tag.IndexOfAny(new[] { '-', '+', ' ' });
        if (dash > 0) tag = tag.Substring(0, dash);
        Version v;
        return Version.TryParse(tag, out v) ? v : null;
    }

    static HttpWebRequest Request(string url, string accept)
    {
        // .NET Framework 4 без цього не вміє TLS 1.2, а GitHub приймає лише його й новіші.
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "CctvViewer-updater";
        r.Accept = accept;
        r.Timeout = 20000; r.ReadWriteTimeout = 30000;
        r.AllowAutoRedirect = true;
        return r;
    }

    // Найновіший випуск, якщо він новіший за цю версію і має файл, що закінчується на assetSuffix; інакше null.
    public static UpdateInfo Check(string assetSuffix)
    {
        if (!Enabled) return null;
        string json;
        using (var resp = Request("https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest", "application/vnd.github+json").GetResponse())
        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
        var rel = MiniJson.ParseObject(json);
        var u = new UpdateInfo
        {
            Tag = Str(rel, "tag_name"), PageUrl = Str(rel, "html_url"), Notes = Str(rel, "body"),
        };
        u.Version = Parse(u.Tag);
        var cur = Current;
        if (u.Version == null || cur == null || u.Version <= cur) return null;
        var assets = rel.ContainsKey("assets") ? rel["assets"] as ArrayList : null;
        if (assets != null)
            foreach (var o in assets)
            {
                var a = o as Dictionary<string, object>;
                if (a == null) continue;
                string name = Str(a, "name");
                if (!name.EndsWith(assetSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                u.AssetName = name; u.AssetUrl = Str(a, "browser_download_url");
                u.Size = a.ContainsKey("size") ? Convert.ToInt64(a["size"], CultureInfo.InvariantCulture) : 0;
                string d = Str(a, "digest"); // «sha256:…», GitHub рахує сам
                if (d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) u.Sha256 = d.Substring(7).ToLowerInvariant();
                break;
            }
        return u;
    }

    static string Str(Dictionary<string, object> d, string k)
    {
        object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : "";
    }

    // Завантажує файл випуску в тимчасову папку; перевіряє розмір і SHA-256. progress(отримано, всього).
    public static string Download(UpdateInfo u, Action<long, long> progress)
    {
        if (string.IsNullOrEmpty(u.AssetUrl)) throw new InvalidOperationException("у випуску немає файлу для цієї системи");
        string dir = Path.Combine(Path.GetTempPath(), "CctvViewer-update");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetFileName(u.AssetName));
        string part = file + ".part";
        using (var sha = SHA256.Create())
        {
            using (var resp = Request(u.AssetUrl, "application/octet-stream").GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(part))
            {
                long total = u.Size > 0 ? u.Size : resp.ContentLength, got = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n); sha.TransformBlock(buf, 0, n, null, 0); got += n;
                    if (progress != null) progress(got, total);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                if (u.Size > 0 && got != u.Size) throw new IOException("файл оновлення завантажився не повністю");
            }
            var hex = new StringBuilder();
            foreach (byte b in sha.Hash) hex.Append(b.ToString("x2"));
            if (u.Sha256 != null && hex.ToString() != u.Sha256) { File.Delete(part); throw new IOException("файл оновлення пошкоджений (не збігається SHA-256)"); }
        }
        if (File.Exists(file)) File.Delete(file);
        File.Move(part, file);
        return file;
    }

    // Коротко, що нового: перші рядки опису випуску.
    public static string ShortNotes(UpdateInfo u, int max)
    {
        var s = (u.Notes ?? "").Replace("\r", "").Trim();
        if (s.Length > max) s = s.Substring(0, max).TrimEnd() + "…";
        return s;
    }
}
