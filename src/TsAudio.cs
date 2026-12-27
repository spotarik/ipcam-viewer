// Звук у записах з карти пам'яті Tapo.
// Камера кладе звук G.711 (μ-law або A-law — залежить від камери й прошивки) у MPEG-TS з нестандартним типом потоку 0x90 або 0x91, і VLC такого потоку не бачить:
// записи грали без звуку. Тут, на шляху до VLC, звук переписується у стандартний для TS формат
// SMPTE 302M (PCM 48 кГц, 16 біт, стерео): μ-law розкодовується, частота підіймається до 48 кГц, у PMT
// тип потоку стає 0x06 з реєстрацією «BSSD». Відео й решта пакетів ідуть без змін.
using System;
using System.Collections.Generic;
using System.IO;

sealed class TsAudioFix
{
    const int Pkt = 188;
    readonly byte[] pend = new byte[Pkt]; int pendLen; // неповний пакет з попереднього шматка
    int pmtPid = -1, audioPid = -1, videoPid = -1;
    readonly MemoryStream pes = new MemoryStream(); // поточний PES звуку
    // Попередній PES чекає наступного: за різницею їхніх PTS видно частоту (8 чи 16 кГц).
    byte[] prevSamples; long prevPts = -1;
    int rate;
    int cc;
    // μ-law чи A-law: тип потоку цього не каже (C530WS з тим самим 0x90 пише то μ-law, то A-law),
    // тож визначаємо за самими байтами. Тихий звук у μ-law — байти 0x7x/0xFx, в A-law — 0x5x/0xDx.
    long votesU, votesA;
    bool Alaw { get { return votesA > votesU; } }
    void Vote(byte[] s)
    {
        foreach (byte x in s)
        {
            int hi = x & 0x70;
            if (hi == 0x70 || hi == 0x60) votesU++;
            else if (hi == 0x50 || hi == 0x40) votesA++;
        }
    }
    public bool Active { get { return audioPid >= 0; } }

    // Обробити шматок потоку; повертає, що віддати VLC.
    public byte[] Process(byte[] buf, int n)
    {
        var o = new MemoryStream(n + 8192);
        int i = 0;
        if (pendLen > 0)
        {
            int k = Math.Min(Pkt - pendLen, n);
            Buffer.BlockCopy(buf, 0, pend, pendLen, k); pendLen += k; i = k;
            if (pendLen < Pkt) return o.ToArray();
            Packet(pend, 0, o); pendLen = 0;
        }
        while (i < n)
        {
            if (buf[i] != 0x47) { i++; continue; } // втрачена синхронізація — шукаємо наступний пакет
            if (n - i < Pkt) { Buffer.BlockCopy(buf, i, pend, 0, n - i); pendLen = n - i; break; }
            Packet(buf, i, o); i += Pkt;
        }
        return o.ToArray();
    }

    void Packet(byte[] b, int at, MemoryStream o)
    {
        int pid = ((b[at + 1] & 0x1f) << 8) | b[at + 2];
        bool pusi = (b[at + 1] & 0x40) != 0;
        int afc = (b[at + 3] >> 4) & 3;
        int p = at + 4;
        if ((afc & 2) != 0) p += 1 + b[at + 4];
        int end = at + Pkt;
        if (pid == 0 && pusi && p < end) { p += 1 + b[p]; if (p + 12 <= end) pmtPid = ((b[p + 10] & 0x1f) << 8) | b[p + 11]; }
        else if (pid == pmtPid && pusi && p < end)
        {
            var fixedPmt = FixPmt(b, at);
            if (fixedPmt != null) { o.Write(fixedPmt, 0, Pkt); return; }
        }
        else if (pid == audioPid && audioPid >= 0)
        {
            if ((afc & 1) == 0 || p >= end) return;
            if (pusi) { FinishPes(o); pes.SetLength(0); }
            pes.Write(b, p, end - p);
            return;
        }
        else if (pid == videoPid && pusi && (afc & 1) != 0) VideoPes(b, p, end);
        o.Write(b, at, Pkt);
    }

    // PMT: тип 0x90/0x91 → 0x06 + дескриптор реєстрації «BSSD» (SMPTE 302M). null — змінювати нічого.
    byte[] FixPmt(byte[] b, int at)
    {
        int p = at + 4;
        if ((((b[at + 3] >> 4) & 3) & 2) != 0) p += 1 + b[at + 4];
        int ptr = b[p]; int s = p + 1 + ptr; // початок секції
        if (s + 12 > at + Pkt || b[s] != 0x02) return null;
        int secLen = ((b[s + 1] & 0x0f) << 8) | b[s + 2];
        int secEnd = s + 3 + secLen; // включно з CRC
        if (secEnd > at + Pkt) return null;
        int pil = ((b[s + 10] & 0x0f) << 8) | b[s + 11];
        var body = new MemoryStream();
        body.Write(b, s + 3, 9 + pil); // від program_number до кінця програмних дескрипторів
        int q = s + 12 + pil; bool changed = false;
        while (q + 5 <= secEnd - 4)
        {
            int type = b[q], epid = ((b[q + 1] & 0x1f) << 8) | b[q + 2], il = ((b[q + 3] & 0x0f) << 8) | b[q + 4];
            if (type == 0x90 || type == 0x91) // 0x90 — 8 кГц (C530WS), 0x91 — 16 кГц (C520WS)
            {
                audioPid = epid; changed = true;
                body.WriteByte(0x06); body.WriteByte(b[q + 1]); body.WriteByte(b[q + 2]);
                int nl = il + 6;
                body.WriteByte((byte)(0xf0 | (nl >> 8))); body.WriteByte((byte)nl);
                body.Write(new byte[] { 0x05, 0x04, (byte)'B', (byte)'S', (byte)'S', (byte)'D' }, 0, 6);
                body.Write(b, q + 5, il);
            }
            else
            {
                if (type == 0x1b || type == 0x24 || type == 0x02) videoPid = epid; // H.264 / H.265 / MPEG-2
                body.Write(b, q, 5 + il);
            }
            q += 5 + il;
        }
        if (!changed) return null;
        var bd = body.ToArray();
        int newLen = bd.Length + 4;
        var sec = new byte[3 + newLen];
        sec[0] = 0x02; sec[1] = (byte)((b[s + 1] & 0xf0) | (newLen >> 8)); sec[2] = (byte)newLen;
        Buffer.BlockCopy(bd, 0, sec, 3, bd.Length);
        uint crc = Crc32(sec, 0, sec.Length - 4);
        sec[sec.Length - 4] = (byte)(crc >> 24); sec[sec.Length - 3] = (byte)(crc >> 16); sec[sec.Length - 2] = (byte)(crc >> 8); sec[sec.Length - 1] = (byte)crc;
        var outp = new byte[Pkt];
        for (int i = 0; i < Pkt; i++) outp[i] = 0xff;
        outp[0] = 0x47; outp[1] = (byte)(b[at + 1] & 0x5f); outp[2] = b[at + 2]; outp[3] = (byte)(0x10 | (b[at + 3] & 0x0f));
        outp[4] = 0; // pointer_field
        if (5 + sec.Length > Pkt) return null;
        Buffer.BlockCopy(sec, 0, outp, 5, sec.Length);
        return outp;
    }

    void FinishPes(MemoryStream o)
    {
        var d = pes.GetBuffer(); int len = (int)pes.Length;
        if (len < 9 || d[0] != 0 || d[1] != 0 || d[2] != 1) return;
        int hl = d[8];
        if (9 + hl > len) return;
        long pts = -1;
        if ((d[7] & 0x80) != 0 && hl >= 5)
            pts = ((long)(d[9] & 0x0e) << 29) | ((long)d[10] << 22) | ((long)(d[11] & 0xfe) << 14) | ((long)d[12] << 7) | ((long)d[13] >> 1);
        var samples = new byte[len - 9 - hl];
        Buffer.BlockCopy(d, 9 + hl, samples, 0, samples.Length);
        if (pts < 0 || samples.Length == 0) return;
        Vote(samples);
        if (prevSamples != null && rate == 0)
        {
            long dt = (pts - prevPts) & ((1L << 33) - 1);
            if (dt > 0)
            {
                double r = prevSamples.Length * 90000.0 / dt;
                rate = r < 11000 ? 8000 : r < 20000 ? 16000 : r < 28000 ? 24000 : 32000;
            }
        }
        if (prevSamples != null && rate > 0) EmitPes(o, prevSamples, AudioPts(prevPts, prevSamples.Length));
        prevSamples = samples; prevPts = pts;
    }

    // Мітки часу звуку. Камера інколи стрибає PTS звуку на кілька секунд уперед, хоча самі відліки йдуть без пропусків
    // (C530WS: +4,2 с посеред запису). VLC тоді чекає «майбутній» звук, і картинка застигає до кінця відтворення.
    // Тож PTS рахуємо самі — від першого PTS і кількості відліків — і звіряємо з відео: заново прив'язуємося
    // лише тоді, коли наш лічильник розійшовся з відео, а PTS камери з ним узгоджений (новий відрізок, перемотка).
    long clock = -1, lastVideoPts = -1;
    const long Wrap = 1L << 33;
    static long Diff(long a, long b) { long d = (a - b) & (Wrap - 1); return d >= Wrap / 2 ? d - Wrap : d; }
    long AudioPts(long src, int count)
    {
        if (clock < 0) clock = src;
        else if (Math.Abs(Diff(src, clock)) > 45000) // розбіжність понад 0,5 с
        {
            bool oursOk = lastVideoPts < 0 || Math.Abs(Diff(clock, lastVideoPts)) < 180000;
            bool srcOk = lastVideoPts < 0 || Math.Abs(Diff(src, lastVideoPts)) < 180000;
            if (lastVideoPts < 0 || srcOk || !oursOk) clock = srcOk || lastVideoPts < 0 ? src : lastVideoPts;
        }
        long pts = clock;
        clock = (clock + (long)count * 90000 / rate) & (Wrap - 1);
        return pts;
    }

    void VideoPes(byte[] b, int p, int end)
    {
        if (p + 14 > end || b[p] != 0 || b[p + 1] != 0 || b[p + 2] != 1 || (b[p + 7] & 0x80) == 0) return;
        lastVideoPts = ((long)(b[p + 9] & 0x0e) << 29) | ((long)b[p + 10] << 22) | ((long)(b[p + 11] & 0xfe) << 14) | ((long)b[p + 12] << 7) | ((long)b[p + 13] >> 1);
    }

    static readonly short[] Ulaw = BuildUlaw();
    static short[] BuildUlaw()
    {
        var t = new short[256];
        for (int i = 0; i < 256; i++)
        {
            int u = ~i & 0xff;
            int sign = u & 0x80, exp = (u >> 4) & 7, man = u & 0x0f;
            int v = (((man << 3) + 0x84) << exp) - 0x84;
            t[i] = (short)(sign != 0 ? -v : v);
        }
        return t;
    }
    static readonly short[] Alawt = BuildAlaw();
    static short[] BuildAlaw()
    {
        var t = new short[256];
        for (int i = 0; i < 256; i++)
        {
            int a = i ^ 0x55;
            int seg = (a >> 4) & 7, v = (a & 0x0f) << 4;
            v = seg == 0 ? v + 8 : seg == 1 ? v + 0x108 : (v + 0x108) << (seg - 1);
            t[i] = (short)((a & 0x80) != 0 ? v : -v);
        }
        return t;
    }
    static readonly byte[] Rev = BuildRev();
    static byte[] BuildRev() { var r = new byte[256]; for (int i = 0; i < 256; i++) { int x = 0; for (int k = 0; k < 8; k++) if ((i & (1 << k)) != 0) x |= 0x80 >> k; r[i] = (byte)x; } return r; }

    // Фільтр для підняття частоти: sinc з вікном Блекмана, зріз на 0,45 від вхідної частоти (3,6 кГц для 8 кГц).
    // Taps відліків входу на кожен вихідний; історія переходить між PES, тож на їхніх межах немає клацань.
    const int Taps = 16;
    float[] taps, hist; int tapsUp, histPos;
    static float[] Lowpass(int up)
    {
        int n = Taps * up; var h = new float[n];
        double fc = 0.45 / up, c = (n - 1) / 2.0;
        for (int i = 0; i < n; i++)
        {
            double x = i - c;
            double sinc = x == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
            double win = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (n - 1));
            h[i] = (float)(sinc * win * up);
        }
        return h;
    }

    void EmitPes(MemoryStream o, byte[] ulaw, long pts)
    {
        int up = 48000 / rate;
        int pairs = ulaw.Length * up;
        int size = pairs * 5;
        var pl = new byte[4 + size];
        // Заголовок AES3: розмір, 2 канали, 16 біт.
        pl[0] = (byte)(size >> 8); pl[1] = (byte)size; pl[2] = 0; pl[3] = 0;
        int w = 4;
        var tab = Alaw ? Alawt : Ulaw;
        if (taps == null || tapsUp != up) { taps = Lowpass(up); tapsUp = up; hist = new float[Taps]; histPos = 0; }
        for (int i = 0; i < ulaw.Length; i++)
        {
            hist[histPos] = tab[ulaw[i]];
            for (int k = 0; k < up; k++)
            {
                // Багатофазний фільтр: відліки між вихідними точками рахуються через низькочастотний фільтр,
                // а не лінійно — лінійна інтерполяція лишала дзеркальні частоти 4–8 кГц, які чути як скрип.
                float acc = 0;
                for (int j = 0, h = histPos; j < Taps; j++, h = h == 0 ? Taps - 1 : h - 1) acc += taps[k + j * up] * hist[h];
                int v = (int)Math.Round(acc);
                if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
                int s = v & 0xffff;
                pl[w] = Rev[s & 0xff]; pl[w + 1] = Rev[s >> 8];
                pl[w + 2] = Rev[(s & 0x0f) << 4];
                pl[w + 3] = Rev[(s >> 4) & 0xff];
                pl[w + 4] = Rev[(s >> 12) & 0x0f];
                w += 5;
            }
            histPos = (histPos + 1) % Taps;
        }
        // PES (private_stream_1) з тим самим PTS.
        int pesLen = 3 + 5 + pl.Length;
        var hdr = new byte[14];
        hdr[0] = 0; hdr[1] = 0; hdr[2] = 1; hdr[3] = 0xbd;
        if (pesLen <= 0xffff) { hdr[4] = (byte)(pesLen >> 8); hdr[5] = (byte)pesLen; }
        hdr[6] = 0x80; hdr[7] = 0x80; hdr[8] = 5;
        hdr[9] = (byte)(0x21 | ((pts >> 29) & 0x0e)); hdr[10] = (byte)(pts >> 22); hdr[11] = (byte)(0x01 | ((pts >> 14) & 0xfe));
        hdr[12] = (byte)(pts >> 7); hdr[13] = (byte)(0x01 | ((pts << 1) & 0xfe));
        var all = new byte[hdr.Length + pl.Length];
        Buffer.BlockCopy(hdr, 0, all, 0, hdr.Length); Buffer.BlockCopy(pl, 0, all, hdr.Length, pl.Length);
        // Нарізка на пакети TS; останній доповнюється полем адаптації.
        int pos = 0; bool first = true;
        var pk = new byte[Pkt];
        while (pos < all.Length)
        {
            int left = all.Length - pos;
            pk[0] = 0x47; pk[1] = (byte)((first ? 0x40 : 0) | ((audioPid >> 8) & 0x1f)); pk[2] = (byte)audioPid;
            int cap = Pkt - 4;
            if (left >= cap)
            {
                pk[3] = (byte)(0x10 | (cc & 0x0f));
                Buffer.BlockCopy(all, pos, pk, 4, cap); pos += cap;
            }
            else
            {
                int afLen = cap - left - 1; // байт довжини поля адаптації не рахується
                pk[3] = (byte)(0x30 | (cc & 0x0f));
                pk[4] = (byte)afLen;
                if (afLen > 0) { pk[5] = 0; for (int i = 6; i < 5 + afLen; i++) pk[i] = 0xff; }
                Buffer.BlockCopy(all, pos, pk, 5 + afLen, left); pos += left;
            }
            cc++; first = false;
            o.Write(pk, 0, Pkt);
        }
    }

    static uint[] crcTable;
    static uint Crc32(byte[] d, int off, int len)
    {
        if (crcTable == null)
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i << 24; for (int k = 0; k < 8; k++) c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1; t[i] = c; }
            crcTable = t;
        }
        uint crc = 0xffffffff;
        for (int i = off; i < off + len; i++) crc = (crc << 8) ^ crcTable[((crc >> 24) ^ d[i]) & 0xff];
        return crc;
    }
}

// Читання потоку камери вже з переписаним звуком (вихід буває більшим за вхід, тож надлишок чекає наступного виклику).
sealed class TsAudioReader
{
    readonly TapoStream src;
    readonly TsAudioFix fix = new TsAudioFix();
    readonly byte[] inBuf = new byte[1 << 16];
    byte[] outBuf = new byte[0]; int outPos;
    public TsAudioReader(TapoStream src) { this.src = src; }

    public int Read(byte[] buf, int off, int count)
    {
        while (outPos >= outBuf.Length)
        {
            int n = src.Read(inBuf, 0, inBuf.Length);
            if (n <= 0) return n;
            outBuf = fix.Process(inBuf, n); outPos = 0;
        }
        int k = Math.Min(count, outBuf.Length - outPos);
        Buffer.BlockCopy(outBuf, outPos, buf, off, k); outPos += k;
        return k;
    }
}
