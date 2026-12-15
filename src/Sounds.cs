// Короткі звуки дій: знімок (клацання затвора), початок запису (два тони вгору), кінець запису (два тони вниз).
// Звуки синтезуються в пам'яті (WAV), окремих файлів немає.
// Windows — winmm PlaySound з пам'яті; macOS — afplay; Linux — paplay або aplay (тимчасовий WAV-файл).
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

enum SoundKind { Snapshot, RecordStart, RecordStop }

static class Sounds
{
    const int Rate = 22050;
    static readonly object gate = new object();
    static readonly IntPtr[] mem = new IntPtr[3]; // Windows: WAV у некерованій пам'яті (PlaySound читає її асинхронно)
    static readonly string[] files = new string[3];

    public static void Play(SoundKind k)
    {
        try
        {
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            if (windows)
            {
                IntPtr p;
                lock (gate)
                {
                    p = mem[(int)k];
                    if (p == IntPtr.Zero)
                    {
                        var w = Wav(k);
                        p = Marshal.AllocHGlobal(w.Length);
                        Marshal.Copy(w, 0, p, w.Length);
                        mem[(int)k] = p;
                    }
                }
                PlaySound(p, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
                return;
            }
            string f;
            lock (gate)
            {
                f = files[(int)k];
                if (f == null)
                {
                    f = Path.Combine(Path.GetTempPath(), "cctvviewer-" + k.ToString().ToLowerInvariant() + ".wav");
                    File.WriteAllBytes(f, Wav(k));
                    files[(int)k] = f;
                }
            }
            bool mac = Directory.Exists("/System/Library/CoreServices");
            foreach (var player in mac ? new[] { "afplay" } : new[] { "paplay", "pw-play", "aplay" })
            {
                try
                {
                    var psi = new ProcessStartInfo(player, (player == "aplay" ? "-q " : "") + "\"" + f + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                    using (Process.Start(psi)) { }
                    return;
                }
                catch { } // програвача немає — наступний
            }
        }
        catch { } // звук — не головне, програма працює й без нього
    }

    static byte[] Wav(SoundKind k)
    {
        short[] s;
        if (k == SoundKind.Snapshot) s = Shutter();
        else if (k == SoundKind.RecordStart) s = Cat(Tone(660, 0.09), Silence(0.04), Tone(990, 0.14));
        else s = Cat(Tone(990, 0.09), Silence(0.04), Tone(660, 0.14));
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); bw.Write(36 + s.Length * 2);
        bw.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        bw.Write(16); bw.Write((short)1); bw.Write((short)1); bw.Write(Rate); bw.Write(Rate * 2); bw.Write((short)2); bw.Write((short)16);
        bw.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); bw.Write(s.Length * 2);
        foreach (var v in s) bw.Write(v);
        bw.Flush();
        return ms.ToArray();
    }

    // Чистий тон з плавним початком і кінцем (без клацань).
    static short[] Tone(double hz, double sec)
    {
        int n = (int)(Rate * sec); var r = new short[n];
        int fade = Rate / 200;
        for (int i = 0; i < n; i++)
        {
            double env = Math.Min(1, Math.Min(i / (double)fade, (n - i) / (double)fade));
            double v = Math.Sin(2 * Math.PI * hz * i / Rate) + 0.25 * Math.Sin(4 * Math.PI * hz * i / Rate);
            r[i] = (short)(v * env * 9000);
        }
        return r;
    }

    static short[] Silence(double sec) { return new short[(int)(Rate * sec)]; }

    // Затвор: два короткі шумові клацання, що швидко згасають.
    static short[] Shutter()
    {
        var rnd = new Random(7);
        int n = (int)(Rate * 0.16); var r = new short[n];
        double lp = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double env = Math.Exp(-t * 90) + (t > 0.075 ? 0.8 * Math.Exp(-(t - 0.075) * 70) : 0);
            lp += 0.45 * ((rnd.NextDouble() * 2 - 1) - lp); // трохи приглушений шум
            r[i] = (short)(Math.Max(-1, Math.Min(1, lp * env * 2.2)) * 14000);
        }
        return r;
    }

    static short[] Cat(params short[][] parts)
    {
        int n = 0; foreach (var p in parts) n += p.Length;
        var r = new short[n]; int at = 0;
        foreach (var p in parts) { Array.Copy(p, 0, r, at, p.Length); at += p.Length; }
        return r;
    }

    const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;
    [DllImport("winmm.dll")] static extern bool PlaySound(IntPtr sound, IntPtr hmod, uint flags);
}
