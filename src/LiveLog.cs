// Журнал живого відео (live.log поруч із cameras.ini): обриви зв'язку й застиглі картинки, після яких програма перепідключилась.
using System;
using System.IO;
using System.Text;

static class LiveLog
{
    public static string Path;
    static readonly object sync = new object();

    public static void Write(string camera, string text)
    {
        if (Path == null) return;
        try
        {
            lock (sync)
            {
                // Не даємо журналу рости безмежно: понад 1 МБ — починаємо заново, попередній лишається як .old.
                var fi = new FileInfo(Path);
                if (fi.Exists && fi.Length > (1 << 20)) { File.Copy(Path, Path + ".old", true); File.Delete(Path); }
                File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + camera + "  " + text + "\r\n", Encoding.UTF8);
            }
        }
        catch { }
    }
}
