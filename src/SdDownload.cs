// Збереження відрізка з карти пам'яті камери у MP4 на комп'ютері.
// Камера віддає відео лише в реальному часі й лише одним сеансом, тож хвилина запису зберігається приблизно хвилину.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

class SdDownload
{
    public readonly string File;
    public readonly TimeSpan Duration;
    public volatile string Error;
    public volatile bool Done;
    public TimeSpan Position { get { return TimeSpan.FromMilliseconds(Math.Max(0, Interlocked.Read(ref posMs))); } }
    public event Action<SdDownload> Finished; // з фонового потоку

    readonly IntPtr vlc;
    readonly string host, password, userId;
    readonly long camFrom, camTo;
    volatile bool cancel;
    long posMs;
    TapoStream stream;
    LibVlc.OpenCb openCb; LibVlc.ReadCb readCb; LibVlc.CloseCb closeCb;

    public SdDownload(IntPtr vlc, string host, string password, string userId, long camFrom, long camTo, string file)
    {
        this.vlc = vlc; this.host = host; this.password = password; this.userId = userId;
        this.camFrom = camFrom; this.camTo = camTo; File = file;
        Duration = TimeSpan.FromSeconds(Math.Max(1, camTo - camFrom));
    }

    // Назва файлу: «Камера 2026-12-08 11-04-51.mp4» у папці записів.
    public static string NewPath(Camera cam, DateTime start)
    {
        Directory.CreateDirectory(Recorder.Folder);
        string name = cam.Name.Length > 0 ? cam.Name : cam.Host;
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        string baseName = name + " (карта) " + start.ToString("yyyy-MM-dd HH-mm-ss");
        string path = Path.Combine(Recorder.Folder, baseName + ".mp4");
        for (int i = 2; System.IO.File.Exists(path); i++) path = Path.Combine(Recorder.Folder, baseName + " (" + i + ").mp4");
        return path;
    }

    public void Start() { new Thread(Run) { IsBackground = true, Name = "sd download " + host }.Start(); }

    public void Cancel() { cancel = true; var s = stream; if (s != null) s.Close(); }

    void Run()
    {
        IntPtr media = IntPtr.Zero, player = IntPtr.Zero;
        try
        {
            stream = new TapoStream(host, password, userId, camFrom, camTo);
            stream.Open();
            var s = stream; var sr = new TsAudioReader(stream); var rb = new byte[1 << 16]; // sr — зі звуком, зрозумілим VLC (див. TsAudio.cs)
            openCb = (IntPtr o, out IntPtr datap, out ulong sizep) => { datap = o; sizep = ulong.MaxValue; return 0; };
            readCb = (o, buf, len) =>
            {
                int n = sr.Read(rb, 0, (int)Math.Min((ulong)rb.Length, (ulong)len));
                if (n > 0) Marshal.Copy(rb, 0, buf, n);
                return (IntPtr)n;
            };
            closeCb = o => { };
            media = LibVlc.libvlc_media_new_callbacks(vlc, openCb, readCb, null, closeCb, IntPtr.Zero);
            LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":demux=ts"));
            // Відео без змін, звук камери (G.711) — в AAC, щоб файл грав будь-який програвач.
            LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":sout=#transcode{acodec=mp4a,ab=64,channels=1,samplerate=16000}:std{access=file,mux=mp4,dst=\"" + File + "\"}"));
            LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":sout-all"));
            LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":no-sout-display"));
            player = LibVlc.libvlc_media_player_new_from_media(media);
            LibVlc.libvlc_media_player_play(player);
            var started = DateTime.Now;
            var limit = Duration.TotalSeconds * 1.5 + 60;
            while (true)
            {
                Thread.Sleep(300);
                int st = LibVlc.libvlc_media_player_get_state(player);
                long t = LibVlc.libvlc_media_player_get_time(player);
                if (t > 0) Interlocked.Exchange(ref posMs, t);
                if (st == LibVlc.Ended || st == LibVlc.Error) break;
                // Досить: увесь проміжок уже записано (камера інколи шле трохи далі за кінець).
                if (t >= Duration.TotalMilliseconds + 500 || cancel || (DateTime.Now - started).TotalSeconds > limit) s.Close();
            }
            if (s.Error != null && Error == null && !cancel) Error = s.Error;
        }
        catch (Exception ex) { Error = ex is TapoException && ((TapoException)ex).Code == -52405 ? "камера вже віддає записи іншому переглядачу" : ex.Message; }
        finally
        {
            if (stream != null) stream.Close();
            if (player != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(player); LibVlc.libvlc_media_player_release(player); } // дописує кінець MP4
            if (media != IntPtr.Zero) LibVlc.libvlc_media_release(media);
            GC.KeepAlive(openCb); GC.KeepAlive(readCb); GC.KeepAlive(closeCb);
            bool ok = System.IO.File.Exists(File) && new FileInfo(File).Length > 50000;
            if (cancel) { try { if (System.IO.File.Exists(File) && !ok) System.IO.File.Delete(File); } catch { } if (Error == null) Error = "скасовано"; }
            else if (!ok) { try { System.IO.File.Delete(File); } catch { } if (Error == null) Error = "камера не надіслала відео"; }
            Done = true;
            var h = Finished; if (h != null) try { h(this); } catch { }
        }
    }
}
