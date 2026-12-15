// Відео з libvlc у власну пам'ять і малювання в Avalonia: так поверх відео можна класти будь-які написи
// (вікна VLC у Windows і macOS малюються поверх усього, і накладки під ними не видно).
// Зум і зсув — просто вибір частини кадру при малюванні, без перезапуску VLC.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

class VideoSurface : Avalonia.Controls.Control
{
    // ---- кадри від VLC (його потоки) ----
    readonly object gate = new object();
    IntPtr[] bufs = new IntPtr[2];
    int writeIdx, latest = -1;
    uint fw, fh, pitch;
    volatile bool frameDirty, posted;
    WriteableBitmap bitmap;
    readonly LibVlc.LockCb lockCb;
    readonly LibVlc.UnlockCb unlockCb;
    readonly LibVlc.DisplayCb displayCb;
    readonly LibVlc.FormatCb formatCb;
    readonly LibVlc.CleanupCb cleanupCb;
    GCHandle self;

    // Зум. Zoom == 0: весь кадр (з полями). Zoom >= 1: кадр покриває всю площу. Cx, Cy — частки кадру в центрі.
    public double Zoom, Cx = 0.5, Cy = 0.5;
    public double MaxZoom = 6;

    public event Action FirstFrame;
    public bool HasFrame { get { return bitmap != null; } }
    public uint SourceWidth { get { return fw; } }
    public uint SourceHeight { get { return fh; } }

    public VideoSurface()
    {
        lockCb = Lock; unlockCb = Unlock; displayCb = Display; formatCb = Format; cleanupCb = Cleanup;
        self = GCHandle.Alloc(this, GCHandleType.Weak);
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.MediumQuality);
    }

    // Під'єднати плеєр (до play). Делегати живуть разом із цим контролом.
    public void Attach(IntPtr player)
    {
        LibVlc.libvlc_video_set_format_callbacks(player, formatCb, cleanupCb);
        LibVlc.libvlc_video_set_callbacks(player, lockCb, unlockCb, displayCb, IntPtr.Zero);
    }

    // Новий потік: старий кадр прибираємо (покаже заставку, доки не прийде перший кадр).
    public void Clear()
    {
        Dispatcher.UIThread.Post(() => { bitmap = null; InvalidateVisual(); });
    }

    uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines)
    {
        // RV32: 4 байти на піксель, у пам'яті B, G, R, X — те саме, що Bgra8888.
        Marshal.Copy(new byte[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
        lock (gate)
        {
            Free();
            fw = width; fh = height; pitch = width * 4;
            for (int i = 0; i < 2; i++) bufs[i] = Marshal.AllocHGlobal((int)(pitch * fh));
            writeIdx = 0; latest = -1;
        }
        Marshal.WriteInt32(pitches, (int)pitch);
        Marshal.WriteInt32(lines, (int)height);
        return 1;
    }

    void Cleanup(IntPtr opaque) { }

    IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        IntPtr b;
        lock (gate) b = bufs[writeIdx];
        Marshal.WriteIntPtr(planes, b);
        return IntPtr.Zero;
    }

    void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes) { }

    void Display(IntPtr opaque, IntPtr picture)
    {
        lock (gate) { latest = writeIdx; writeIdx = 1 - writeIdx; frameDirty = true; }
        if (posted) return;
        posted = true;
        Dispatcher.UIThread.Post(CopyFrame, DispatcherPriority.Render);
    }

    void Free()
    {
        for (int i = 0; i < 2; i++) if (bufs[i] != IntPtr.Zero) { Marshal.FreeHGlobal(bufs[i]); bufs[i] = IntPtr.Zero; }
    }

    // UI-потік: найсвіжіший кадр — у bitmap.
    void CopyFrame()
    {
        posted = false;
        bool first = false;
        lock (gate)
        {
            if (!frameDirty || latest < 0 || bufs[latest] == IntPtr.Zero) return;
            frameDirty = false;
            if (bitmap == null || bitmap.PixelSize.Width != fw || bitmap.PixelSize.Height != fh)
            {
                first = bitmap == null;
                bitmap = new WriteableBitmap(new PixelSize((int)fw, (int)fh), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (var fb = bitmap.Lock())
            {
                unsafe
                {
                    if (fb.RowBytes == pitch) Buffer.MemoryCopy((void*)bufs[latest], (void*)fb.Address, (long)fb.RowBytes * fh, (long)pitch * fh);
                    else
                        for (int y = 0; y < fh; y++)
                            Buffer.MemoryCopy((byte*)bufs[latest] + y * pitch, (byte*)fb.Address + y * fb.RowBytes, fb.RowBytes, Math.Min(pitch, (uint)fb.RowBytes));
                }
            }
        }
        InvalidateVisual();
        if (first && FirstFrame != null) FirstFrame();
    }

    // Плеєр зупинено й звільнено: буфери більше не потрібні.
    public void ReleaseBuffers()
    {
        lock (gate) { Free(); latest = -1; }
    }

    // Прямокутник кадру на екрані (без зуму — вписаний з полями; із зумом — більший за контрол).
    public Rect FrameRect()
    {
        double W = Bounds.Width, H = Bounds.Height;
        if (fw == 0 || fh == 0) return new Rect(0, 0, W, H);
        if (Zoom < 1)
        {
            double s = Math.Min(W / fw, H / fh), w = fw * s, h = fh * s;
            return new Rect((W - w) / 2, (H - h) / 2, w, h);
        }
        double z = Math.Min(Zoom, MaxZoom);
        double sc = Math.Max(W / fw, H / fh) * z, ww = fw * sc, hh = fh * sc;
        double x = W / 2 - Cx * ww, y = H / 2 - Cy * hh;
        x = Math.Max(W - ww, Math.Min(0, x)); y = Math.Max(H - hh, Math.Min(0, y));
        Cx = (W / 2 - x) / ww; Cy = (H / 2 - y) / hh;
        return new Rect(x, y, ww, hh);
    }

    // Видима частина кадру в межах контролу.
    public Rect VisibleRect()
    {
        var r = FrameRect();
        return r.Intersect(new Rect(Bounds.Size));
    }

    // Колесо: точка під курсором лишається на місці.
    public bool ZoomAt(Point p, double delta)
    {
        if (fw == 0) return false;
        var r = FrameRect();
        double u = Math.Max(0, Math.Min(1, (p.X - r.X) / r.Width)), v = Math.Max(0, Math.Min(1, (p.Y - r.Y) / r.Height));
        double nz;
        if (Zoom < 1) { if (delta <= 0) return false; nz = 1; }
        else
        {
            nz = Zoom * Math.Pow(1.25, delta);
            if (nz < 1) { Zoom = 0; InvalidateVisual(); return true; }
            nz = Math.Min(MaxZoom, nz);
        }
        Zoom = nz;
        double W = Bounds.Width, H = Bounds.Height;
        double sc = Math.Max(W / fw, H / fh) * Zoom, ww = fw * sc, hh = fh * sc;
        Cx = (W / 2 - (p.X - u * ww)) / ww; Cy = (H / 2 - (p.Y - v * hh)) / hh;
        InvalidateVisual();
        return true;
    }

    public void Pan(double startCx, double startCy, double dx, double dy)
    {
        if (Zoom < 1 || fw == 0) return;
        double W = Bounds.Width, H = Bounds.Height;
        double sc = Math.Max(W / fw, H / fh) * Zoom;
        Cx = startCx - dx / (fw * sc); Cy = startCy - dy / (fh * sc);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        var bmp = bitmap;
        if (bmp == null) return;
        var r = FrameRect();
        context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), r);
    }

    // Знімок того, що зараз на екрані (повний кадр), у JPEG/PNG.
    public bool Save(string path)
    {
        var bmp = bitmap;
        if (bmp == null) return false;
        try { bmp.Save(path); return true; } catch { return false; }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
    }
}
