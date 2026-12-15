// Вікно записів з карти пам'яті: дата, шкала часу з подіями, список подій і відтворення.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Кольори й значки подій з карти (сама подія — у SdEvents.cs).
static class SdIcons
{    public static Color ColorOf(int kind) { return kind < 3 ? CameraView.MarkColors[kind] : Color.FromArgb(150, 150, 150); }

    // Значок типу події в квадраті r: людина, авто, лапа тварини, крапка — інше.
    public static void DrawIcon(Graphics g, int kind, RectangleF r, Color c)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float s = Math.Min(r.Width, r.Height), x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
        using (var b = new SolidBrush(c))
        {
            if (kind == 0)
            {
                g.FillEllipse(b, x + s * 0.34f, y + s * 0.04f, s * 0.32f, s * 0.32f);
                using (var p = Rounded(new RectangleF(x + s * 0.2f, y + s * 0.42f, s * 0.6f, s * 0.58f), s * 0.22f)) g.FillPath(b, p);
            }
            else if (kind == 1)
            {
                g.FillPolygon(b, new[] { new PointF(x + s * 0.22f, y + s * 0.48f), new PointF(x + s * 0.32f, y + s * 0.22f), new PointF(x + s * 0.68f, y + s * 0.22f), new PointF(x + s * 0.78f, y + s * 0.48f) });
                using (var p = Rounded(new RectangleF(x + s * 0.04f, y + s * 0.44f, s * 0.92f, s * 0.3f), s * 0.08f)) g.FillPath(b, p);
                g.FillEllipse(b, x + s * 0.14f, y + s * 0.62f, s * 0.24f, s * 0.24f);
                g.FillEllipse(b, x + s * 0.62f, y + s * 0.62f, s * 0.24f, s * 0.24f);
            }
            else if (kind == 2)
            {
                g.FillEllipse(b, x + s * 0.28f, y + s * 0.5f, s * 0.44f, s * 0.38f);
                g.FillEllipse(b, x + s * 0.06f, y + s * 0.34f, s * 0.2f, s * 0.24f);
                g.FillEllipse(b, x + s * 0.74f, y + s * 0.34f, s * 0.2f, s * 0.24f);
                g.FillEllipse(b, x + s * 0.25f, y + s * 0.1f, s * 0.2f, s * 0.26f);
                g.FillEllipse(b, x + s * 0.55f, y + s * 0.1f, s * 0.2f, s * 0.26f);
            }
            else g.FillEllipse(b, x + s * 0.3f, y + s * 0.3f, s * 0.4f, s * 0.4f);
        }
        g.SmoothingMode = old;
    }

    static System.Drawing.Drawing2D.GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

class Timeline : Control
{
    public DateTime Day = DateTime.Today;
    public List<DateTime[]> Segments = new List<DateTime[]>();
    public List<SdEvent> SdEvents = new List<SdEvent>();
    public DateTime Playhead = DateTime.MinValue;
    double viewStart = 0, viewSpan = 4 * 3600; // секунди від початку дня
    public event Action<DateTime> Seek;
    int dragX = -1; double dragStart; bool dragged;

    public Timeline()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(28, 28, 28); ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 8.5f); Cursor = Cursors.Hand;
    }

    // Якщо t поза видимою частиною шкали — показати його.
    public void Follow(DateTime t)
    {
        double s = (t - Day).TotalSeconds;
        if (s < viewStart || s > viewStart + viewSpan) CenterOn(t);
    }

    public void CenterOn(DateTime t)
    {
        viewStart = (t - Day).TotalSeconds - viewSpan / 2;
        Clamp(); Invalidate();
    }

    void Clamp()
    {
        viewSpan = Math.Max(600, Math.Min(86400, viewSpan));
        viewStart = Math.Max(0, Math.Min(86400 - viewSpan, viewStart));
    }

    float X(double sec) { return (float)((sec - viewStart) / viewSpan * Width); }
    double Sec(int x) { return viewStart + x / (double)Math.Max(1, Width) * viewSpan; }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        double at = Sec(e.X), k = e.Delta > 0 ? 0.7 : 1 / 0.7;
        viewSpan *= k;
        viewSpan = Math.Max(600, Math.Min(86400, viewSpan));
        viewStart = at - e.X / (double)Math.Max(1, Width) * viewSpan;
        Clamp(); Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) { dragX = e.X; dragStart = viewStart; dragged = false; } }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragX < 0) return;
        if (Math.Abs(e.X - dragX) > 4) dragged = true;
        if (dragged) { viewStart = dragStart - (e.X - dragX) / (double)Math.Max(1, Width) * viewSpan; Clamp(); Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (dragX >= 0 && !dragged && Seek != null) Seek(Day.AddSeconds(Math.Max(0, Math.Min(86399, Sec(e.X)))));
        dragX = -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int bandTop = 26, bandH = Height - bandTop - 6;
        // Записані відрізки.
        using (var seg = new SolidBrush(Color.FromArgb(48, 66, 92)))
            foreach (var s in Segments)
            {
                float x1 = X((s[0] - Day).TotalSeconds), x2 = X((s[1] - Day).TotalSeconds);
                if (x2 < 0 || x1 > Width) continue;
                g.FillRectangle(seg, x1, bandTop, Math.Max(1, x2 - x1), bandH);
            }
        // Події.
        foreach (var ev in SdEvents)
        {
            float x1 = X((ev.Start - Day).TotalSeconds), x2 = X((ev.End - Day).TotalSeconds);
            if (x2 < -3 || x1 > Width + 3) continue;
            using (var b = new SolidBrush(SdIcons.ColorOf(ev.Kind))) g.FillRectangle(b, x1, bandTop + 4, Math.Max(3, x2 - x1), bandH - 8);
        }
        // Поділки: крок під масштаб.
        int[] steps = { 300, 600, 900, 1800, 3600, 7200, 10800 };
        int step = steps.FirstOrDefault(st => viewSpan / st <= 8);
        if (step == 0) step = 10800;
        using (var pen = new Pen(Color.FromArgb(70, 70, 70)))
        using (var txt = new SolidBrush(Color.FromArgb(170, 170, 170)))
            for (double t = Math.Ceiling(viewStart / step) * step; t <= viewStart + viewSpan; t += step)
            {
                float x = X(t);
                g.DrawLine(pen, x, bandTop - 4, x, Height);
                var label = TimeSpan.FromSeconds(Math.Min(t, 86400)).ToString(@"hh\:mm");
                if (t >= 86400) label = "24:00";
                var sz = g.MeasureString(label, Font);
                g.DrawString(label, Font, txt, Math.Max(0, Math.Min(Width - sz.Width, x - sz.Width / 2)), 4);
            }
        // Курсор відтворення.
        if (Playhead > DateTime.MinValue && Playhead.Date == Day)
        {
            float x = X((Playhead - Day).TotalSeconds);
            if (x >= 0 && x <= Width)
                using (var pen = new Pen(Color.White, 2)) g.DrawLine(pen, x, bandTop - 6, x, Height);
        }
    }
}

class PasswordForm : Form
{
    readonly TextBox pass;
    readonly bool allowEmpty;
    public string Password { get { return pass.Text; } }

    public PasswordForm() : this("Пароль акаунта Tapo",
        "Камери Tapo віддають записи з карти пам'яті лише з паролем вашого акаунта Tapo (TP-Link ID) — того, з яким ви входите в застосунок на телефоні. Пароль камери тут не підходить.\n\nПрограма збереже пароль зашифрованим для вашого користувача Windows і звертатиметься лише до ваших камер у локальній мережі.", false) { }

    public PasswordForm(string title, string text, bool allowEmpty)
    {
        Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(14);
        this.allowEmpty = allowEmpty;
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        t.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 10), Text = text });
        pass = new TextBox { UseSystemPasswordChar = true, Width = 440 };
        t.Controls.Add(pass);
        var show = new CheckBox { Text = "Показати пароль", AutoSize = true };
        show.CheckedChanged += (s, e) => pass.UseSystemPasswordChar = !show.Checked;
        t.Controls.Add(show);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var ok = new Button { Text = "Зберегти", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Скасувати", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        t.Controls.Add(buttons);
        Controls.Add(t);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (s, e) => { if (pass.Text.Length == 0 && !this.allowEmpty) DialogResult = DialogResult.None; };
    }
}

// Відео з наближенням: колесо миші наближає до точки під курсором, перетягування зсуває, подвійний клік — подія.
// Як у живому перегляді: вікно відео стає більшим за рамку й зсувається, рамка обрізає зайве.
class ZoomStage : Panel
{
    public readonly Panel Video = new Panel { BackColor = Color.Black };
    public Func<IntPtr> Player = () => IntPtr.Zero;
    public event EventHandler DoubleClicked;
    double zoom, cx = 0.5, cy = 0.5; // zoom == 0: весь кадр; >= 1: кадр покриває рамку
    uint srcW, srcH;
    bool pressed, dragged; Point dragStart; double dragCx, dragCy;
    DateTime lastDown = DateTime.MinValue, lastDrag = DateTime.MinValue; Point lastDownPt;
    const int MaxSurface = 8192; const double MaxZoom = 12;

    public ZoomStage()
    {
        BackColor = Color.Black; DoubleBuffered = false;
        Controls.Add(Video);
        Video.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var now = DateTime.Now; var pt = Cursor.Position;
            bool dbl = (now - lastDown).TotalMilliseconds <= SystemInformation.DoubleClickTime
                && Math.Abs(pt.X - lastDownPt.X) <= 6 && Math.Abs(pt.Y - lastDownPt.Y) <= 6
                && (now - lastDrag).TotalMilliseconds > SystemInformation.DoubleClickTime;
            lastDown = dbl ? DateTime.MinValue : now; lastDownPt = pt;
            if (dbl) { if (DoubleClicked != null) BeginInvoke(new Action(() => DoubleClicked(this, EventArgs.Empty))); return; }
            pressed = true; dragged = false; dragStart = pt; dragCx = cx; dragCy = cy;
        };
        Video.MouseMove += (s, e) =>
        {
            if (!pressed || zoom < 1) return;
            var m = Cursor.Position; int dx = m.X - dragStart.X, dy = m.Y - dragStart.Y;
            if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
            dragged = true; lastDrag = DateTime.Now;
            double w, h; SurfaceSize(zoom, out w, out h);
            cx = dragCx - dx / w; cy = dragCy - dy / h;
            LayoutVideo();
        };
        Video.MouseUp += (s, e) => pressed = false;
    }

    // Новий запис: знову весь кадр (розмір кадру може бути іншим).
    public void Reset() { zoom = 0; srcW = srcH = 0; cx = cy = 0.5; Video.Cursor = Cursors.Default; LayoutVideo(); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutVideo(); }

    double TW { get { return Math.Max(1, ClientSize.Width); } }
    double TH { get { return Math.Max(1, ClientSize.Height); } }

    void SurfaceSize(double z, out double w, out double h)
    {
        double s = Math.Max(TW / srcW, TH / srcH) * z;
        w = srcW * s; h = srcH * s;
    }

    double MaxZoomHere()
    {
        double w, h; SurfaceSize(1, out w, out h);
        return Math.Max(1, Math.Min(MaxZoom, Math.Min(MaxSurface / w, MaxSurface / h)));
    }

    void LayoutVideo()
    {
        if (zoom < 1 || srcW == 0) { Video.Bounds = new Rectangle(0, 0, (int)TW, (int)TH); return; }
        zoom = Math.Min(zoom, MaxZoomHere());
        double w, h; SurfaceSize(zoom, out w, out h);
        double x = TW / 2 - cx * w, y = TH / 2 - cy * h;
        x = Math.Max(TW - w, Math.Min(0, x)); y = Math.Max(TH - h, Math.Min(0, y));
        cx = (TW / 2 - x) / w; cy = (TH / 2 - y) / h;
        Video.Bounds = new Rectangle((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Ceiling(w) + 1, (int)Math.Ceiling(h) + 1);
    }

    // p — у координатах рамки; delta — як у WM_MOUSEWHEEL (120 на крок, від себе — наближення).
    public void Zoom(Point p, int delta)
    {
        if (srcW == 0)
        {
            uint w0, h0; IntPtr pl = Player();
            if (pl == IntPtr.Zero || LibVlc.libvlc_video_get_size(pl, 0, out w0, out h0) != 0 || w0 == 0 || h0 == 0) return;
            srcW = w0; srcH = h0;
        }
        double u, v;
        if (zoom < 1)
        {
            double s = Math.Min(TW / srcW, TH / srcH), dw = srcW * s, dh = srcH * s;
            u = (p.X - (TW - dw) / 2) / dw; v = (p.Y - (TH - dh) / 2) / dh;
        }
        else { u = (p.X - Video.Left) / (double)(Video.Width - 1); v = (p.Y - Video.Top) / (double)(Video.Height - 1); }
        u = Math.Max(0, Math.Min(1, u)); v = Math.Max(0, Math.Min(1, v));
        double nz;
        if (zoom < 1) { if (delta <= 0) return; nz = 1; } // перший крок: кадр на всю рамку
        else
        {
            nz = zoom * Math.Pow(1.25, delta / 120.0);
            if (nz < 1) { zoom = 0; LayoutVideo(); Video.Cursor = Cursors.Default; return; }
            nz = Math.Min(MaxZoomHere(), nz);
        }
        zoom = nz;
        double w, h; SurfaceSize(zoom, out w, out h);
        cx = (TW / 2 - (p.X - u * w)) / w; cy = (TH / 2 - (p.Y - v * h)) / h;
        LayoutVideo();
        Video.Cursor = Cursors.SizeAll;
    }
}

class PlaybackForm : Form, IMessageFilter
{
    readonly Config cfg;
    readonly IntPtr vlc;
    readonly ComboBox camBox;
    readonly DateTimePicker datePick;
    readonly Label status, countLabel, timeLabel;
    readonly Panel video;
    readonly ZoomStage stage;
    readonly Panel top, right, center;
    readonly ComboBox speedBox;
    readonly Button fsButton, muteButton;
    // Звук: вимикаємо доріжкою плеєра (libvlc_audio_set_mute у Windows глушить усю програму). Вибір діє до кінця сеансу.
    static bool muted;
    int audioTrack = -1;
    // Швидкість: 2× віддає сама камера (scale 2/1), повільніше — VLC сповільнює відтворення.
    static readonly double[] Speeds = { 0.25, 0.5, 1, 2 };
    double speed = 1, posFactor = 1; // posFactor: секунд запису на секунду часу плеєра
    bool fullscreen; Rectangle normalBounds; FormWindowState normalState;
    readonly Timeline timeline;
    readonly ListView list;
    readonly Button playButton, saveButton;
    SdDownload download;
    readonly System.Windows.Forms.Timer tick;
    // Клієнти живуть увесь сеанс програми: кожен вхід камера рахує як спробу, тож не входимо зайвий раз.
    static readonly Dictionary<string, TapoClient> clients = new Dictionary<string, TapoClient>();

    TapoClient client;
    Camera cam;
    int loadToken;
    // Відтворення.
    IntPtr media, player;
    TapoStream stream;
    LocalRelay relay;
    DateTime playStart;
    bool paused;
    readonly object playLock = new object();
    int playToken;
    int lastState = -1;
    // Зупинка попереднього плеєра йде у фоні. Новий плеєр чекає її кінця: поки старий тримає вікно відео,
    // новий не може в нього малювати й відкриває власне вікно VLC (його не закрити).
    volatile ManualResetEvent lastStop;

    public PlaybackForm(Config cfg, IntPtr vlc, Camera start)
    {
        this.cfg = cfg; this.vlc = vlc;
        Text = "Записи з карти пам'яті"; BackColor = Color.FromArgb(18, 18, 18); ForeColor = Color.Gainsboro;
        Size = new Size(1240, 780); MinimumSize = new Size(820, 520); StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9.5f); KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), WrapContents = false };
        camBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        foreach (var c in cfg.Cameras) if (c.Enabled && c.Host.Trim().Length > 0 && c.Protocol != "url") camBox.Items.Add(c);
        var prev = Btn("◀", "Попередній день"); var next = Btn("▶", "Наступний день");
        datePick = new DateTimePicker { Format = DateTimePickerFormat.Long, Width = 210, MaxDate = DateTime.Today.AddDays(1) };
        status = new Label { AutoSize = false, Width = 460, Height = 24, AutoEllipsis = true, ForeColor = Color.FromArgb(150, 170, 200), Margin = new Padding(16, 6, 0, 0) };
        var pwd = new LinkLabel { Text = "Пароль акаунта Tapo", AutoSize = true, LinkColor = Color.FromArgb(120, 160, 230), Margin = new Padding(16, 6, 0, 0) };
        top.Controls.AddRange(new Control[] { camBox, prev, datePick, next, pwd, status });

        right = new Panel { Dock = DockStyle.Right, Width = 330, Padding = new Padding(8, 0, 8, 8) };
        countLabel = new Label { Dock = DockStyle.Top, Height = 28, Text = "Виявлені події", Font = new Font("Segoe UI Semibold", 10f), TextAlign = ContentAlignment.MiddleLeft };
        list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BackColor = Color.FromArgb(26, 26, 26),
            ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, MultiSelect = false };
        list.Columns.Add("Час", 90); list.Columns.Add("Подія", 70); list.Columns.Add("Тривалість", 90);
        // Тип події — значком (назва — у підказці).
        list.OwnerDraw = true; list.ShowItemToolTips = true;
        list.DrawColumnHeader += (s, e) => e.DrawDefault = true;
        list.DrawItem += (s, e) => { };
        list.DrawSubItem += (s, e) =>
        {
            var ev = (SdEvent)e.Item.Tag;
            bool sel = e.Item.Selected;
            using (var bg = new SolidBrush(sel ? Color.FromArgb(0, 110, 200) : list.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
            var fg = sel ? Color.White : e.Item.ForeColor;
            if (e.ColumnIndex == 1)
            {
                int sz = Math.Min(e.Bounds.Height - 4, 16), x = e.Bounds.X + 8;
                // Кілька об'єктів — кілька значків, кожен свого кольору.
                foreach (int k in ev.Kinds.Count > 0 ? ev.Kinds : new List<int> { ev.Kind })
                {
                    SdIcons.DrawIcon(e.Graphics, k, new RectangleF(x, e.Bounds.Y + (e.Bounds.Height - sz) / 2f, sz, sz), sel ? Color.White : (k < 3 ? SdIcons.ColorOf(k) : fg));
                    x += sz + 6;
                }
            }
            else TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        right.Controls.Add(list); right.Controls.Add(countLabel);

        center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 8) };
        stage = new ZoomStage { Dock = DockStyle.Fill, Player = () => player };
        video = stage.Video;
        video.Paint += (s, e) =>
        {
            if (player != IntPtr.Zero) return;
            TextRenderer.DrawText(e.Graphics, "Оберіть подію або місце на шкалі", Font, stage.ClientRectangle, Color.FromArgb(110, 110, 110),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 110 };
        timeline = new Timeline { Dock = DockStyle.Fill };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(0, 4, 0, 0), WrapContents = false };
        playButton = Btn(PauseGlyph, "Пауза / продовжити (пробіл)");
        playButton.Width = 44; playButton.Font = new Font("Segoe UI Symbol", 10f);
        timeLabel = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), Margin = new Padding(10, 5, 0, 0), Text = "" };
        var hint = new Label { AutoSize = true, ForeColor = Color.FromArgb(120, 120, 120), Margin = new Padding(16, 7, 0, 0),
            Text = "Шкала: клік — відтворити звідси, колесо — масштаб. Відео: колесо — наближення, подвійний клік — повний екран" };
        speedBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64, Margin = new Padding(8, 3, 0, 0), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(40, 40, 40), ForeColor = Color.Gainsboro };
        foreach (var sp in Speeds) speedBox.Items.Add(SpeedText(sp));
        speedBox.SelectedIndex = Array.IndexOf(Speeds, 1.0);
        new ToolTip().SetToolTip(speedBox, "Швидкість відтворення ([ і ] — повільніше / швидше)");
        fsButton = Btn("⛶", "Повний екран (F11 або подвійний клік по відео; Esc — вийти)");
        fsButton.Font = new Font("Segoe UI Symbol", 10f);
        muteButton = Btn(muted ? "🔇" : "🔊", "Звук увімкнути / вимкнути (M)");
        muteButton.Font = new Font("Segoe UI Emoji", 9.5f);
        saveButton = Btn("Зберегти на ПК…", "Зберегти вибрану подію або проміжок часу у файл MP4 на комп'ютері");
        saveButton.Width = 150; saveButton.Margin = new Padding(14, 0, 0, 0);
        var backButton = Btn("⏪", "Перемотка назад: ще раз — швидше (4×, 8×, 16×, 32×), ▶ або пробіл — звичайне відтворення (Ctrl+←).\nСтрілка ← — назад на 10 с, Shift+← — на хвилину");
        var fwdButton = Btn("⏩", "Перемотка вперед: ще раз — швидше (4×, 8×, 16×, 32×), ▶ або пробіл — звичайне відтворення (Ctrl+→).\nСтрілка → — вперед на 10 с, Shift+→ — на хвилину");
        backButton.Font = fwdButton.Font = new Font("Segoe UI Symbol", 10f);
        backButton.Click += (s, e) => Trick(-1);
        fwdButton.Click += (s, e) => Trick(1);
        // Кадр перемотки: лишається на екрані, поки камера віддає наступний (інакше між кроками було б чорне тло).
        trickView = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Visible = false };
        trickView.DoubleClick += (s, e) => ToggleFullscreen();
        stage.Controls.Add(trickView); trickView.BringToFront();
        controls.Controls.AddRange(new Control[] { backButton, playButton, fwdButton, muteButton, speedBox, fsButton, timeLabel, saveButton, hint });
        bottom.Controls.Add(timeline); bottom.Controls.Add(controls);
        center.Controls.Add(stage); center.Controls.Add(bottom);

        Controls.Add(center); Controls.Add(right); Controls.Add(top);

        camBox.SelectedIndexChanged += (s, e) => { cam = camBox.SelectedItem as Camera; StopPlayback(); LoadDay(); };
        datePick.ValueChanged += (s, e) => { StopPlayback(); LoadDay(); };
        prev.Click += (s, e) => datePick.Value = datePick.Value.Date.AddDays(-1);
        next.Click += (s, e) => { if (datePick.Value.Date < DateTime.Today) datePick.Value = datePick.Value.Date.AddDays(1); };
        pwd.LinkClicked += (s, e) => { if (AskPassword()) { lock (clients) clients.Clear(); LoadDay(); } };
        timeline.Seek += t => PlayFrom(t);
        list.SelectedIndexChanged += (s, e) =>
        {
            if (list.SelectedItems.Count == 0) return;
            var ev = (SdEvent)list.SelectedItems[0].Tag;
            timeline.CenterOn(ev.Start);
            PlayFrom(ev.Start.AddSeconds(-2));
        };
        // Контекстне меню події: відтворити або зберегти саме її (без перемикання відтворення).
        var evMenu = new ContextMenuStrip();
        SdEvent menuEvent = null;
        var miPlay = evMenu.Items.Add("Відтворити");
        var miSave = evMenu.Items.Add("Зберегти на ПК…");
        miSave.Font = new Font(miSave.Font, FontStyle.Bold);
        miPlay.Click += (s, e) => { if (menuEvent != null) { timeline.CenterOn(menuEvent.Start); PlayFrom(menuEvent.Start.AddSeconds(-2)); } };
        miSave.Click += (s, e) => { if (menuEvent != null) SaveClicked(menuEvent); };
        list.MouseUp += (s, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = list.GetItemAt(e.X, e.Y);
            if (hit == null) return;
            menuEvent = (SdEvent)hit.Tag;
            bool busy = download != null && !download.Done;
            miSave.Enabled = !busy; miPlay.Enabled = !busy;
            evMenu.Show(list, e.Location);
        };
        playButton.Click += (s, e) => TogglePause();
        speedBox.SelectedIndexChanged += (s, e) => SetSpeed(Speeds[speedBox.SelectedIndex]);
        fsButton.Click += (s, e) => ToggleFullscreen();
        muteButton.Click += (s, e) => ToggleMute();
        stage.DoubleClicked += (s, e) => ToggleFullscreen();
        Application.AddMessageFilter(this);
        FormClosed += (s, e) => Application.RemoveMessageFilter(this);
        saveButton.Click += (s, e) => SaveClicked(null);
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Space && !(ActiveControl is ComboBox)) { TogglePause(); e.Handled = true; }
            else if (e.KeyCode == Keys.F11) { ToggleFullscreen(); e.Handled = true; }
            else if (e.KeyCode == Keys.M && !(ActiveControl is ComboBox)) { ToggleMute(); e.Handled = true; }
            else if (e.KeyCode == Keys.OemOpenBrackets || e.KeyCode == Keys.OemCloseBrackets)
            {
                int i = speedBox.SelectedIndex + (e.KeyCode == Keys.OemCloseBrackets ? 1 : -1);
                if (i >= 0 && i < Speeds.Length) speedBox.SelectedIndex = i;
                e.Handled = true;
            }
            else if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) && !(ActiveControl is ComboBox) && !(ActiveControl is DateTimePicker))
            {
                if (e.Control) Trick(e.KeyCode == Keys.Left ? -1 : 1);
                else { int sec = e.Shift ? 60 : 10; Jump(e.KeyCode == Keys.Left ? -sec : sec); }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape) { if (fullscreen) ToggleFullscreen(); else Close(); }
        };
        jumpTimer = new System.Windows.Forms.Timer { Interval = 450 };
        jumpTimer.Tick += (s, e) => { jumpTimer.Stop(); var t = jumpTarget; jumpTarget = DateTime.MinValue; if (t > DateTime.MinValue) PlayFrom(t); };
        trickTimer = new System.Windows.Forms.Timer { Interval = 150 };
        trickTimer.Tick += (s, e) => TrickTick();
        tick = new System.Windows.Forms.Timer { Interval = 500 };
        tick.Tick += (s, e) => UpdatePosition();
        FormClosing += (s, e) =>
        {
            if (download != null && !download.Done)
            {
                if (MessageBox.Show(this, "Іде збереження на ПК. Зупинити його? Уже збережена частина лишиться у файлі.", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) { e.Cancel = true; return; }
                download.Cancel();
            }
            tick.Stop(); StopPlayback();
        };

        Shown += (s, e) =>
        {
            tick.Start();
            if (cfg.CloudPassword.Length == 0 && !AskPassword()) { Close(); return; }
            int i = start != null ? camBox.Items.IndexOf(start) : -1;
            if (camBox.Items.Count > 0) camBox.SelectedIndex = Math.Max(0, i); // запускає LoadDay
            else SetStatus("немає увімкнених камер");
        };
    }

    static Button Btn(string text, string tip)
    {
        var b = new Button { Text = text, Width = 34, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 40, 40), ForeColor = Color.Gainsboro, Margin = new Padding(4, 0, 0, 0) };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 70);
        new ToolTip().SetToolTip(b, tip);
        return b;
    }

    const string PauseGlyph = "⏸";

    readonly ToolTip statusTip = new ToolTip();
    void SetStatus(string s) { status.Text = s; statusTip.SetToolTip(status, s); }

    static string Friendly(Exception ex)
    {
        var te = ex as TapoException;
        if (te != null && te.Code == -71103) return "камера зайнята: записи з неї вже переглядають (можливо, у застосунку Tapo); закрийте перегляд і спробуйте ще раз";
        if (te != null) return ex.Message;
        if (ex is System.Net.Sockets.SocketException || ex is System.IO.IOException || ex is TimeoutException) return "камера недоступна або не відповідає";
        if (ex is System.Security.Authentication.AuthenticationException) return "не вдалося встановити захищене з'єднання з камерою";
        return ex.Message;
    }

    bool AskPassword()
    {
        using (var f = new PasswordForm())
        {
            if (f.ShowDialog(this) != DialogResult.OK) return false;
            // Колишній пароль іде в попередні: камера, що ще не отримала новий, пустить зі старим.
            cfg.SetCloudPassword(f.Password, null);
            try { cfg.Save(); } catch (Exception ex) { MessageBox.Show(this, "Не вдалося зберегти пароль: " + ex.Message, Text); }
            return true;
        }
    }

    TapoClient ClientFor(Camera c)
    {
        lock (clients)
        {
            TapoClient t;
            if (!clients.TryGetValue(c.Host, out t)) clients[c.Host] = t = new TapoClient(c.Host, cfg.TapoPasswords(), c.User, c.Password);
            return t;
        }
    }

    // ---- Записи й події за день ----

    void LoadDay()
    {
        if (cam == null) return;
        var day = datePick.Value.Date;
        var c = cam;
        int token = ++loadToken;
        client = ClientFor(c);
        var cl = client;
        timeline.Day = day; timeline.Segments = new List<DateTime[]>(); timeline.SdEvents = new List<SdEvent>(); timeline.Invalidate();
        list.Items.Clear(); countLabel.Text = "Виявлені події";
        SetStatus("завантаження…");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            List<DateTime[]> segs = null; List<SdEvent> evs = null; string error = null; int code = 0;
            try
            {
                cl.SyncTime();
                List<long[]> rawSegs;
                // -71103: камера тимчасово зайнята (найімовірніше, записи саме переглядають в іншому місці) — ще одна спроба за 3 с.
                try { rawSegs = cl.Segments(day); }
                catch (TapoException ex) { if (ex.Code != -71103) throw; Thread.Sleep(3000); rawSegs = cl.Segments(day); }
                segs = rawSegs.Select(s => new[] { cl.CamToLocal(s[0]), cl.CamToLocal(s[1]) }).ToList();
                var raw = cl.Detections(cl.LocalToCam(day), cl.LocalToCam(day.AddDays(1)) - 1);
                evs = raw.Select(d => SdEvent.FromTapo(cl, d)).Where(e => e != null).OrderByDescending(e => e.Start).ToList();
                if (raw.Count > 0) cl.Log("приклад події: " + TapoClient.ToJson(raw[0]));
                cl.Log("день " + day.ToString("yyyy-MM-dd") + ": відрізків " + segs.Count + ", подій " + evs.Count);
            }
            catch (Exception ex) { error = Friendly(ex); code = ex is TapoException ? ((TapoException)ex).Code : 0; cl.Log("помилка: " + ex.Message); }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (token != loadToken) return;
                    if (code == TapoClient.RiskyCode)
                    {
                        SetStatus("вхід не виконано: " + error);
                        var answer = MessageBox.Show(this, c.Name + " (" + c.Host + ") вже не прийняла пароль акаунта Tapo, і " + error + ".\n\n" +
                            "Після останньої спроби камера заблокує вхід на 30 хвилин. Спершу відкрийте цю камеру в застосунку Tapo " +
                            "(телефон у тій самій мережі Wi-Fi), щоб вона отримала новий пароль.\n\nСпробувати увійти зараз?",
                            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                        if (answer == DialogResult.Yes) { TapoClient.AllowAttempt(c.Host); LoadDay(); }
                        return;
                    }
                    if (error != null) { SetStatus(error); return; }
                    timeline.Segments = segs; timeline.SdEvents = evs;
                    if (evs.Count > 0) timeline.CenterOn(evs[0].Start);
                    else if (segs.Count > 0) timeline.CenterOn(segs[segs.Count - 1][1]);
                    timeline.Invalidate();
                    FillList(evs);
                    SetStatus(segs.Count == 0 ? "за цей день записів на карті немає" : "");
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    void FillList(List<SdEvent> evs)
    {
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var ev in evs)
        {
            var dur = ev.End - ev.Start;
            var it = new ListViewItem(new[] { ev.Start.ToString("HH:mm:ss"), ev.Name, dur.TotalSeconds >= 1 ? dur.ToString(@"mm\:ss") : "" })
            { Tag = ev, ForeColor = ev.Kind < 3 ? SdIcons.ColorOf(ev.Kind) : Color.Gainsboro, UseItemStyleForSubItems = true, ToolTipText = ev.Name };
            list.Items.Add(it);
        }
        list.EndUpdate();
        countLabel.Text = "Виявлені події (" + evs.Count + ")";
    }

    // ---- Відтворення ----

    // Перемотка: кілька натискань поспіль складаються, а потік перезапускається один раз, коли натискання скінчились.
    System.Windows.Forms.Timer jumpTimer;
    DateTime jumpTarget = DateTime.MinValue;
    void Jump(int seconds)
    {
        if (client == null || cam == null || timeline.Playhead == DateTime.MinValue) return;
        if (trick != 0) { var at = trickPos; StopTrick(false); timeline.Playhead = at; }
        var from = jumpTarget > DateTime.MinValue ? jumpTarget : timeline.Playhead;
        var day = from.Date;
        var t = from.AddSeconds(seconds);
        if (t < day) t = day;
        if (t > day.AddSeconds(86399)) t = day.AddSeconds(86399);
        if (t > DateTime.Now.AddSeconds(-5)) t = DateTime.Now.AddSeconds(-5);
        jumpTarget = t;
        timeline.Playhead = t; timeline.Invalidate();
        timeLabel.Text = t.ToString("HH:mm:ss");
        jumpTimer.Stop(); jumpTimer.Start();
    }

    // ---- Перемотка як у відеоплеєрі ----
    // Кроки (див. TrickFrame): кадр з потрібного місця, показ, далі наступне місце. Крок = швидкість × час, що минув,
    // тож 8× назад — це 8 секунд запису за секунду, як у звичайному плеєрі, лише кадри змінюються рідше.
    static readonly int[] TrickRates = { 4, 8, 16, 32 };
    int trick; // 0 — звичайне відтворення; <0 — назад, >0 — вперед; модуль — швидкість
    int trickGen; // номер сеансу перемотки: кадр зі старого сеансу не показуємо
    DateTime trickPos, trickWall;
    bool stepBusy, trickFirst;
    PictureBox trickView;
    System.Windows.Forms.Timer trickTimer;

    void Trick(int dir)
    {
        if (client == null || cam == null) return;
        if (download != null && !download.Done) return;
        if (trick == 0 && timeline.Playhead == DateTime.MinValue) return;
        if (trick != 0 && Math.Sign(trick) != dir) { StopTrick(true); return; } // протилежна кнопка — звичайне відтворення
        int abs = Math.Abs(trick);
        int next = abs == 0 ? TrickRates[0] : TrickRates[Math.Min(TrickRates.Length - 1, Array.IndexOf(TrickRates, abs) + 1)];
        if (trick == 0)
        {
            trickPos = jumpTarget > DateTime.MinValue ? jumpTarget : timeline.Playhead;
            jumpTarget = DateTime.MinValue; jumpTimer.Stop();
            // Звичайне відтворення зупиняємо: камера віддає записи одним потоком.
            lock (playLock) playToken++;
            StopPlayback(false);
            stage.Reset();
            trickView.Visible = true; trickView.BringToFront();
            trickGen++; trickFirst = true; trickWall = DateTime.Now;
            trickTimer.Start();
        }
        trick = dir * next;
        playButton.Text = "▶";
        TrickLabel();
    }

    void TrickLabel() { timeLabel.Text = (trick < 0 ? "⏪ " : "⏩ ") + Math.Abs(trick) + "×  " + trickPos.ToString("HH:mm:ss"); }

    void StopTrick(bool play)
    {
        if (trick == 0) return;
        trick = 0; trickGen++; trickTimer.Stop();
        timeLabel.Text = trickPos.ToString("HH:mm:ss");
        if (play) Start(trickPos); else HideTrickView();
    }

    void TrickTick()
    {
        if (trick == 0 || stepBusy) return;
        var now = DateTime.Now;
        DateTime? t = trickPos;
        if (!trickFirst)
        {
            double el = Math.Max(0.5, (now - trickWall).TotalSeconds);
            t = InRecording(trickPos.AddSeconds(trick * el), Math.Sign(trick));
        }
        trickWall = now; trickFirst = false;
        if (t == null) { StopTrick(true); return; } // дійшли до початку чи кінця записів — звичайне відтворення
        trickPos = t.Value;
        timeline.Playhead = trickPos; timeline.Follow(trickPos); timeline.Invalidate();
        TrickLabel();
        stepBusy = true;
        int gen = trickGen; var cl = client; var at = trickPos;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            TrickImage frame = TrickFrame.Grab(cl, at, () => gen != trickGen);
            try
            {
                BeginInvoke(new Action(() =>
                {
                    stepBusy = false;
                    if (gen != trickGen || frame == null) return;
                    var img = new Bitmap(frame.Width, frame.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    var d = img.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    Marshal.Copy(frame.Bgra, 0, d.Scan0, frame.Bgra.Length);
                    img.UnlockBits(d);
                    var old = trickView.Image; trickView.Image = img; if (old != null) old.Dispose();
                }));
            }
            catch (InvalidOperationException) { }
        });
    }
    // Місце в записі для кроку перемотки: проміжки без запису перестрибуємо; null — записів далі немає.
    DateTime? InRecording(DateTime t, int dir)
    {
        var day = timeline.Day;
        var last = DateTime.Now.AddSeconds(-5);
        var segs = timeline.Segments;
        if (segs == null || segs.Count == 0)
        {
            if (t < day) return trickPos > day ? day : (DateTime?)null;
            if (t > last) return null;
            return t;
        }
        foreach (var s in segs) if (t >= s[0] && t <= s[1]) return t <= last ? t : (DateTime?)null;
        if (dir < 0)
        {
            DateTime[] best = null;
            foreach (var s in segs) if (s[1] < t && (best == null || s[1] > best[1])) best = s;
            if (best != null) { var r = best[1].AddSeconds(-3); return r < best[0] ? best[0] : r; }
            // Раніше записів немає: один крок на самий початок, далі — кінець.
            DateTime first = segs.Min(s => s[0]);
            return trickPos > first ? first : (DateTime?)null;
        }
        DateTime[] nxt = null;
        foreach (var s in segs) if (s[0] > t && (nxt == null || s[0] < nxt[0])) nxt = s;
        return nxt != null && nxt[0] <= last ? nxt[0] : (DateTime?)null;
    }

    void PlayFrom(DateTime t)
    {
        if (trick != 0) { trick = 0; trickGen++; trickTimer.Stop(); }
        Start(t);
    }

    void Start(DateTime t)
    {
        if (client == null || cam == null) return;
        if (download != null && !download.Done) { SetStatus("іде збереження на ПК — камера віддає записи лише одним потоком; дочекайтеся або скасуйте"); return; }
        var cl = client;
        int token;
        lock (playLock) token = ++playToken;
        StopPlayback(false);
        paused = false; playButton.Text = PauseGlyph;
        playStart = t; timeline.Playhead = t; timeline.Invalidate();
        stage.Reset(); audioTrack = -1;
        double sp = speed; posFactor = sp >= 2 ? 2 : 1;
        timeLabel.Text = t.ToString("HH:mm:ss");
        SetStatus("підключення до відео…");
        IntPtr hwnd = video.Handle;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            TapoStream st = null; string error = null;
            try
            {
                TrickFrame.Idle.WaitOne(8000); // крок перемотки ще може тримати потік камери
                string uid = cl.UserId, pw = cl.StreamPassword; // після входу: пароль, який ця камера прийняла
                long from = cl.LocalToCam(t), to = cl.LocalToCam(t.Date.AddDays(1)) - 1;
                st = new TapoStream(cl.Host, pw, uid, from, to);
                if (sp >= 2) st.Scale = "2/1";
                st.Open();
            }
            catch (Exception ex) { error = Friendly(ex); cl.Log("відео: " + ex.Message); if (st != null) st.Close(); st = null; }
            var prev = lastStop;
            if (st != null && prev != null && !prev.WaitOne(8000)) cl.Log("плеєр: попередній не зупинився за 8 с");
            lock (playLock)
            {
                if (token != playToken) { if (st != null) st.Close(); return; }
                if (st != null) { StartPlayer(st, hwnd); if (sp < 1) LibVlc.libvlc_media_player_set_rate(player, (float)sp); }
            }
            try { BeginInvoke(new Action(() => { if (token == playToken) { if (error != null) HideTrickView(); SetStatus(error ?? ""); video.Invalidate(); } })); }
            catch (InvalidOperationException) { }
        });
    }

    void StartPlayer(TapoStream st, IntPtr hwnd)
    {
        stream = st;
        // Як мережевий потік (див. LocalRelay): інакше картинка застигає за секунду-дві.
        relay = new LocalRelay(st);
        media = LibVlc.libvlc_media_new_location(vlc, LibVlc.Utf8(relay.Url));
        LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(":demux=ts"));
        // Запас 1,5 с на затримки мережі. Мітки PCR у потоці камери рідкі (раз на 2 с) і без випередження —
        // з ними VLC показує кадри пачками; годинник за мітками кадрів (PTS) дає рівні 15 кадрів/с.
        foreach (var o in new[] { ":network-caching=1500", ":no-ts-trust-pcr" }) LibVlc.libvlc_media_add_option(media, LibVlc.Utf8(o));
        player = LibVlc.libvlc_media_player_new_from_media(media);
        LibVlc.libvlc_video_set_mouse_input(player, 0);
        LibVlc.libvlc_video_set_key_input(player, 0);
        LibVlc.libvlc_media_player_set_hwnd(player, hwnd);
        LibVlc.libvlc_media_player_play(player);
    }

    void StopPlayback()
    {
        lock (playLock) playToken++;
        if (trick != 0) { trick = 0; trickGen++; trickTimer.Stop(); }
        HideTrickView();
        StopPlayback(true);
    }

    void HideTrickView()
    {
        if (trickView == null || !trickView.Visible) return;
        trickView.Visible = false;
        var old = trickView.Image; trickView.Image = null; if (old != null) old.Dispose();
    }

    void StopPlayback(bool invalidate)
    {
        IntPtr m, p; TapoStream st; LocalRelay r;
        lock (playLock) { m = media; p = player; st = stream; r = relay; media = player = IntPtr.Zero; stream = null; relay = null; }
        if (st != null) st.Close(); // Read повертає 0 — VLC закінчує
        if (r != null) r.Dispose();
        if (p != IntPtr.Zero || m != IntPtr.Zero)
        {
            var done = new ManualResetEvent(false);
            lastStop = done;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (p != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(p); LibVlc.libvlc_media_player_release(p); }
                    if (m != IntPtr.Zero) LibVlc.libvlc_media_release(m);
                }
                finally { done.Set(); }
            });
        }
        if (invalidate && IsHandleCreated) video.Invalidate();
    }

    void TogglePause()
    {
        if (trick != 0) { StopTrick(true); return; }
        if (player == IntPtr.Zero) return;
        paused = !paused;
        LibVlc.libvlc_media_player_set_pause(player, paused ? 1 : 0);
        playButton.Text = paused ? "▶" : PauseGlyph;
    }

    void ToggleMute()
    {
        muted = !muted;
        muteButton.Text = muted ? "🔇" : "🔊";
        if (player != IntPtr.Zero) EnforceAudio(player);
    }

    // Доріжка звуку з'являється, коли VLC розбере потік, тож перевіряємо щопівсекунди.
    void EnforceAudio(IntPtr p)
    {
        int cur = LibVlc.libvlc_audio_get_track(p);
        if (muted) { if (cur != -1) { audioTrack = cur; LibVlc.libvlc_audio_set_track(p, -1); } }
        else if (cur == -1 && audioTrack >= 0) LibVlc.libvlc_audio_set_track(p, audioTrack);
    }

    static string SpeedText(double s) { return s == 0.25 ? "¼×" : s == 0.5 ? "½×" : s.ToString("0", CultureInfo.InvariantCulture) + "×"; }

    void SetSpeed(double s)
    {
        if (s == speed) return;
        bool restart = (s >= 2) != (speed >= 2); // 2× задає камера: потік треба відкрити заново з поточного місця
        speed = s;
        if (player == IntPtr.Zero) return;
        if (restart) { PlayFrom(timeline.Playhead > DateTime.MinValue ? timeline.Playhead : playStart); return; }
        // Між ¼×, ½× і 1× — без перепідключення.
        LibVlc.libvlc_media_player_set_rate(player, (float)s);
    }

    // Повний екран: лише відео й панель керування; Esc, F11 або подвійний клік — назад.
    void ToggleFullscreen()
    {
        if (!fullscreen)
        {
            normalState = WindowState;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            normalBounds = Bounds;
            top.Visible = right.Visible = false; center.Padding = new Padding(0);
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
            fullscreen = true;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = normalBounds; WindowState = normalState;
            top.Visible = right.Visible = true; center.Padding = new Padding(8, 0, 0, 8);
            fullscreen = false;
        }
    }

    // Колесо миші над відео — наближення (над шкалою і списком колесо працює як завжди).
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A || Form.ActiveForm != this || !stage.IsHandleCreated) return false;
        var pos = Cursor.Position;
        if (!stage.RectangleToScreen(stage.ClientRectangle).Contains(pos)) return false;
        stage.Zoom(stage.PointToClient(pos), (short)(((long)m.WParam >> 16) & 0xFFFF));
        return true;
    }

    // ---- Збереження на ПК ----
    // ev: подія з контекстного меню; null — вибрана в списку (або місце на шкалі).
    void SaveClicked(SdEvent ev)
    {
        if (download != null && !download.Done) { if (ev == null) { download.Cancel(); saveButton.Enabled = false; } return; }
        if (client == null || cam == null) return;
        DateTime from, to;
        if (ev == null) ev = list.SelectedItems.Count > 0 ? (SdEvent)list.SelectedItems[0].Tag : null;
        if (ev != null) { from = ev.Start.AddSeconds(-3); to = (ev.End > ev.Start ? ev.End : ev.Start.AddSeconds(20)).AddSeconds(3); }
        else
        {
            from = timeline.Playhead > DateTime.MinValue && timeline.Playhead.Date == timeline.Day ? timeline.Playhead : timeline.Day.AddHours(DateTime.Now.Hour);
            to = from.AddMinutes(1);
        }
        using (var f = new SaveRangeForm(timeline.Day, from, to))
        {
            if (f.ShowDialog(this) != DialogResult.OK) return;
            from = f.From; to = f.To;
        }
        StopPlayback();
        var c = cam; var cl = client;
        string file = SdDownload.NewPath(c, from);
        saveButton.Enabled = false;
        SetStatus("підготовка збереження…");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            SdDownload d = null; string error = null;
            try { string uid = cl.UserId; d = new SdDownload(vlc, c.Host, cl.StreamPassword, uid, cl.LocalToCam(from), cl.LocalToCam(to), file); }
            catch (Exception ex) { error = Friendly(ex); }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    saveButton.Enabled = true;
                    if (d == null) { SetStatus("не вдалося зберегти: " + error); return; }
                    download = d;
                    d.Finished += x => { try { BeginInvoke(new Action(() => DownloadDone(x))); } catch (InvalidOperationException) { } };
                    d.Start();
                    saveButton.Text = "Скасувати збереження";
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    void DownloadDone(SdDownload d)
    {
        saveButton.Text = "Зберегти на ПК…"; saveButton.Enabled = true;
        bool saved = System.IO.File.Exists(d.File);
        if (!saved) { SetStatus("не збережено: " + d.Error); return; }
        SetStatus((d.Error == "скасовано" ? "Збережено частину (" + Clock(d.Position) + "): " : "Збережено: ") + System.IO.Path.GetFileName(d.File));
        if (MessageBox.Show(this, "Збережено у файл:\n" + d.File + "\n\nВідкрити папку?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes)
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + d.File + "\""); } catch { }
    }

    static string Clock(TimeSpan t) { return ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00"); }

    void UpdatePosition()
    {
        var dl = download;
        if (dl != null && !dl.Done) SetStatus("Збереження на ПК: " + Clock(dl.Position) + " з " + Clock(dl.Duration) + " (камера віддає записи в реальному часі)");
        IntPtr p = player;
        var st = stream;
        if (p == IntPtr.Zero) return;
        EnforceAudio(p);
        long ms = LibVlc.libvlc_media_player_get_time(p);
        // Звичайне відтворення після перемотки показало кадр — прибираємо застиглий кадр перемотки.
        if (trick == 0 && ms > 0 && trickView.Visible) HideTrickView();
        if (ms > 0 && jumpTarget == DateTime.MinValue && trick == 0)
        {
            var now = playStart.AddMilliseconds(ms * posFactor);
            timeLabel.Text = now.ToString("HH:mm:ss");
            timeline.Playhead = now; timeline.Invalidate();
        }
        if (st != null && st.Error != null && status.Text.Length == 0) SetStatus(st.Error);
        int state = LibVlc.libvlc_media_player_get_state(p);
        if (state != lastState)
        {
            if (client != null) client.Log("плеєр: стан " + state + " на " + (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " с, отримано " + (st != null ? st.BytesReceived / 1024 : 0) + " КБ" + (st != null && st.Finished ? ", потік завершено" : "") + (st != null && st.Error != null ? ", " + st.Error : ""));
            lastState = state;
        }
        if (status.Text == "" && ms <= 0 && state == LibVlc.Error) SetStatus("VLC не зміг відтворити відео з камери");
    }
}

// Проміжок для збереження на ПК: час початку й кінця в межах вибраного дня.
class SaveRangeForm : Form
{
    readonly DateTimePicker from, to;
    readonly Label info;
    readonly DateTime day;
    public DateTime From { get { return day + from.Value.TimeOfDay; } }
    public DateTime To { get { return day + to.Value.TimeOfDay; } }

    public SaveRangeForm(DateTime day, DateTime start, DateTime end)
    {
        this.day = day.Date;
        Text = "Зберегти запис на ПК"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(14);
        Font = new Font("Segoe UI", 9.5f);
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        from = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm:ss", ShowUpDown = true, Width = 110, Value = DateTime.Today + start.TimeOfDay };
        to = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm:ss", ShowUpDown = true, Width = 110, Value = DateTime.Today + (end.Date > start.Date ? new TimeSpan(23, 59, 59) : end.TimeOfDay) };
        info = new Label { AutoSize = true, MaximumSize = new Size(360, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 8, 0, 0) };
        t.Controls.Add(new Label { Text = "Дата", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, 0);
        t.Controls.Add(new Label { Text = day.ToString("d MMMM yyyy"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) }, 1, 0);
        t.Controls.Add(new Label { Text = "Від", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, 1);
        t.Controls.Add(from, 1, 1);
        t.Controls.Add(new Label { Text = "До", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) }, 0, 2);
        t.Controls.Add(to, 1, 2);
        t.Controls.Add(info, 0, 3); t.SetColumnSpan(info, 2);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        var cancel = new Button { Text = "Скасувати", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "Зберегти", AutoSize = true };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        t.Controls.Add(buttons, 0, 4); t.SetColumnSpan(buttons, 2);
        Controls.Add(t);
        AcceptButton = ok; CancelButton = cancel;
        from.ValueChanged += (s, e) => UpdateInfo(); to.ValueChanged += (s, e) => UpdateInfo();
        ok.Click += (s, e) =>
        {
            var d = To - From;
            if (d.TotalSeconds < 2) { MessageBox.Show(this, "Кінець має бути пізніше за початок.", Text); return; }
            if (d.TotalHours > 2) { MessageBox.Show(this, "За один раз можна зберегти до 2 годин.", Text); return; }
            DialogResult = DialogResult.OK;
        };
        UpdateInfo();
    }

    void UpdateInfo()
    {
        var d = To - From;
        info.Text = d.TotalSeconds <= 0 ? "Кінець має бути пізніше за початок." :
            "Тривалість " + ((int)d.TotalMinutes) + ":" + d.Seconds.ToString("00") + ". Камера віддає записи лише в реальному часі, тож збереження триватиме приблизно стільки ж. Файл MP4 — у папці «Відео», підпапка CctvViewer.";
    }
}
