// Легкий переглядач RTSP-камер (Tapo та сумісні).
// Збирається вбудованим компілятором .NET Framework, відео декодує встановлений VLC (libvlc 3.x).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Напис поверх відео на темній підкладці.
class Tag : Control
{
    Color dot = Color.Empty;
    readonly byte alpha; // 255 — непрозорий; менше — напівпрозорий (дочірнє «шарувате» вікно, Windows 8+)
    readonly bool rounded; // заокруглені кути: кути зафарбовані ключовим кольором, який вікно робить прозорим
    public static readonly Color Key = Color.FromArgb(1, 0, 1);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    public static uint ColorRef(Color c) { return (uint)(c.R | (c.G << 8) | (c.B << 16)); }
    public Tag() : this(255) { }
    public Tag(byte alpha) : this(alpha, false) { }
    public Tag(byte alpha, bool rounded)
    {
        this.alpha = alpha; this.rounded = rounded;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Font = new Font("Segoe UI Semibold", 9f);
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.White;
    }
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; if (alpha < 255 || rounded) p.ExStyle |= 0x80000; return p; } // WS_EX_LAYERED
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (alpha < 255 || rounded) SetLayeredWindowAttributes(Handle, ColorRef(Key), alpha, (uint)((alpha < 255 ? 2 : 0) | (rounded ? 1 : 0))); // LWA_ALPHA | LWA_COLORKEY
    }
    public void Set(string label, Color dotColor, Color textColor)
    {
        if (Text == label && dot == dotColor && ForeColor == textColor) return;
        Text = label; dot = dotColor; ForeColor = textColor;
        var sz = TextRenderer.MeasureText(Text, Font);
        int d = dot.IsEmpty ? 0 : Font.Height / 2 + 1 + 4;
        Size = new Size(sz.Width + d + (rounded ? 16 : 8), Font.Height + 8);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (rounded)
        {
            g.Clear(Key);
            float d = Height - 2;
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            using (var bg = new SolidBrush(BackColor))
            {
                path.AddArc(0, 0, d, d, 90, 180); path.AddArc(Width - 1 - d, 0, d, d, 270, 180); path.CloseFigure();
                g.FillPath(bg, path);
            }
        }
        else g.Clear(BackColor);
        int x = rounded ? 6 : 4;
        if (!dot.IsEmpty)
        {
            int d = Font.Height / 2 + 1;
            int dx = rounded ? 9 : 6;
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, dx, (Height - d) / 2, d, d);
            x = dx + d + 4;
        }
        TextRenderer.DrawText(g, Text, Font, new Point(x, (Height - Font.Height) / 2 - 1), ForeColor);
    }
}

// Замок доступу до записів камери без фону (червоний — вхід заблоковано, поруч хвилини до скидання; помаранчевий — пароль не прийнято).
// Фон зафарбовано ключовим кольором, який шарувате вікно робить прозорим, тож над відео видно лише замок і цифри.
class LockTag : Control
{
    Color color;
    public LockTag()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Font = new Font("Segoe UI Semibold", 9.5f);
        BackColor = global::Tag.Key;
        Visible = false;
    }
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80000; return p; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        global::Tag.SetLayeredWindowAttributes(Handle, global::Tag.ColorRef(global::Tag.Key), 255, 1); // LWA_COLORKEY
    }
    public void Set(string label, Color c)
    {
        if (Text == label && color == c && Width > 0) return;
        Text = label ?? ""; color = c;
        int tw = Text.Length > 0 ? TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 3 : 0;
        Size = new Size(18 + tw, Font.Height + 8);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(global::Tag.Key);
        // Без згладжування: напівпрозорих пікселів з ключовим кольором шарувате вікно не має.
        int h = Height, bw = 12, bh = 9, bx = 2, by = h / 2 - 2;
        using (var pen = new Pen(color, 2))
        using (var br = new SolidBrush(color))
        {
            g.DrawArc(pen, bx + 2, by - 7, bw - 4, 12, 180, 180);
            g.DrawLine(pen, bx + 2, by - 2, bx + 2, by); g.DrawLine(pen, bx + bw - 2, by - 2, bx + bw - 2, by);
            g.FillRectangle(br, bx, by, bw, bh);
            if (Text.Length > 0)
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
                var sz = g.MeasureString(Text, Font);
                g.DrawString(Text, Font, br, bx + bw + 3, (h - sz.Height) / 2f);
            }
        }
    }
}

enum IconKind { Fullscreen, Mute, Ptz, Settings, Snapshot }

// Кругла кнопка-значок поверх відео (правий нижній кут вікна).
class IconButton : Control
{
    public readonly IconKind Kind;
    public bool On; // Fullscreen: увімкнено; Mute: звук вимкнено; Ptz: джойстик відкритий
    bool hover;
    public IconButton(IconKind kind, string tip)
    {
        Kind = kind;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(40, 40);
        BackColor = Color.FromArgb(24, 24, 24);
        Cursor = Cursors.Hand;
        new ToolTip().SetToolTip(this, tip);
    }
    public void SetOn(bool on) { if (On != on) { On = on; Invalidate(); } }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        bool active = Kind == IconKind.Ptz && On;
        g.Clear(hover ? Color.FromArgb(60, 60, 60) : active ? Color.FromArgb(45, 45, 45) : BackColor);
        int w = Width, h = Height;
        using (var pen = new Pen(Color.White, 2))
        using (var fill = new SolidBrush(Color.White))
        {
            if (Kind == IconKind.Fullscreen)
            {
                int m = 11, L = 7;
                Point[][] c = On
                    ? new[] {
                        new[] { new Point(m + L, m), new Point(m + L, m + L), new Point(m, m + L) },
                        new[] { new Point(w - m - L, m), new Point(w - m - L, m + L), new Point(w - m, m + L) },
                        new[] { new Point(m, h - m - L), new Point(m + L, h - m - L), new Point(m + L, h - m) },
                        new[] { new Point(w - m, h - m - L), new Point(w - m - L, h - m - L), new Point(w - m - L, h - m) } }
                    : new[] {
                        new[] { new Point(m, m + L), new Point(m, m), new Point(m + L, m) },
                        new[] { new Point(w - m - L, m), new Point(w - m, m), new Point(w - m, m + L) },
                        new[] { new Point(m, h - m - L), new Point(m, h - m), new Point(m + L, h - m) },
                        new[] { new Point(w - m, h - m - L), new Point(w - m, h - m), new Point(w - m - L, h - m) } };
                foreach (var p in c) g.DrawLines(pen, p);
            }
            else if (Kind == IconKind.Mute)
            {
                // Динамік.
                g.FillPolygon(fill, new[] { new Point(10, 16), new Point(15, 16), new Point(21, 10), new Point(21, 30), new Point(15, 24), new Point(10, 24) });
                if (On)
                {
                    g.DrawLine(pen, 25, 15, 32, 25); g.DrawLine(pen, 32, 15, 25, 25);
                }
                else
                {
                    g.DrawArc(pen, 19, 14, 8, 12, -55, 110);
                    g.DrawArc(pen, 18, 10, 14, 20, -55, 110);
                }
            }
            else if (Kind == IconKind.Snapshot)
            {
                // Фотоапарат.
                using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    path.AddLines(new[] { new Point(9, 15), new Point(15, 15), new Point(17, 11), new Point(23, 11), new Point(25, 15), new Point(31, 15), new Point(31, 29), new Point(9, 29) });
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                g.DrawEllipse(pen, 15, 17, 10, 10);
            }
            else if (Kind == IconKind.Settings)
            {
                // Шестерня: 8 зубців навколо кола.
                float cx = w / 2f, cy = h / 2f;
                var pts = new PointF[32];
                for (int i = 0; i < 32; i++)
                {
                    double a = (i - 1.5) * Math.PI / 16;
                    float r = (i / 2) % 2 == 0 ? 12.5f : 9.5f;
                    pts[i] = new PointF(cx + (float)(r * Math.Cos(a)), cy + (float)(r * Math.Sin(a)));
                }
                g.FillPolygon(fill, pts);
                using (var hole = new SolidBrush(hover ? Color.FromArgb(60, 60, 60) : BackColor)) g.FillEllipse(hole, cx - 4.5f, cy - 4.5f, 9, 9);
            }
            else
            {
                // Джойстик: коло і чотири стрілки.
                g.DrawEllipse(pen, 15, 15, 10, 10);
                g.FillPolygon(fill, new[] { new Point(20, 6), new Point(16, 11), new Point(24, 11) });
                g.FillPolygon(fill, new[] { new Point(20, 34), new Point(16, 29), new Point(24, 29) });
                g.FillPolygon(fill, new[] { new Point(6, 20), new Point(11, 16), new Point(11, 24) });
                g.FillPolygon(fill, new[] { new Point(34, 20), new Point(29, 16), new Point(29, 24) });
            }
        }
    }
}

// Джойстик повороту: натисни й тримай, напрямок і швидкість — від центру до курсора.
class Joystick : Control
{
    public Ptz Ptz;
    bool pressed;
    PointF knob; // -1..1
    DateTime lastSend = DateTime.MinValue;
    public Joystick()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(170, 170);
        BackColor = Color.FromArgb(24, 24, 24);
        Cursor = Cursors.Hand;
    }
    PointF Vec(Point p)
    {
        float r = Width / 2f - 14, cx = Width / 2f, cy = Height / 2f;
        float x = (p.X - cx) / r, y = (p.Y - cy) / r;
        float len = (float)Math.Sqrt(x * x + y * y);
        if (len > 1) { x /= len; y /= len; }
        return new PointF(x, y);
    }
    void Send(bool force)
    {
        if (Ptz == null) return;
        if (!force && (DateTime.Now - lastSend).TotalMilliseconds < 150) return;
        lastSend = DateTime.Now;
        // Квадрат дає точне керування на малій швидкості.
        double sx = Math.Sign(knob.X) * Math.Min(1, knob.X * knob.X * 1.2 + 0.15);
        double sy = Math.Sign(-knob.Y) * Math.Min(1, knob.Y * knob.Y * 1.2 + 0.15);
        if (Math.Abs(knob.X) < 0.2) sx = 0; // мертва зона, щоб рух по одній осі був рівним
        if (Math.Abs(knob.Y) < 0.2) sy = 0;
        Ptz.Move(sx, sy);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        pressed = true; knob = Vec(e.Location); Send(true); Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!pressed) return;
        knob = Vec(e.Location); Send(false); Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e) { Release(); }
    protected override void OnResize(EventArgs e)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath(); path.AddEllipse(0, 0, Width, Height);
        Region = new Region(path); base.OnResize(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e) { Release(); base.OnMouseCaptureChanged(e); }
    protected override void OnVisibleChanged(EventArgs e) { if (!Visible) Release(); base.OnVisibleChanged(e); }
    void Release()
    {
        if (!pressed) return;
        pressed = false; knob = PointF.Empty;
        if (Ptz != null) Ptz.Stop();
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Black);
        float cx = Width / 2f, cy = Height / 2f, r = Width / 2f - 2;
        using (var b = new SolidBrush(BackColor)) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
        using (var pen = new Pen(Color.FromArgb(90, 90, 90), 1.5f)) g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
        using (var a = new SolidBrush(Color.FromArgb(200, 200, 200)))
        {
            float d = r - 14, s = 8;
            g.FillPolygon(a, new[] { new PointF(cx, cy - d - s), new PointF(cx - s, cy - d + s / 2), new PointF(cx + s, cy - d + s / 2) });
            g.FillPolygon(a, new[] { new PointF(cx, cy + d + s), new PointF(cx - s, cy + d - s / 2), new PointF(cx + s, cy + d - s / 2) });
            g.FillPolygon(a, new[] { new PointF(cx - d - s, cy), new PointF(cx - d + s / 2, cy - s), new PointF(cx - d + s / 2, cy + s) });
            g.FillPolygon(a, new[] { new PointF(cx + d + s, cy), new PointF(cx + d - s / 2, cy - s), new PointF(cx + d - s / 2, cy + s) });
        }
        float kr = 22, kx = cx + knob.X * (r - 14 - kr / 2), ky = cy + knob.Y * (r - 14 - kr / 2);
        using (var k = new SolidBrush(pressed ? Color.FromArgb(255, 60, 60) : Color.FromArgb(120, 120, 120))) g.FillEllipse(k, kx - kr, ky - kr, 2 * kr, 2 * kr);
        if (Ptz != null && Ptz.LastError != null)
            TextRenderer.DrawText(g, "немає зв'язку з PTZ", Font, new Rectangle(0, Height - 22, Width, 18), Color.Orange, TextFormatFlags.HorizontalCenter);
    }
}

// Одна плитка: відео + написи поверх нього. Сама стежить за потоком і перепідключається.
class CameraView : Panel
{
    readonly Tag badge, title, rec;
    readonly LockTag lockTag = new LockTag(); // стан доступу до записів з карти (пароль акаунта Tapo)
    // Позначки розпізнавання (людина, авто, тварина) угорі ліворуч, кожна свого кольору.
    readonly Tag[] marks = new Tag[3];
    public static readonly string[] MarkNames = { "Людина", "Авто", "Тварина" };
    // Тварини — фіолетові: зелений колір має рамка камери, з якої йде звук.
    public static readonly Color[] MarkColors = { Color.FromArgb(235, 120, 20), Color.FromArgb(30, 120, 235), Color.FromArgb(150, 80, 220) };
    // Рамка навколо кадру кольору того, кого бачить камера (координат об'єкта камера не надсилає, тож обводимо весь кадр).
    readonly Panel[] frame = new Panel[4];
    const int FrameWidth = 4;
    // Зелена рамка по краю плитки: з цієї камери зараз звук.
    readonly Panel[] sel = new Panel[4];
    const int SelWidth = 3;
    public static readonly Color SelColor = Color.FromArgb(40, 220, 90);
    bool selected;
    public readonly Panel Video;
    public readonly Camera Cam;
    readonly IntPtr vlc;
    readonly string url;
    readonly double maxZoom;
    // Чи потрібен звук: одна камера на весь екран або вибрана кліком у сітці.
    // Звук декодується лише коли його слухають (не вимкнено) — решта плиток іде з :no-audio.
    volatile bool audio, hasAudio;
    volatile bool muted;
    IntPtr media, player;
    readonly object sync = new object();
    volatile bool wanted, busy;
    bool offline;
    DateTime lastProgress = DateTime.Now, startedAt = DateTime.Now;
    int lastBytes = -1, lastFrames = -1;
    // Коли востаннє з'явився новий кадр: дані можуть іти (звук, службові пакети), а відео — стояти.
    DateTime lastFrameAt = DateTime.Now;
    string status = "";
    public int TitleRightInset; // місце під кнопку повного екрана, якщо вона над цією плиткою

    // Зум. zoom == 0: весь кадр. zoom >= 1: кадр покриває всю плитку. cx, cy — частки кадру в центрі плитки.
    double zoom, cx = 0.5, cy = 0.5;
    uint srcW, srcH;

    // Перетягування збільшеної картинки і власний розпізнавач подвійного кліку.
    Point dragStart; double dragCx, dragCy; bool pressed, dragged;
    DateTime lastDrag = DateTime.MinValue, lastCrop = DateTime.MinValue, lastDown = DateTime.MinValue;
    Point lastDownPt;
    bool clickArmed;

    public event EventHandler DoubleClicked;
    public event EventHandler Clicked; // одинарний клік (не перетягування і не другий клік подвійного)

    public CameraView(IntPtr vlc, Camera cam, string url, double maxZoom, bool audio)
    {
        this.vlc = vlc; Cam = cam; this.url = url; this.maxZoom = maxZoom; this.audio = audio;
        BackColor = Color.FromArgb(18, 18, 18); Padding = new Padding(0); Margin = new Padding(1);
        Video = new Panel { BackColor = Color.Black };
        badge = new Tag(185, true); // «Наживо»: напівпрозора заокруглена підкладка
        title = new Tag(175); // напівпрозорий підпис ліворуч унизу
        rec = new Tag { Visible = false };
        title.Set(cam.Name + "  ·  " + cam.Ip, StatusDot, Color.Gainsboro);
        Video.Paint += PaintPlaceholder;
        title.Resize += (s, e) => PlaceTags();
        for (int i = 0; i < marks.Length; i++)
        {
            marks[i] = new Tag(225) { Visible = false, BackColor = MarkColors[i] };
            marks[i].Set(MarkNames[i], Color.Empty, Color.White);
            Controls.Add(marks[i]);
        }
        for (int i = 0; i < frame.Length; i++) { frame[i] = new Panel { Visible = false }; Controls.Add(frame[i]); }
        for (int i = 0; i < sel.Length; i++) { sel[i] = new Panel { Visible = false, BackColor = SelColor }; Controls.Add(sel[i]); }
        Controls.Add(badge); Controls.Add(title); Controls.Add(rec); Controls.Add(lockTag); Controls.Add(Video);
        foreach (var f in frame) f.BringToFront();
        foreach (var f in sel) f.BringToFront();
        badge.BringToFront(); title.BringToFront(); rec.BringToFront(); lockTag.BringToFront();
        foreach (var m in marks) m.BringToFront();
        Layout += (s, e) => PlaceTags();
        badge.Resize += (s, e) => PlaceTags();
        // Значок «вимкнена / недоступна» стоїть у центрі плитки: при зміні розміру перемальовуємо його цілком,
        // інакше Windows домальовує лише нові краї і значок «рветься».
        Resize += (s, e) => { LayoutVideo(); if (status.Length > 0) Video.Invalidate(); };
        Video.Resize += (s, e) => { if (status.Length > 0) Video.Invalidate(); };

        foreach (Control c in new Control[] { Video, badge, title, rec, lockTag, marks[0], marks[1], marks[2] })
        {
            c.MouseDown += (s, e) => OnDown((Control)s, e);
            c.MouseUp += (s, e) =>
            {
                bool click = clickArmed && !dragged && e.Button == MouseButtons.Left;
                if (dragged) lastDrag = DateTime.Now;
                pressed = false; dragged = false; clickArmed = false;
                if (click && Clicked != null) Clicked(this, EventArgs.Empty);
            };
            c.MouseMove += (s, e) => { if (s == Video) OnDrag(); };
        }
        SetStatus(cam.Enabled ? "підключення…" : "вимкнено");
    }

    // Кадр з плеєра цієї плитки (викликати не з UI-потоку).
    public bool SnapshotNow(string path)
    {
        if (!Monitor.TryEnter(sync, 2000)) return false;
        try { return status.Length == 0 && Snapshots.FromPlayer(player, path); }
        finally { Monitor.Exit(sync); }
    }

    public void SetMuted(bool m)
    {
        muted = m;
        // Плеєр ішов без звуку — перепідключаємо зі звуком (секунда без картинки).
        if (!m && audio && !hasAudio) { Reopen(); return; }
        EnforceAudio();
    }
    // Звук вмикаємо й вимикаємо аудіодоріжкою плеєра, а не libvlc_audio_set_mute: у Windows mute діє на весь
    // аудіосеанс програми, тож після кліку на іншу камеру лишався звук і з попередньої.
    int audioTrack = -1;
    void EnforceAudio()
    {
        if (!Monitor.TryEnter(sync)) return;
        try
        {
            if (player == IntPtr.Zero || !hasAudio) return;
            int cur = LibVlc.libvlc_audio_get_track(player);
            if (muted && cur >= 0) { audioTrack = cur; LibVlc.libvlc_audio_set_track(player, -1); }
            else if (!muted && cur < 0 && audioTrack >= 0) LibVlc.libvlc_audio_set_track(player, audioTrack);
        }
        finally { Monitor.Exit(sync); }
    }

    // Вибрана кліком камера сітки: зелена рамка і звук (якщо не вимкнено кнопкою M).
    public void SetActive(bool on, bool mute)
    {
        selected = on;
        foreach (var f in sel) f.Visible = on;
        if (on) { audio = true; SetMuted(mute); }
        else { SetMuted(true); audio = false; }
        PlaceTags();
    }

    void Reopen()
    {
        if (!wanted || !IsHandleCreated) return;
        IntPtr hwnd = Video.Handle;
        ThreadPool.QueueUserWorkItem(_ => Restart(hwnd));
    }

    public void SetMenu(ContextMenuStrip menu)
    {
        Video.ContextMenuStrip = badge.ContextMenuStrip = title.ContextMenuStrip = rec.ContextMenuStrip = lockTag.ContextMenuStrip = menu;
        foreach (var m in marks) m.ContextMenuStrip = menu;
    }

    // Що зараз бачить камера: індекс — Detection (людина, авто, тварина).
    public void SetDetections(bool[] on)
    {
        bool changed = false;
        int first = -1;
        for (int i = 0; i < marks.Length; i++)
        {
            if (on[i] && first < 0) first = i;
            if (marks[i].Visible != on[i]) { marks[i].Visible = on[i]; changed = true; }
        }
        foreach (var f in frame)
        {
            if (first >= 0 && f.BackColor != MarkColors[first]) f.BackColor = MarkColors[first];
            if (f.Visible != (first >= 0)) { f.Visible = first >= 0; changed = true; }
        }
        if (changed) PlaceTags();
    }

    // Де на плитці видно кадр: при зумі — уся плитка, без зуму — вписаний прямокутник з пропорціями відео.
    Rectangle VisibleVideo()
    {
        if (zoom >= 1 || srcW == 0) return new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
        double s = Math.Min(TW / srcW, TH / srcH), w = srcW * s, h = srcH * s;
        return new Rectangle((int)((TW - w) / 2), (int)((TH - h) / 2), (int)w, (int)h);
    }

    public void PlaceTags()
    {
        // Написи — у кутах самого кадру (без чорних полів): стан угорі праворуч, підпис унизу ліворуч.
        var v = VisibleVideo();
        int left = Math.Max(0, v.Left), right = Math.Min(ClientSize.Width, v.Right), top = Math.Max(0, v.Top), bottom = Math.Min(ClientSize.Height, v.Bottom);
        // Підпис не заходить під кнопки в правому нижньому куті вікна.
        int room = Math.Min(right, ClientSize.Width - TitleRightInset) - left - 16;
        // У вузькому кадрі підпис скорочується до назви камери.
        string full = Cam.Name + "  ·  " + Cam.Ip;
        string want = TextRenderer.MeasureText(full, title.Font).Width + 24 <= room ? full : Cam.Name;
        title.Set(want, StatusDot, Color.Gainsboro);
        badge.Location = new Point(right - badge.Width - 8, top + 8);
        int beforeBadge = badge.Left;
        if (lockTag.Visible) { lockTag.Location = new Point(badge.Left - lockTag.Width - 4, top + 8 + (badge.Height - lockTag.Height) / 2); beforeBadge = lockTag.Left; }
        rec.Location = new Point(beforeBadge - rec.Width - 6, top + 8);
        title.Location = new Point(left + 8, bottom - 8 - title.Height);
        int sw = SelWidth, W = ClientSize.Width, H = ClientSize.Height;
        sel[0].Bounds = new Rectangle(0, 0, W, sw);
        sel[1].Bounds = new Rectangle(0, H - sw, W, sw);
        sel[2].Bounds = new Rectangle(0, 0, sw, H);
        sel[3].Bounds = new Rectangle(W - sw, 0, sw, H);
        // Рамка розпізнавання — всередині зеленої, щоб було видно обидві.
        if (selected) { left = Math.Max(left, sw); top = Math.Max(top, sw); right = Math.Min(right, W - sw); bottom = Math.Min(bottom, H - sw); }
        int fw = FrameWidth, fh = bottom - top;
        frame[0].Bounds = new Rectangle(left, top, right - left, fw);
        frame[1].Bounds = new Rectangle(left, bottom - fw, right - left, fw);
        frame[2].Bounds = new Rectangle(left, top, fw, fh);
        frame[3].Bounds = new Rectangle(right - fw, top, fw, fh);
        int x = left + 8;
        foreach (var m in marks)
        {
            if (!m.Visible) continue;
            m.Location = new Point(x, top + 8);
            x += m.Width + 6;
        }
    }

    // Значок замка, якщо камера не пускає до записів з карти (дізнаємось лише з реальних спроб входу).
    public void UpdateAuth()
    {
        var a = TapoClient.AuthOf(Cam.Host);
        string text = null; Color col = Color.Empty;
        if (a.Kind == AuthKind.Locked)
        {
            text = Math.Max(1, (int)Math.Ceiling((a.Until - DateTime.Now).TotalMinutes)) + " хв";
            col = Color.FromArgb(245, 60, 60);
        }
        else if (a.Kind == AuthKind.Rejected)
        {
            text = "";
            col = Color.FromArgb(255, 150, 30);
        }
        bool show = text != null;
        if (show)
        {
            lockTag.Set(text, col);
            if (a.Message != null && a.Message != lockTipText) { lockTip.SetToolTip(lockTag, "Записи з карти: " + a.Message); lockTipText = a.Message; }
        }
        if (lockTag.Visible != show) { lockTag.Visible = show; PlaceTags(); }
        else if (show) PlaceTags();
    }
    readonly ToolTip lockTip = new ToolTip();
    string lockTipText;

    // Позначка запису ліворуч від «Наживо». null — сховати.
    public void SetRecording(string text)
    {
        if (text == null) { if (rec.Visible) rec.Visible = false; return; }
        rec.Set(text, Color.FromArgb(255, 40, 40), Color.FromArgb(255, 120, 120));
        if (!rec.Visible) rec.Visible = true;
        PlaceTags();
    }

    void OnDown(Control s, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        clickArmed = false;
        if (s == Video) { pressed = true; dragged = false; dragStart = Cursor.Position; dragCx = cx; dragCy = cy; }
        // Вікно VLC всередині панелі ковтає системний подвійний клік, тож розпізнаємо його самі.
        var now = DateTime.Now;
        var pt = s.PointToScreen(e.Location);
        bool dbl = (now - lastDown).TotalMilliseconds <= SystemInformation.DoubleClickTime
            && Math.Abs(pt.X - lastDownPt.X) <= 6 && Math.Abs(pt.Y - lastDownPt.Y) <= 6
            && (now - lastDrag).TotalMilliseconds > SystemInformation.DoubleClickTime;
        lastDown = dbl ? DateTime.MinValue : now; lastDownPt = pt;
        clickArmed = !dbl;
        if (dbl && DoubleClicked != null) BeginInvoke(new Action(() => DoubleClicked(this, EventArgs.Empty)));
    }

    void SetStatus(string s)
    {
        if (s == status) return;
        status = s;
        Action a = () =>
        {
            if (s.Length == 0) badge.Set("Наживо", Color.FromArgb(255, 40, 40), Color.White);
            else badge.Set(char.ToUpper(s[0]) + s.Substring(1), Color.Gray, Color.Silver);
            PlaceTags();
            Video.Invalidate(); // значок «вимкнена / недоступна»
        };
        if (IsHandleCreated && InvokeRequired) BeginInvoke(a); else a();
    }

    // Крапка в підписі: зелена — відео йде, червона — ні.
    Color StatusDot { get { return status.Length == 0 ? Color.FromArgb(60, 200, 90) : Color.FromArgb(230, 50, 50); } }

    // Поки відео немає, на плитці — значок камери з поясненням (VLC малює поверх, коли відео йде).
    void PaintPlaceholder(object sender, PaintEventArgs e)
    {
        if (status.Length == 0) return;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float s = Math.Max(24, Math.Min(90, Math.Min(ClientSize.Width, ClientSize.Height) / 4f));
        float cx = ClientSize.Width / 2f - Video.Left, cy = ClientSize.Height / 2f - Video.Top - s * 0.25f;
        bool off = !Cam.Enabled;
        var col = Color.FromArgb(off ? 70 : 90, off ? 70 : 90, off ? 70 : 90);
        using (var pen = new Pen(col, Math.Max(2, s / 14)) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
        using (var br = new SolidBrush(col))
        {
            // Корпус камери з об'єктивом.
            var body = new RectangleF(cx - s * 0.55f, cy - s * 0.32f, s * 0.8f, s * 0.64f);
            using (var path = RoundRect(body, s * 0.1f)) g.DrawPath(pen, path);
            g.DrawPolygon(pen, new[] { new PointF(body.Right + s * 0.06f, cy - s * 0.12f), new PointF(cx + s * 0.55f, cy - s * 0.28f), new PointF(cx + s * 0.55f, cy + s * 0.28f), new PointF(body.Right + s * 0.06f, cy + s * 0.12f) });
            g.DrawEllipse(pen, body.X + body.Width / 2 - s * 0.14f, cy - s * 0.14f, s * 0.28f, s * 0.28f);
            // Перекреслення.
            using (var slash = new Pen(Video.BackColor, pen.Width * 3)) g.DrawLine(slash, cx - s * 0.62f, cy - s * 0.5f, cx + s * 0.62f, cy + s * 0.5f);
            g.DrawLine(pen, cx - s * 0.62f, cy - s * 0.5f, cx + s * 0.62f, cy + s * 0.5f);
            string text = off ? "Камера вимкнена" : status == "немає зв'язку" ? "Камера недоступна" : "Підключення…";
            using (var f = new Font("Segoe UI", Math.Max(9f, s / 7f)))
            {
                var sz = g.MeasureString(text, f);
                g.DrawString(text, f, br, cx - sz.Width / 2, cy + s * 0.5f);
            }
        }
    }

    static System.Drawing.Drawing2D.GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }

    public void Start()
    {
        if (!Cam.Enabled) { SetStatus("вимкнено"); return; }
        wanted = true; offline = false;
        SetStatus("підключення…");
        IntPtr hwnd = Video.Handle;
        ThreadPool.QueueUserWorkItem(_ => Restart(hwnd));
    }

    public void Stop()
    {
        wanted = false;
        ThreadPool.QueueUserWorkItem(_ => { lock (sync) Release(); });
    }

    // Вимкнена камера: жодних запитів до неї, плитка показує «Вимкнено».
    public void Disable() { Stop(); SetStatus("вимкнено"); Video.Invalidate(); }

    void Release()
    {
        if (player != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(player); LibVlc.libvlc_media_player_release(player); player = IntPtr.Zero; }
        if (media != IntPtr.Zero) { LibVlc.libvlc_media_release(media); media = IntPtr.Zero; }
    }

    void Restart(IntPtr hwnd)
    {
        lock (sync)
        {
            busy = true;
            try
            {
                Release();
                if (!wanted) return;
                media = LibVlc.libvlc_media_new_location(vlc, LibVlc.Utf8(url));
                LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-tcp")); LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":rtsp-frame-buffer-size=" + Config.RtspFrameBuffer));
                LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":network-caching=1000")); // запас на короткі затримки Wi-Fi
                bool withAudio = audio && !muted;
                if (!withAudio) LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":no-audio"));
                hasAudio = withAudio;
                audioTrack = -1;
                player = LibVlc.libvlc_media_player_new_from_media(media);
                LibVlc.libvlc_video_set_mouse_input(player, 0); // миша йде в нашу панель, а не у VLC
                LibVlc.libvlc_video_set_key_input(player, 0);
                LibVlc.libvlc_media_player_set_hwnd(player, hwnd);
                LibVlc.libvlc_media_player_play(player);
                startedAt = lastProgress = lastFrameAt = DateTime.Now; lastBytes = lastFrames = -1;
            }
            finally { busy = false; }
        }
    }

    // Зум без обрізання у VLC: вікно відео стає більшим за плитку й зсувається, а плитка обрізає все, що виходить за її межі.
    // Так картинка завжди заповнює клітинку, і VLC не створює смуг.
    const int MaxSurface = 6144; // межа розміру вікна відео в пікселях (обмежує зум на великих екранах)

    double TW { get { return Math.Max(1, ClientSize.Width); } }
    double TH { get { return Math.Max(1, ClientSize.Height); } }

    // Розмір вікна відео при зумі z (z >= 1: кадр покриває всю плитку).
    void SurfaceSize(double z, out double w, out double h)
    {
        double s = Math.Max(TW / srcW, TH / srcH) * z;
        w = srcW * s; h = srcH * s;
    }

    double MaxZoomHere()
    {
        double w, h; SurfaceSize(1, out w, out h);
        return Math.Max(1, Math.Min(maxZoom, Math.Min(MaxSurface / w, MaxSurface / h)));
    }

    void LayoutVideo()
    {
        if (zoom < 1 || srcW == 0) { Video.Bounds = new Rectangle(0, 0, (int)TW, (int)TH); PlaceTags(); return; }
        zoom = Math.Min(zoom, MaxZoomHere());
        double w, h; SurfaceSize(zoom, out w, out h);
        // Позиція: точка кадру (cx, cy) у частках від розміру — у центрі плитки, але без виходу за краї кадру.
        double x = TW / 2 - cx * w, y = TH / 2 - cy * h;
        x = Math.Max(TW - w, Math.Min(0, x)); y = Math.Max(TH - h, Math.Min(0, y));
        cx = (TW / 2 - x) / w; cy = (TH / 2 - y) / h;
        Video.Bounds = new Rectangle((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Ceiling(w) + 1, (int)Math.Ceiling(h) + 1);
        PlaceTags();
    }

    // Колесо від себе наближає, до себе віддаляє; точка під курсором лишається на місці. p — у координатах плитки.
    public void Zoom(Point p, int delta)
    {
        if (srcW == 0)
        {
            if (!Monitor.TryEnter(sync)) return;
            try
            {
                uint w0, h0;
                if (player == IntPtr.Zero || LibVlc.libvlc_video_get_size(player, 0, out w0, out h0) != 0 || w0 == 0 || h0 == 0) return;
                srcW = w0; srcH = h0;
            }
            finally { Monitor.Exit(sync); }
        }
        // Частки кадру під курсором.
        double u, v;
        if (zoom < 1)
        {
            double s = Math.Min(TW / srcW, TH / srcH), dw = srcW * s, dh = srcH * s;
            u = (p.X - (TW - dw) / 2) / dw; v = (p.Y - (TH - dh) / 2) / dh;
        }
        else { u = (p.X - Video.Left) / (double)(Video.Width - 1); v = (p.Y - Video.Top) / (double)(Video.Height - 1); }
        u = Math.Max(0, Math.Min(1, u)); v = Math.Max(0, Math.Min(1, v));

        double nz;
        if (zoom < 1) { if (delta <= 0) return; nz = 1; } // перший крок: заповнити клітинку
        else
        {
            nz = zoom * Math.Pow(1.25, delta / 120.0);
            if (nz < 1) { zoom = 0; LayoutVideo(); Video.Cursor = Cursors.Default; return; } // далі назад — весь кадр
            nz = Math.Min(MaxZoomHere(), nz);
        }
        zoom = nz;
        double w, h; SurfaceSize(zoom, out w, out h);
        // Щоб точка (u, v) лишилась під курсором: x = p.X - u*w, тоді центр плитки показує частку:
        cx = (TW / 2 - (p.X - u * w)) / w; cy = (TH / 2 - (p.Y - v * h)) / h;
        LayoutVideo();
        Video.Cursor = Cursors.SizeAll;
    }

    void OnDrag()
    {
        if (!pressed || zoom < 1) return;
        var m = Cursor.Position;
        int dx = m.X - dragStart.X, dy = m.Y - dragStart.Y;
        if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        dragged = true;
        double w, h; SurfaceSize(zoom, out w, out h);
        cx = dragCx - dx / w; cy = dragCy - dy / h;
        LayoutVideo();
    }

    void RestartNow() { IntPtr hwnd = Video.Handle; ThreadPool.QueueUserWorkItem(_ => Restart(hwnd)); }

    // Викликається таймером раз на 2 с з UI-потоку.
    public void Watchdog()
    {
        if (!wanted || busy) return;
        if (!Monitor.TryEnter(sync)) return;
        int state, bytes = 0, frames = 0;
        try
        {
            if (player == IntPtr.Zero) return;
            state = LibVlc.libvlc_media_player_get_state(player);
            LibVlc.MediaStats st;
            if (LibVlc.libvlc_media_get_stats(media, out st) != 0) { bytes = st.demux_read_bytes; frames = st.decoded_video; }
        }
        finally { Monitor.Exit(sync); }
        if (bytes != lastBytes) { lastBytes = bytes; if (bytes > 0) lastProgress = DateTime.Now; }

        if (frames != lastFrames) { lastFrames = frames; if (frames > 0) lastFrameAt = DateTime.Now; }
        bool stalled = (DateTime.Now - lastProgress).TotalSeconds > 10;
        // Застигла картинка: плеєр «грає», дані йдуть, а нових кадрів понад 8 с (камера перестала слати відео в цьому з'єднанні).
        bool frozen = state == LibVlc.Playing && !stalled && lastFrames > 0 && (DateTime.Now - lastFrameAt).TotalSeconds > 8;
        bool failed = state == LibVlc.Error || state == LibVlc.Ended || state == 0 || state == 5;
        if (state == LibVlc.Playing && !stalled && !frozen)
        {
            if (srcW == 0 && Monitor.TryEnter(sync))
            {
                // Розмір кадру потрібен, щоб написи стояли на самому відео, а не на чорних полях.
                try { uint w0, h0; if (player != IntPtr.Zero && LibVlc.libvlc_video_get_size(player, 0, out w0, out h0) == 0 && w0 > 0 && h0 > 0) { srcW = w0; srcH = h0; } }
                finally { Monitor.Exit(sync); }
                if (srcW > 0) PlaceTags();
            }
            if (hasAudio) EnforceAudio();
            offline = false; SetStatus(""); return;
        }
        if (frozen)
        {
            // Картинка лишається видимою (без «немає зв'язку»), перепідключення непомітне — секунда-дві.
            if ((DateTime.Now - startedAt).TotalSeconds >= 5)
            {
                LiveLog.Write(Cam.Name, "картинка застигла (нових кадрів " + (int)(DateTime.Now - lastFrameAt).TotalSeconds + " с, дані йдуть) — перепідключення");
                startedAt = lastFrameAt = DateTime.Now;
                RestartNow();
            }
            return;
        }
        if (failed || stalled)
        {
            if (!offline) LiveLog.Write(Cam.Name, stalled ? "дані не надходять понад 10 с — перепідключення" : "з'єднання втрачено (стан " + state + ") — перепідключення");
            offline = true;
            SetStatus("немає зв'язку");
            // Не довбемо камеру частіше ніж раз на 5 с.
            if ((DateTime.Now - startedAt).TotalSeconds >= 5)
            {
                IntPtr hwnd = Video.Handle;
                startedAt = DateTime.Now;
                ThreadPool.QueueUserWorkItem(_ => Restart(hwnd));
            }
        }
        else SetStatus(offline ? "немає зв'язку" : "підключення…");
    }
}

class MainForm : Form, IMessageFilter
{
    const double GridMaxZoom = 6, SingleMaxZoom = 12;
    readonly Config cfg;
    readonly IntPtr vlc;
    readonly Panel grid;
    int gridCols = 1;
    const int Gap = 2; // лінія між камерами в сітці, пікселів
    CameraView active; // камера сітки, з якої зараз звук (обведена зеленим)
    readonly List<CameraView> tiles = new List<CameraView>();
    readonly IconButton fsButton, muteButton, ptzButton, setButton, snapButton;
    readonly Joystick joystick;
    CameraView single;
    Ptz ptz;
    bool muted;
    readonly Dictionary<string, Recorder> recorders = new Dictionary<string, Recorder>(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer recTimer;
    readonly Tag toast;
    string toastFile;
    DateTime toastUntil;
    readonly System.Windows.Forms.Timer timer;
    // Розпізнавання камерою: хто слухає події, до якого часу показувати кожну позначку, коли востаннє сповіщали.
    readonly Dictionary<Camera, EventWatcher> watchers = new Dictionary<Camera, EventWatcher>();
    readonly Dictionary<Camera, DateTime[]> seenUntil = new Dictionary<Camera, DateTime[]>();
    readonly Dictionary<string, DateTime> lastNotified = new Dictionary<string, DateTime>();
    readonly System.Windows.Forms.Timer detTimer;
    readonly NotifyIcon tray;
    Camera trayCam;
    bool fullscreen;
    Rectangle normalBounds;
    FormWindowState normalState;

    public MainForm(Config cfg, IntPtr vlc)
    {
        this.cfg = cfg; this.vlc = vlc;
        Text = AppInfo.Title; BackColor = Color.Black; KeyPreview = true;
        Size = new Size(1280, 760); StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        grid = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(40, 40, 40), Margin = new Padding(0) };
        grid.Paint += PaintEmptyCells;
        // Підписка до додавання у вікно: розтягування сітки на все вікно — це вже перша зміна розміру.
        grid.Resize += (s, e) => ArrangeGrid();
        BuildGrid();
        Controls.Add(grid);

        fsButton = new IconButton(IconKind.Fullscreen, "Повний екран (F11, Esc — вийти)");
        fsButton.Click += (s, e) => ToggleFullscreen();
        snapButton = new IconButton(IconKind.Snapshot, "Зробити знімок (S)") { Visible = false };
        snapButton.Click += (s, e) => { if (single != null) TakeSnapshot(single); };
        muteButton = new IconButton(IconKind.Mute, "Звук увімкнути / вимкнути (M)") { Visible = false };
        muteButton.Click += (s, e) => ToggleMute();
        ptzButton = new IconButton(IconKind.Ptz, "Джойстик повороту камери (P)") { Visible = false };
        ptzButton.Click += (s, e) => ToggleJoystick();
        setButton = new IconButton(IconKind.Settings, "Налаштування камер");
        setButton.Click += (s, e) => OpenSettings();
        joystick = new Joystick { Visible = false };
        toast = new Tag { Visible = false, Cursor = Cursors.Hand };
        toast.Click += (s, e) => OpenRecordings(toastFile);
        foreach (Control c in new Control[] { fsButton, muteButton, snapButton, ptzButton, setButton, joystick, toast }) Controls.Add(c);
        grid.Layout += (s, e) => { if (IsHandleCreated) BeginInvoke(new Action(PlaceButton)); };
        Resize += (s, e) => PlaceButton();
        BringOverlaysToFront();

        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.F11) ToggleFullscreen();
            else if (e.KeyCode == Keys.Escape) { if (fullscreen) ToggleFullscreen(); else ShowGrid(); }
            else if (e.KeyCode == Keys.M && (single != null || active != null)) ToggleMute();
            else if (e.KeyCode == Keys.S && single != null) TakeSnapshot(single);
            else if (e.KeyCode == Keys.P && single != null && ptzButton.Visible) ToggleJoystick();
        };
        timer = new System.Windows.Forms.Timer { Interval = 2000 };
        timer.Tick += (s, e) =>
        {
            foreach (var t in tiles) { t.Watchdog(); t.UpdateAuth(); }
            if (single != null) { single.Watchdog(); single.UpdateAuth(); }
        };
        recTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        recTimer.Tick += (s, e) => RecordingTick();
        detTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        detTimer.Tick += (s, e) => UpdateMarks();
        tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = AppInfo.Name };
        tray.BalloonTipClicked += (s, e) => OpenFromNotification();
        tray.Click += (s, e) => OpenFromNotification();
        EventWatcher.LogPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cfg.Path)), "events.log");
        LiveLog.Path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cfg.Path)), "live.log");
        TapoClient.LogPath = TapoStream.LogPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cfg.Path)), "playback.log");
        TapoClient.AuthStatePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cfg.Path)), "tapo-access.txt");
        Shown += (s, e) =>
        {
            ArrangeGrid();
            foreach (var t in tiles) t.Start();
            timer.Start(); PlaceButton();
            StartWatchers(); detTimer.Start();
            if (cfg.Cameras.Count == 0) BeginInvoke(new Action(OpenSettings));
            // Нові версії: перша перевірка за 30 с після запуску, далі раз на 12 годин.
            var upd = new System.Windows.Forms.Timer { Interval = 30000 };
            upd.Tick += (s2, e2) => { upd.Interval = 12 * 3600 * 1000; UpdateUi.Check(this, false); };
            upd.Start();
        };
        FormClosing += (s, e) =>
        {
            timer.Stop(); recTimer.Stop(); detTimer.Stop();
            StopWatchers();
            tray.Visible = false; tray.Dispose();
            foreach (var r in recorders.Values) r.StopNow(null); // дописати кінець файлів
            foreach (var t in tiles) t.Stop(); if (single != null) single.Stop();
            if (ptz != null) { ptz.Dispose(); Thread.Sleep(300); }
        };
        Application.AddMessageFilter(this);
        UpdateUi.Main = this; UpdateUi.Recording = () => recorders.Count > 0;
    }

    // Сітка під кількість камер: 1, 2×1, 2×2, 3×2, 3×3, 4×3.
    void BuildGrid()
    {
        grid.SuspendLayout();
        grid.Controls.Clear();
        SetActive(null);
        gridCols = BestColumns(Math.Max(cfg.Cameras.Count, 1));
        tiles.Clear();
        foreach (var cam in cfg.Cameras)
        {
            var t = new CameraView(vlc, cam, Config.Url(cam, true), GridMaxZoom, false);
            t.DoubleClicked += (s, e) => { var v = (CameraView)s; if (v.Cam.Enabled) ShowSingle(v.Cam); };
            t.Clicked += (s, e) => { var v = (CameraView)s; SetActive(v == active || !v.Cam.Enabled ? null : v); };
            t.SetMenu(BuildMenu(t));
            tiles.Add(t); grid.Controls.Add(t);
        }
        grid.ResumeLayout();
        PlaceTiles();
    }

    // Один клік у сітці: звук з цієї камери й зелена рамка; повторний клік — вимкнути.
    void SetActive(CameraView v)
    {
        if (active != null && active != v) active.SetActive(false, true);
        active = v;
        if (v != null) v.SetActive(true, muted);
        UpdateMuteButton();
    }

    void UpdateMuteButton()
    {
        if (muteButton == null) return;
        bool show = single != null || active != null;
        muteButton.SetOn(muted);
        if (muteButton.Visible != show) { muteButton.Visible = show; PlaceButton(); }
    }

    // Скільки стовпців дає найбільші кадри 16:9 у поточному вікні: широке вікно — поруч, вузьке й високе — одна під одною.
    int BestColumns(int n)
    {
        double W = Math.Max(1, grid.ClientSize.Width), H = Math.Max(1, grid.ClientSize.Height), best = -1;
        int bestCols = 1;
        for (int c = 1; c <= n; c++)
        {
            int r = (int)Math.Ceiling(n / (double)c);
            double w = W / c, h = H / r;
            double vw = Math.Min(w, h * 16 / 9), vh = vw * 9 / 16;
            double area = vw * vh * n;
            if (area > best * 1.02) { best = area; bestCols = c; } // 2%: не перебудовувати сітку через дрібницю
        }
        return bestCols;
    }

    int GridRows { get { return (Math.Max(tiles.Count, 1) + gridCols - 1) / gridCols; } }

    // Клітинка (c, r): усі клітинки однакові (різниця не більше 1 пікселя), між ними рівно Gap пікселів лінії.
    Rectangle Cell(int c, int r)
    {
        var area = grid.ClientRectangle;
        int pad = fullscreen ? 0 : 1;
        area.Inflate(-pad, -pad);
        int rows = GridRows;
        int x0 = Edge(area.X, area.Width, gridCols, c), x1 = Edge(area.X, area.Width, gridCols, c + 1) - Gap;
        int y0 = Edge(area.Y, area.Height, rows, r), y1 = Edge(area.Y, area.Height, rows, r + 1) - Gap;
        return Rectangle.FromLTRB(x0, y0, Math.Max(x0 + 1, x1), Math.Max(y0 + 1, y1));
    }

    static int Edge(int start, int length, int count, int i)
    {
        return start + (int)Math.Round(i * (length + Gap) / (double)count);
    }

    void PlaceTiles()
    {
        gridCols = Math.Max(1, Math.Min(gridCols, Math.Max(tiles.Count, 1)));
        for (int k = 0; k < tiles.Count; k++)
        {
            var b = Cell(k % gridCols, k / gridCols);
            if (tiles[k].Bounds != b) tiles[k].Bounds = b;
        }
        grid.Invalidate();
    }

    // Порожні клітинки (наприклад, 3 камери в сітці 2×2) — чорні, як вимкнений екран, а не сірі.
    void PaintEmptyCells(object sender, PaintEventArgs e)
    {
        int cells = gridCols * GridRows;
        for (int k = tiles.Count; k < cells; k++) e.Graphics.FillRectangle(Brushes.Black, Cell(k % gridCols, k / gridCols));
    }

    // Під час зміни розміру вікна сітка сама перебудовується під його пропорції.
    void ArrangeGrid()
    {
        if (tiles.Count == 0) return;
        gridCols = BestColumns(tiles.Count);
        PlaceTiles();
    }

    void BringOverlaysToFront()
    {
        foreach (Control c in new Control[] { joystick, ptzButton, snapButton, muteButton, setButton, fsButton, toast }) c.BringToFront();
    }

    // Меню по правому кліку: порядок у сітці, вимкнення камери, налаштування. Усе зберігається в cameras.ini.
    ContextMenuStrip BuildMenu(CameraView t)
    {
        var menu = new ContextMenuStrip();
        var record = new ToolStripMenuItem("", null, (s, e) => ToggleRecording(t.Cam));
        var snap = new ToolStripMenuItem("Зробити знімок", null, (s, e) => TakeSnapshot(t));
        var photos = new ToolStripMenuItem("Відкрити папку зі знімками", null, (s, e) => OpenFolder(Snapshots.Folder, null));
        var folder = new ToolStripMenuItem("Відкрити папку із записами", null, (s, e) => OpenRecordings(null));
        var sd = new ToolStripMenuItem("Записи з карти пам'яті камери…", null, (s, e) => BeginInvoke(new Action(() => OpenPlayback(t.Cam))));
        var first =new ToolStripMenuItem("На початок", null, (s, e) => MoveTile(t, -100));
        var left = new ToolStripMenuItem("Перемістити раніше", null, (s, e) => MoveTile(t, -1));
        var right = new ToolStripMenuItem("Перемістити пізніше", null, (s, e) => MoveTile(t, 1));
        var last = new ToolStripMenuItem("В кінець", null, (s, e) => MoveTile(t, 100));
        var toggle = new ToolStripMenuItem("", null, (s, e) => ToggleCamera(t));
        var settings = new ToolStripMenuItem("Налаштування…", null, (s, e) => BeginInvoke(new Action(OpenSettings)));
        menu.Items.AddRange(new ToolStripItem[] { sd, new ToolStripSeparator(), record, snap, new ToolStripSeparator(), folder, photos, new ToolStripSeparator(), BuildDetectionMenu(t), new ToolStripSeparator(), left, right, first, last, new ToolStripSeparator(), toggle, new ToolStripSeparator(), settings });
        menu.Opening += (s, e) =>
        {
            int i = tiles.IndexOf(t);
            left.Enabled = first.Enabled = i > 0 && single == null;
            right.Enabled = last.Enabled = i >= 0 && i < tiles.Count - 1 && single == null;
            toggle.Text = t.Cam.Enabled ? "Вимкнути камеру" : "Увімкнути камеру";
            toggle.Enabled = single == null && i >= 0;
            Recorder r;
            record.Text = recorders.TryGetValue(RecKey(t.Cam), out r) ? "Зупинити запис (" + Clock(r.Total) + ")" : "Записати відео";
            record.Enabled = t.Cam.Enabled || r != null;
        };
        return menu;
    }

    // Окреме вікно записів з карти пам'яті; одне на всю програму.
    PlaybackForm playback;
    void OpenPlayback(Camera cam)
    {
        if (fullscreen) ToggleFullscreen();
        if (playback != null && !playback.IsDisposed) { playback.Activate(); return; }
        playback = new PlaybackForm(cfg, vlc, cam);
        playback.FormClosed += (s, e) => playback = null;
        playback.Show(this);
    }

    // Двооб'єктивна камера — дві «камери» з однією адресою, тож ключ запису — адреса й потік.
    static string RecKey(Camera c) { return c.Host + "|" + c.Main; }

    static string Clock(TimeSpan t)
    {
        return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
    }

    const long WarnFreeBytes = 5L << 30, StopFreeBytes = 1L << 30, MaxPartBytes = 4L << 30;
    DateTime lastDiskCheck = DateTime.MinValue;

    // Запис: окреме з'єднання з камерою в основній якості, безперервно, поки не зупинять тим самим пунктом меню.
    void ToggleRecording(Camera cam)
    {
        Recorder r;
        if (recorders.TryGetValue(RecKey(cam), out r)) { StopRecording(r, null); return; }
        long free = FreeSpace();
        if (free >= 0 && free < StopFreeBytes) { MessageBox.Show(this, "На диску з папкою записів лишилося " + Gb(free) + ". Звільніть місце, щоб почати запис.", AppInfo.Name); return; }
        try { r = new Recorder(vlc, cam); }
        catch (Exception ex) { MessageBox.Show(this, "Не вдалося почати запис:\n" + ex.Message, AppInfo.Name); return; }
        recorders[RecKey(cam)] = r;
        Sounds.Play(SoundKind.RecordStart);
        recTimer.Start();
        lastDiskCheck = DateTime.MinValue;
        RecordingTick();
    }

    void StopRecording(Recorder r, string error)
    {
        recorders.Remove(RecKey(r.Cam));
        Sounds.Play(SoundKind.RecordStop);
        ShowToast("Зберігаю запис…", null, 30);
        r.Stop(file => BeginInvoke(new Action(() =>
        {
            if (file != null) ShowToast("Збережено: " + Path.GetFileName(file) + (r.Part > 1 ? " (і попередні частини)" : "") + (error != null ? " — " + error : "") + "  ·  відкрити папку", file, 10);
            else ShowToast("Запис не збережено: " + (error ?? "камера нічого не надіслала"), null, 10);
        })));
        RecordingTick();
    }

    // Наступна частина запису: нове з'єднання стартує раніше, ніж закривається старе, щоб не було пропуску.
    void NextPart(Recorder r, string why)
    {
        Recorder next;
        try { next = new Recorder(vlc, r.Cam, r); }
        catch (Exception ex) { StopRecording(r, ex.Message); return; }
        recorders[RecKey(r.Cam)] = next;
        var old = r;
        var t = new System.Windows.Forms.Timer { Interval = why == null ? 3000 : 10 };
        t.Tick += (s, e) =>
        {
            t.Stop(); t.Dispose();
            old.Stop(file => { if (why != null && file != null) BeginInvoke(new Action(() => ShowToast(why, null, 15))); });
        };
        t.Start();
    }

    long FreeSpace()
    {
        try { return new DriveInfo(Path.GetPathRoot(Recorder.Folder)).AvailableFreeSpace; } catch { return -1; }
    }

    static string Gb(long bytes) { return (bytes / (double)(1L << 30)).ToString("0.0") + " ГБ"; }

    void RecordingTick()
    {
        foreach (var r in new List<Recorder>(recorders.Values))
        {
            if (r.Check())
                // Камера зникла (світло, мережа): зберігаємо записане і чекаємо, доки вона повернеться.
                NextPart(r, r.Cam.Name + ": " + r.Error + ". Записане збережено, запис продовжиться, щойно камера з'явиться.");
            else if (r.Elapsed >= Recorder.PartLength || r.Size >= MaxPartBytes)
                NextPart(r, null);
        }
        // Місце на диску: попередження, а при зовсім малому залишку — зупинка, щоб не заповнити диск до краю.
        if (recorders.Count > 0 && (DateTime.Now - lastDiskCheck).TotalSeconds >= 10)
        {
            lastDiskCheck = DateTime.Now;
            long free = FreeSpace();
            if (free >= 0 && free < StopFreeBytes)
            {
                foreach (var r in new List<Recorder>(recorders.Values)) StopRecording(r, "мало місця на диску");
                MessageBox.Show(this, "Запис зупинено: на диску з папкою записів лишилося " + Gb(free) + ".\n" + Recorder.Folder, AppInfo.Name);
            }
            else if (free >= 0 && free < WarnFreeBytes)
            {
                double rate = 0; // байт на секунду для всіх записів разом
                foreach (var r in recorders.Values) rate += r.Size / Math.Max(1, r.Elapsed.TotalSeconds);
                string left = rate > 0 ? ", вистачить приблизно на " + Clock(TimeSpan.FromSeconds((free - StopFreeBytes) / rate)) + " запису" : "";
                ShowToast("Мало місця на диску: " + Gb(free) + left + ". Запис зупиниться, коли лишиться 1 ГБ.", null, 12);
            }
        }
        IEnumerable<CameraView> views = single != null ? new[] { single } : (IEnumerable<CameraView>)tiles;
        foreach (var v in views)
        {
            Recorder r;
            v.SetRecording(recorders.TryGetValue(RecKey(v.Cam), out r) ? "Запис " + Clock(r.Total) : null);
        }
        if (toast.Visible && DateTime.Now > toastUntil) toast.Visible = false;
        if (recorders.Count == 0 && !toast.Visible) recTimer.Stop();
    }

    void ShowToast(string text, string file, int seconds)
    {
        toastFile = file;
        toast.Set(text, file != null ? Color.FromArgb(60, 200, 90) : Color.Empty, Color.White);
        toast.Location = new Point(10, ClientSize.Height - toast.Height - 54); // над підписами камер
        toast.Visible = true; toast.BringToFront();
        toastUntil = DateTime.Now.AddSeconds(seconds);
        recTimer.Start();
    }

    // Відкриває папку із записами; якщо вказано файл, виділяє його.
    // Знімок: в режимі однієї камери — кадр з того, що на екрані; у сітці — коротко з основного потоку (повна якість).
    void TakeSnapshot(CameraView v)
    {
        var cam = v.Cam;
        if (!cam.Enabled) { ShowToast(cam.Name + ": камера вимкнена", null, 5); return; }
        ShowToast(cam.Name + ": роблю знімок…", null, 15);
        bool full = v == single;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string path = null, error = null;
            try
            {
                if (full) { var p = Snapshots.NewPath(cam); if (v.SnapshotNow(p)) path = p; }
                if (path == null) path = Snapshots.FromStream(cam, out error);
            }
            catch (Exception ex) { error = ex.Message; }
            BeginInvoke(new Action(() =>
            {
                if (path != null) Sounds.Play(SoundKind.Snapshot);
                if (path != null) ShowToast("Знімок збережено: " + Path.GetFileName(path) + "  ·  відкрити папку", path, 8);
                else ShowToast(cam.Name + ": знімок не вдався — " + error, null, 8);
            }));
        });
    }

    void OpenRecordings(string file) { OpenFolder(Recorder.Folder, file); }

    void OpenFolder(string folder, string file)
    {
        try
        {
            Directory.CreateDirectory(folder);
            if (file != null && File.Exists(file)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
            else System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); }
    }

    void MoveTile(CameraView t, int by)
    {
        int i = tiles.IndexOf(t), j = Math.Max(0, Math.Min(tiles.Count - 1, i + by));
        if (i < 0 || i == j) return;
        tiles.RemoveAt(i); tiles.Insert(j, t);
        cfg.Cameras.Remove(t.Cam); cfg.Cameras.Insert(j, t.Cam);
        PlaceTiles();
        Save();
    }

    void ToggleCamera(CameraView t)
    {
        t.Cam.Enabled = !t.Cam.Enabled;
        Recorder rec;
        if (!t.Cam.Enabled && recorders.TryGetValue(RecKey(t.Cam), out rec)) StopRecording(rec, null);
        if (t.Cam.Enabled) t.Start(); else t.Disable();
        StopWatchers(); StartWatchers(); // вимкнена камера — жодних запитів до неї, і подій теж
        Save();
    }

    // ---- Розпізнавання людей, авто й тварин (робить сама камера; програма слухає її події ONVIF) ----

    void StartWatchers()
    {
        foreach (var cam in cfg.Cameras)
        {
            if (!cam.Enabled || cam.Host.Trim().Length == 0 || cam.OnvifPort <= 0 || cam.Protocol == "url" || watchers.ContainsKey(cam)) continue;
            var w = new EventWatcher(cam);
            w.Detected += (src, kind, on) => { try { BeginInvoke(new Action(() => OnDetected(src, kind, on))); } catch (InvalidOperationException) { } };
            watchers[cam] = w;
            w.Start();
        }
    }

    void StopWatchers()
    {
        foreach (var w in watchers.Values) w.Stop();
        watchers.Clear();
        seenUntil.Clear();
        UpdateMarks();
    }

    void OnDetected(EventWatcher w, Detection kind, bool on)
    {
        if (!watchers.ContainsKey(w.Cam)) return; // камеру вже вимкнули чи видалили
        DateTime[] until;
        if (!seenUntil.TryGetValue(w.Cam, out until)) seenUntil[w.Cam] = until = new DateTime[3];
        int k = (int)kind;
        var now = DateTime.Now;
        bool was = until[k] > now;
        // Камера сама каже, коли об'єкт зник; «до 60 секунд» — запобіжник, якщо цей сигнал загубиться.
        // Після зникнення позначка тримається ще 10 секунд, щоб коротку подію встигли помітити.
        until[k] = on ? now.AddSeconds(60) : (was ? now.AddSeconds(10) : DateTime.MinValue);
        if (on && !was && cfg.Shows(kind) && cfg.Notify) Notify(w.Cam, kind);
        UpdateMarks();
    }

    void UpdateMarks()
    {
        var now = DateTime.Now;
        IEnumerable<CameraView> views = single != null ? new[] { single } : (IEnumerable<CameraView>)tiles;
        foreach (var v in views)
        {
            DateTime[] until;
            seenUntil.TryGetValue(v.Cam, out until);
            var on = new bool[3];
            for (int i = 0; i < 3; i++) on[i] = until != null && until[i] > now && cfg.Shows((Detection)i);
            v.SetDetections(on);
        }
    }

    static readonly string[] NotifyWords = { "людину", "авто", "тварину" };

    // Сповіщення Windows; для однієї камери й одного типу — не частіше разу на хвилину.
    void Notify(Camera cam, Detection kind)
    {
        string key = cam.Host + "|" + cam.Main + "|" + kind;
        DateTime last;
        if (lastNotified.TryGetValue(key, out last) && (DateTime.Now - last).TotalSeconds < 60) return;
        lastNotified[key] = DateTime.Now;
        trayCam = cam;
        tray.Visible = true;
        tray.ShowBalloonTip(5000, CameraView.MarkNames[(int)kind] + " — " + cam.Name,
            cam.Name + " помітила " + NotifyWords[(int)kind] + " о " + DateTime.Now.ToString("HH:mm:ss") + ". Клацніть, щоб відкрити камеру.", ToolTipIcon.None);
    }

    void OpenFromNotification()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        var cam = trayCam;
        if (cam == null || !cfg.Cameras.Contains(cam) || !cam.Enabled) return;
        if (single != null && single.Cam == cam) return;
        if (single != null) ShowGrid();
        ShowSingle(cam);
    }

    static Bitmap Swatch(Color c)
    {
        var b = new Bitmap(12, 12);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); using (var br = new SolidBrush(c)) g.FillRectangle(br, 1, 1, 10, 10); }
        return b;
    }

    ToolStripMenuItem BuildDetectionMenu(CameraView t)
    {
        var root = new ToolStripMenuItem("Розпізнавання");
        var kinds = new ToolStripMenuItem[3];
        string[] labels = { "Позначати людей", "Позначати авто", "Позначати тварин" };
        for (int i = 0; i < 3; i++)
        {
            var d = (Detection)i;
            kinds[i] = new ToolStripMenuItem(labels[i], Swatch(CameraView.MarkColors[i]), (s, e) =>
            {
                cfg.SetShows(d, !cfg.Shows(d));
                UpdateMarks(); Save();
            });
        }
        var notify = new ToolStripMenuItem("Сповіщення у Windows", null, (s, e) => { cfg.Notify = !cfg.Notify; if (!cfg.Notify) tray.Visible = false; Save(); });
        var state = new ToolStripMenuItem("") { Enabled = false };
        var log = new ToolStripMenuItem("Відкрити журнал подій", null, (s, e) =>
        {
            if (File.Exists(EventWatcher.LogPath)) System.Diagnostics.Process.Start("notepad.exe", "\"" + EventWatcher.LogPath + "\"");
            else ShowToast("Журнал подій ще порожній", null, 5);
        });
        root.DropDownItems.AddRange(new ToolStripItem[] { kinds[0], kinds[1], kinds[2], new ToolStripSeparator(), notify, new ToolStripSeparator(), state, log });
        root.DropDownOpening += (s, e) =>
        {
            for (int i = 0; i < 3; i++) kinds[i].Checked = cfg.Shows((Detection)i);
            notify.Checked = cfg.Notify;
            EventWatcher w;
            if (!t.Cam.Enabled) state.Text = "Камера вимкнена";
            else if (!watchers.TryGetValue(t.Cam, out w)) state.Text = "Для цієї камери не вказано ONVIF";
            else if (w.Working) state.Text = "Ця камера надсилає події";
            else if (w.Unsupported) state.Text = "Ця камера не надсилає подій (прошивка)";
            else state.Text = "Підключаюся до подій камери…";
        };
        return root;
    }

    void Save()
    {
        try { cfg.Save(); }
        catch (Exception ex) { MessageBox.Show(this, "Не вдалося зберегти cameras.ini:\n" + ex.Message, AppInfo.Name); }
    }

    // Налаштування: після збереження сітка будується заново з новим списком камер.
    void OpenSettings()
    {
        if (fullscreen) ToggleFullscreen();
        using (var f = new SettingsForm(cfg.Cameras))
        {
            if (f.ShowDialog(this) != DialogResult.OK) return;
            ShowGrid();
            var old = new List<CameraView>(tiles);
            foreach (var t in old) t.Stop();
            StopWatchers();
            cfg.Cameras.Clear(); cfg.Cameras.AddRange(f.Cameras);
            Save();
            StartWatchers();
            BuildGrid();
            DisposeLater(old);
            foreach (var t in tiles) t.Start();
            BringOverlaysToFront();
            PlaceButton();
        }
    }

    // Відкладаємо знищення вікон, поки VLC їх відпустить.
    static void DisposeLater(List<CameraView> views)
    {
        if (views.Count == 0) return;
        var t2 = new System.Windows.Forms.Timer { Interval = 3000 };
        t2.Tick += (s, e) => { t2.Stop(); t2.Dispose(); foreach (var v in views) v.Dispose(); };
        t2.Start();
    }

    // Кнопки справа наліво: повний екран, звук, джойстик, налаштування. Джойстик — над кнопками.
    void PlaceButton()
    {
        int x = ClientSize.Width - 10, y = ClientSize.Height - fsButton.Height - 10;
        var area = Rectangle.Empty;
        foreach (var b in new[] { fsButton, muteButton, snapButton, ptzButton, setButton })
        {
            if (!b.Visible) continue;
            x -= b.Width;
            b.Location = new Point(x, y);
            area = area.IsEmpty ? b.Bounds : Rectangle.Union(area, b.Bounds);
            x -= 6;
        }
        joystick.Location = new Point(ClientSize.Width - joystick.Width - 10, y - joystick.Height - 10);
        toast.Location = new Point(10, ClientSize.Height - toast.Height - 54); // над підписами камер
        // Підпис камери, над якою кнопки, зсуваємо ліворуч від них.
        IEnumerable<CameraView> views = single != null ? new[] { single } : (IEnumerable<CameraView>)tiles;
        foreach (var v in views)
        {
            var r = RectangleToClient(v.RectangleToScreen(v.ClientRectangle));
            int inset = r.IntersectsWith(area) ? Math.Max(0, r.Right - area.Left - 8 + 6) : 0;
            if (v.TitleRightInset != inset) { v.TitleRightInset = inset; v.PlaceTags(); }
        }
    }

    void ToggleMute()
    {
        muted = !muted;
        muteButton.SetOn(muted);
        if (single != null) single.SetMuted(muted);
        else if (active != null) active.SetMuted(muted);
    }

    void ToggleJoystick()
    {
        joystick.Visible = !joystick.Visible;
        ptzButton.SetOn(joystick.Visible);
        if (joystick.Visible) joystick.BringToFront();
    }

    // Повний екран без рамки на тому моніторі, де зараз вікно. Діє і для сітки, і для однієї камери.
    void ToggleFullscreen()
    {
        if (!fullscreen)
        {
            normalState = WindowState;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            normalBounds = Bounds;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
            fullscreen = true;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = normalBounds;
            WindowState = normalState;
            fullscreen = false;
        }
        PlaceTiles();
        fsButton.SetOn(fullscreen);
        PlaceButton();
    }

    // Колесо миші: зум у тій камері, над якою курсор (не над джойстиком і не в інших вікнах).
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A || Form.ActiveForm != this) return false;
        int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
        var pos = Cursor.Position;
        if (joystick.Visible && joystick.RectangleToScreen(joystick.ClientRectangle).Contains(pos)) return true;
        IEnumerable<CameraView> views = single != null ? new[] { single } : (IEnumerable<CameraView>)tiles;
        foreach (var v in views)
        {
            var r = v.RectangleToScreen(v.ClientRectangle);
            if (r.Contains(pos)) { v.Zoom(v.PointToClient(pos), delta); return true; }
        }
        return false;
    }

    // Одна камера на все вікно в повній якості, зі звуком і поворотом; плитки сітки зупиняються.
    void ShowSingle(Camera cam)
    {
        if (single != null) return;
        foreach (var t in tiles) t.Stop();
        grid.Visible = false;
        single = new CameraView(vlc, cam, Config.Url(cam, false), SingleMaxZoom, true) { Dock = DockStyle.Fill, Margin = new Padding(0) };
        single.DoubleClicked += (s, e) => ShowGrid();
        single.SetMenu(BuildMenu(single));
        single.SetMuted(muted);
        Controls.Add(single);
        bool hasPtz = cam.OnvifPort > 0 && cam.Host.Length > 0;
        if (hasPtz) { ptz = new Ptz(cam); joystick.Ptz = ptz; }
        muteButton.SetOn(muted);
        muteButton.Visible = snapButton.Visible = true; ptzButton.Visible = hasPtz;
        BringOverlaysToFront();
        single.Start();
        PlaceButton();
        Text = AppInfo.Title + " — " + cam.Name + " (подвійний клік або Esc — назад до сітки)";
    }

    void ShowGrid()
    {
        if (single == null) return;
        joystick.Visible = false; ptzButton.SetOn(false);
        snapButton.Visible = ptzButton.Visible = false;
        muteButton.Visible = active != null;
        if (ptz != null) { ptz.Dispose(); ptz = null; joystick.Ptz = null; }
        var old = single; single = null;
        old.Stop();
        Controls.Remove(old);
        DisposeLater(new List<CameraView> { old });
        grid.Visible = true;
        foreach (var t in tiles) t.Start();
        PlaceButton();
        Text = AppInfo.Title;
    }
}

static class Program
{
    [STAThread]
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static int Main(string[] args)
    {
        SetProcessDPIAware(); // інакше Windows розмиває відео при масштабі 125%+
        Application.EnableVisualStyles();
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        string cfgPath = args.Length > 0 ? args[0] : Path.Combine(dir, "cameras.ini");
        // Немає файлу — програма відкриє налаштування й створить його.
        var cfg = Config.Load(cfgPath);
        if (cfg.NeedsSave)
        {
            // Пароль був відкритим текстом або файл старого формату: перезаписуємо із зашифрованим паролем.
            try { cfg.Save(); } catch (Exception ex) { MessageBox.Show("Не вдалося оновити cameras.ini:\n" + ex.Message, AppInfo.Name); }
        }

        string vlcDir = FindVlc(dir);
        if (vlcDir == null)
        {
            MessageBox.Show("Не знайдено VLC (64-біт). Встановіть VLC 3.x з videolan.org.", AppInfo.Name);
            return 1;
        }
        LibVlc.SetDllDirectory(vlcDir);
        var vlc = LibVlc.libvlc_new(6, new[] { "--vout=direct3d9", "--no-osd", "--no-video-title-show", "--no-snapshot-preview", "--snapshot-format=jpg", "--quiet" });
        if (vlc == IntPtr.Zero) { MessageBox.Show("Не вдалося запустити libvlc.", AppInfo.Name); return 1; }

        Application.Run(new MainForm(cfg, vlc));
        return 0;
    }

    static string FindVlc(string dir)
    {
        foreach (var d in new[] { dir, Path.Combine(dir, "vlc"), @"C:\Program Files\VideoLAN\VLC" })
            if (File.Exists(Path.Combine(d, "libvlc.dll"))) return d;
        return null;
    }
}
