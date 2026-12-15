// Знімки з камер у повній якості. У сітці йде легкий потік, тому для знімка коротко відкриваємо основний
// потік без показу на екрані (окремий екземпляр VLC з порожнім виводом відео) і зберігаємо один кадр.
using System;
using System.IO;
using System.Threading;

static class Snapshots
{
    static IntPtr hidden;
    static readonly object gate = new object();

    public static string Folder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "CctvViewer"); }
    }

    public static string NewPath(Camera cam)
    {
        Directory.CreateDirectory(Folder);
        string name = cam.Name.Length > 0 ? cam.Name : cam.Host;
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        string path = Path.Combine(Folder, name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".jpg");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(Folder, name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + " (" + i + ").jpg");
        return path;
    }

    // Кадр із плеєра, який уже показує відео (режим однієї камери, основний потік).
    public static bool FromPlayer(IntPtr player, string path)
    {
        if (player == IntPtr.Zero) return false;
        return LibVlc.libvlc_video_take_snapshot(player, 0, LibVlc.Utf8(path), 0, 0) == 0 && File.Exists(path);
    }

    // Кадр з основного потоку без показу. Викликати не з UI-потоку; повертає шлях або null.
    public static string FromStream(Camera cam, out string error)
    {
        error = null;
        lock (gate)
        {
            if (hidden == IntPtr.Zero)
                hidden = LibVlc.libvlc_new(4, new[] { "--vout=dummy", "--no-audio", "--snapshot-format=jpg", "--quiet" });
            if (hidden == IntPtr.Zero) { error = "не вдалося запустити VLC"; return null; }
        }
        string path = NewPath(cam);
        IntPtr media = LibVlc.libvlc_media_new_location(hidden, LibVlc.Utf8(Config.Url(cam, false)));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-tcp")); LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-frame-buffer-size=" + Config.RtspFrameBuffer));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":network-caching=300"));
        IntPtr player = LibVlc.libvlc_media_player_new_from_media(media);
        try
        {
            LibVlc.libvlc_media_player_play(player);
            var until = DateTime.Now.AddSeconds(10);
            DateTime firstFrame = DateTime.MinValue;
            while (DateTime.Now < until)
            {
                Thread.Sleep(200);
                int st = LibVlc.libvlc_media_player_get_state(player);
                if (st == LibVlc.Error || st == LibVlc.Ended) { error = "камера не відповідає"; return null; }
                uint w, h;
                if (LibVlc.libvlc_video_get_size(player, 0, out w, out h) != 0 || w == 0) continue;
                if (firstFrame == DateTime.MinValue) firstFrame = DateTime.Now;
                // Трохи чекаємо після першого кадру, щоб декодер дійшов до повного (ключового) кадру.
                if ((DateTime.Now - firstFrame).TotalMilliseconds < 600) continue;
                if (FromPlayer(player, path)) return path;
            }
            error = "камера не надіслала кадр за 10 секунд";
            return null;
        }
        finally
        {
            LibVlc.libvlc_media_player_stop(player);
            LibVlc.libvlc_media_player_release(player);
            LibVlc.libvlc_media_release(media);
        }
    }
}
