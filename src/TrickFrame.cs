// Кадр для перемотки записів з карти. Камера віддає запис лише вперед і в реальному часі (найшвидше 2×),
// тож перемотка йде кроками: запис відкривається з потрібного місця, береться перший ключовий кадр
// (камера починає саме з нього, за ~0,3–0,7 с), потік закривається, і кадр розкодовується з тимчасового файлу.
// Через файл, а не через потік: тоді VLC не чекає буферизації й годинника і віддає кадр за долі секунди.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

sealed class TrickImage
{
    public byte[] Bgra; public int Width, Height; // 4 байти на піксель: B, G, R, X
}

static class TrickFrame
{
    static IntPtr vlc;
    static readonly object gate = new object();
    const int MaxWidth = 1280;
    // Камера віддає записи одним потоком: звичайне відтворення чекає, поки крок перемотки закриє свій.
    public static readonly ManualResetEvent Idle = new ManualResetEvent(true);

    // Кадр з місця at або null. Викликати не з UI-потоку.
    public static TrickImage Grab(TapoClient cl, DateTime at, Func<bool> cancelled)
    {
        string path = Path.Combine(Path.GetTempPath(), "cctv-trick-" + Process.GetCurrentProcess().Id + ".ts");
        try
        {
            if (!Fetch(cl, at, path, cancelled) || cancelled()) return null;
            return Decode(path, cancelled);
        }
        catch { return null; }
        finally { try { File.Delete(path); } catch { } }
    }

    // Початок запису до кінця першого ключового кадру — у файл.
    static bool Fetch(TapoClient cl, DateTime at, string path, Func<bool> cancelled)
    {
        Idle.Reset();
        TapoStream st = null;
        try
        {
            st = new TapoStream(cl.Host, cl.StreamPassword, cl.UserId, cl.LocalToCam(at), cl.LocalToCam(at.Date.AddDays(1)) - 1);
            st.Open();
            var sw = Stopwatch.StartNew();
            var buf = new byte[65536];
            bool idr = false;
            using (var f = File.Create(path))
            {
                while (sw.ElapsedMilliseconds < 5000 && f.Length < (8 << 20) && !cancelled())
                {
                    int n = st.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    bool done = false;
                    for (int k = 0; k + 3 < n; k++)
                    {
                        if (buf[k] != 0 || buf[k + 1] != 0 || buf[k + 2] != 1) continue;
                        byte b = buf[k + 3];
                        if (!idr && (b & 0x1f) == 5) idr = true;              // NAL ключового кадру (IDR)
                        else if (idr && b == 0xE0) { done = true; break; }   // почався наступний кадр — ключовий уже весь
                    }
                    f.Write(buf, 0, n);
                    if (done) return true;
                }
            }
            return idr;
        }
        finally
        {
            if (st != null) st.Close();
            Idle.Set();
        }
    }

    sealed class Sink
    {
        public IntPtr Buf; public uint W, H, Pitch;
        public readonly ManualResetEvent Shown = new ManualResetEvent(false);
        public readonly LibVlc.FormatCb Format; public readonly LibVlc.CleanupCb Cleanup;
        public readonly LibVlc.LockCb Lock; public readonly LibVlc.UnlockCb Unlock; public readonly LibVlc.DisplayCb Display;
        public Sink()
        {
            Format = (ref IntPtr o, IntPtr chroma, ref uint w, ref uint h, IntPtr pitches, IntPtr lines) =>
            {
                Marshal.Copy(new byte[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
                if (w > MaxWidth) { h = (uint)((ulong)h * MaxWidth / w) & ~1u; w = MaxWidth; }
                if (Buf != IntPtr.Zero) Marshal.FreeHGlobal(Buf);
                W = w; H = h; Pitch = w * 4;
                Buf = Marshal.AllocHGlobal((int)(Pitch * H));
                Marshal.WriteInt32(pitches, (int)Pitch);
                Marshal.WriteInt32(lines, (int)H);
                return 1;
            };
            Cleanup = o => { };
            Lock = (o, planes) => { Marshal.WriteIntPtr(planes, Buf); return IntPtr.Zero; };
            Unlock = (o, pic, planes) => { };
            Display = (o, pic) => Shown.Set();
        }
    }

    static TrickImage Decode(string path, Func<bool> cancelled)
    {
        lock (gate)
            if (vlc == IntPtr.Zero)
                vlc = LibVlc.libvlc_new(3, new[] { "--no-audio", "--quiet", "--no-osd" });
        if (vlc == IntPtr.Zero) return null;
        var sink = new Sink();
        IntPtr media = LibVlc.libvlc_media_new_location(vlc, LibVlc.Utf8(new Uri(path).AbsoluteUri));
        foreach (var o in new[] { ":demux=ts", ":no-audio", ":file-caching=0", ":no-ts-trust-pcr" })
            LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(o));
        IntPtr player = LibVlc.libvlc_media_player_new_from_media(media);
        try
        {
            LibVlc.libvlc_video_set_format_callbacks(player, sink.Format, sink.Cleanup);
            LibVlc.libvlc_video_set_callbacks(player, sink.Lock, sink.Unlock, sink.Display, IntPtr.Zero);
            LibVlc.libvlc_media_player_play(player);
            var until = DateTime.Now.AddSeconds(4);
            while (!sink.Shown.WaitOne(50))
            {
                if (DateTime.Now > until || cancelled()) return null;
                int state = LibVlc.libvlc_media_player_get_state(player);
                if (state == LibVlc.Error) return null;
            }
            var img = new TrickImage { Width = (int)sink.W, Height = (int)sink.H, Bgra = new byte[sink.Pitch * sink.H] };
            Marshal.Copy(sink.Buf, img.Bgra, 0, img.Bgra.Length);
            return img;
        }
        finally
        {
            LibVlc.libvlc_media_player_stop(player);
            LibVlc.libvlc_media_player_release(player);
            LibVlc.libvlc_media_release(media);
            if (sink.Buf != IntPtr.Zero) Marshal.FreeHGlobal(sink.Buf);
            GC.KeepAlive(sink);
        }
    }
}
