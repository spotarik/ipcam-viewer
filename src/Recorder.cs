// Запис потоку камери у файл без перекодування (відео й звук як є), окремим з'єднанням з камерою.
using System;
using System.IO;
using System.Threading;

class Recorder
{
    // Запис безперервний; щогодини починається новий файл, щоб збій чи вимкнення світла не зіпсували весь запис.
    public static readonly TimeSpan PartLength = TimeSpan.FromHours(1);
    public DateTime SessionStart;
    public int Part = 1;
    public readonly Camera Cam;
    public readonly string File;
    public readonly DateTime Started = DateTime.Now;
    public volatile bool Finished;
    public string Error;
    IntPtr media, player;
    readonly object sync = new object();
    long lastSize = -1;
    DateTime lastGrowth = DateTime.Now;

    public static string Folder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "CctvViewer"); }
    }

    public Recorder(IntPtr vlc, Camera cam) : this(vlc, cam, null) { }

    public Recorder(IntPtr vlc, Camera cam, Recorder previous)
    {
        Cam = cam;
        SessionStart = previous != null ? previous.SessionStart : Started;
        Part = previous != null ? previous.Part + 1 : 1;
        Directory.CreateDirectory(Folder);
        string name = cam.Name.Length > 0 ? cam.Name : cam.Host;
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        File = Path.Combine(Folder, name + " " + Started.ToString("yyyy-MM-dd HH-mm-ss") + ".mp4");
        // Відео копіюється як є (без навантаження на процесор). Звук камери (G.711) перекодовується в AAC —
        // це дрібниця для процесора, зате MP4 відкривається будь-яким програвачем і телефоном.
        string dst = File.Replace("\\", "/");
        media = LibVlc.libvlc_media_new_location(vlc, LibVlc.Utf8(Config.Url(cam, false)));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-tcp")); LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-frame-buffer-size=" + Config.RtspFrameBuffer));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":network-caching=1000"));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":sout=#transcode{acodec=mp4a,ab=64,channels=1,samplerate=16000}:std{access=file,mux=mp4,dst=\"" + dst + "\"}"));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":sout-all"));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":no-sout-display"));
        player = LibVlc.libvlc_media_player_new_from_media(media);
        LibVlc.libvlc_media_player_play(player);
    }

    public TimeSpan Elapsed { get { return DateTime.Now - Started; } }

    public TimeSpan Total { get { return DateTime.Now - SessionStart; } }
    public long Size { get { return lastSize < 0 ? 0 : lastSize; } }

    // Раз на секунду з UI-потоку. Повертає true, коли запис обірвався (камера перестала надсилати відео).
    public bool Check()
    {
        if (Finished) return false;
        long size = 0;
        try { var fi = new FileInfo(File); if (fi.Exists) size = fi.Length; } catch { }
        if (size != lastSize) { lastSize = size; lastGrowth = DateTime.Now; }
        int state = 0;
        if (Monitor.TryEnter(sync)) try { if (player != IntPtr.Zero) state = LibVlc.libvlc_media_player_get_state(player); } finally { Monitor.Exit(sync); }
        if (state == LibVlc.Error || state == LibVlc.Ended) { Error = "камера перестала надсилати відео"; return true; }
        if ((DateTime.Now - lastGrowth).TotalSeconds > 15) { Error = size == 0 ? "не вдалося підключитися до камери" : "камера перестала надсилати відео"; return true; }
        return false;
    }

    // Зупинка у фоні: VLC дописує кінець файлу. done(шлях або null, якщо нічого не записано) — у фоновому потоці.
    public void Stop(Action<string> done)
    {
        if (Finished) return;
        Finished = true;
        ThreadPool.QueueUserWorkItem(_ => StopNow(done));
    }

    // Синхронна зупинка (під час закриття програми).
    public void StopNow(Action<string> done)
    {
        Finished = true;
        lock (sync)
        {
            if (player != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(player); LibVlc.libvlc_media_player_release(player); player = IntPtr.Zero; }
            if (media != IntPtr.Zero) { LibVlc.libvlc_media_release(media); media = IntPtr.Zero; }
        }
        string result = null;
        try
        {
            var fi = new FileInfo(File);
            if (fi.Exists && fi.Length > 4096) result = File;
            else if (fi.Exists) fi.Delete();
        }
        catch { }
        if (done != null) done(result);
    }
}
