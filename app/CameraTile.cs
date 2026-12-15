// Плитка однієї камери: відео + написи поверх нього. Сама стежить за потоком і перепідключається.
using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

class CameraTile : Panel
{
    public static readonly string[] MarkNames = { "Людина", "Авто", "Тварина" };
    // Тварини — фіолетові: зелений колір має рамка камери, з якої йде звук.
    public static readonly Color[] MarkColors = { Color.FromRgb(235, 120, 20), Color.FromRgb(30, 120, 235), Color.FromRgb(150, 80, 220) };
    public static readonly Color SelColor = Color.FromRgb(40, 220, 90);
    const double FrameWidth = 4, SelWidth = 3;

    public readonly Camera Cam;
    public readonly VideoSurface Video = new VideoSurface();
    readonly Placeholder placeholder;
    readonly Canvas overlay = new Canvas { IsHitTestVisible = false };
    readonly Pill badge, title, rec;
    readonly LockMark lockMark = new LockMark();
    readonly Pill[] marks = new Pill[3];
    readonly Border frame = new Border { IsVisible = false, BorderThickness = new Thickness(FrameWidth) };
    readonly Border sel = new Border { IsVisible = false, BorderThickness = new Thickness(SelWidth), BorderBrush = new SolidColorBrush(SelColor) };
    public double TitleRightInset; // місце під кнопки в правому нижньому куті вікна

    readonly IntPtr vlc;
    readonly string url;
    // Звук декодується лише тоді, коли його слухають (одна камера на весь екран або вибрана кліком у сітці).
    volatile bool audio, hasAudio, muted;
    IntPtr media, player;
    readonly object sync = new object();
    volatile bool wanted, busy;
    bool offline, selected;
    DateTime lastProgress = DateTime.Now, startedAt = DateTime.Now;
    int lastBytes = -1, lastFrames = -1;
    // Коли востаннє з'явився новий кадр: дані можуть іти (звук, службові пакети), а відео — стояти.
    DateTime lastFrameAt = DateTime.Now;
    string status = "";

    // Миша: клік, подвійний клік, перетягування збільшеної картинки.
    Point dragStart; double dragCx, dragCy; bool pressed, dragged, clickArmed;

    public event EventHandler Clicked, DoubleClicked;

    public CameraTile(IntPtr vlc, Camera cam, string url, double maxZoom, bool audio)
    {
        this.vlc = vlc; Cam = cam; this.url = url; this.audio = audio;
        Video.MaxZoom = maxZoom;
        Background = Brushes.Black;
        ClipToBounds = true;
        placeholder = new Placeholder(this);
        badge = new Pill(0.72, true);
        title = new Pill(0.68, true);
        rec = new Pill(0.85, true) { IsVisible = false };
        for (int i = 0; i < 3; i++)
        {
            marks[i] = new Pill(0.9, false) { IsVisible = false, Back = MarkColors[i] };
            marks[i].Set(MarkNames[i], null, Colors.White);
            overlay.Children.Add(marks[i]);
        }
        overlay.Children.Add(frame); overlay.Children.Add(sel);
        overlay.Children.Add(badge); overlay.Children.Add(title); overlay.Children.Add(rec); overlay.Children.Add(lockMark);
        Children.Add(Video); Children.Add(placeholder); Children.Add(overlay);
        Video.FirstFrame += () => { PlaceTags(); };
        SetStatus(cam.Enabled ? "підключення…" : "вимкнено");
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var s = base.ArrangeOverride(finalSize);
        PlaceTags();
        return s;
    }

    // ---- Миша ----
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2)
        {
            clickArmed = false;
            if (DoubleClicked != null) Dispatcher.UIThread.Post(() => DoubleClicked(this, EventArgs.Empty));
            return;
        }
        pressed = true; dragged = false; clickArmed = true;
        dragStart = pt.Position; dragCx = Video.Cx; dragCy = Video.Cy;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!pressed || Video.Zoom < 1) return;
        var p = e.GetPosition(this);
        double dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
        if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        dragged = true;
        Video.Pan(dragCx, dragCy, dx, dy);
        PlaceTags();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool click = pressed && clickArmed && !dragged && e.InitialPressMouseButton == MouseButton.Left;
        pressed = false; dragged = false; clickArmed = false;
        e.Pointer.Capture(null);
        if (click && Clicked != null) Clicked(this, EventArgs.Empty);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Video.ZoomAt(e.GetPosition(Video), e.Delta.Y)) { PlaceTags(); e.Handled = true; }
        Cursor = Video.Zoom >= 1 ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
    }

    // ---- Звук і виділення ----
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

    // Вибрана кліком камера сітки: зелена рамка і звук (якщо не вимкнено кнопкою).
    public void SetActive(bool on, bool mute)
    {
        selected = on;
        sel.IsVisible = on;
        if (on) { audio = true; SetMuted(mute); }
        else { SetMuted(true); audio = false; }
        PlaceTags();
    }

    void Reopen()
    {
        if (!wanted) return;
        ThreadPool.QueueUserWorkItem(_ => Restart());
    }

    // ---- Позначки розпізнавання ----
    public void SetDetections(bool[] on)
    {
        bool changed = false; int first = -1;
        for (int i = 0; i < marks.Length; i++)
        {
            if (on[i] && first < 0) first = i;
            if (marks[i].IsVisible != on[i]) { marks[i].IsVisible = on[i]; changed = true; }
        }
        if (first >= 0) frame.BorderBrush = new SolidColorBrush(MarkColors[first]);
        if (frame.IsVisible != (first >= 0)) { frame.IsVisible = first >= 0; changed = true; }
        if (changed) PlaceTags();
    }

    public void SetRecording(string text)
    {
        if (text == null) { if (rec.IsVisible) { rec.IsVisible = false; PlaceTags(); } return; }
        rec.Set(text, Color.FromRgb(255, 40, 40), Color.FromRgb(255, 120, 120));
        if (!rec.IsVisible) rec.IsVisible = true;
        PlaceTags();
    }

    // Замок перед «Наживо», якщо камера не пускає до записів з карти.
    public void UpdateAuth()
    {
        var a = TapoClient.AuthOf(Cam.Host);
        bool show = true;
        if (a.Kind == AuthKind.Locked) lockMark.Set(Color.FromRgb(245, 60, 60), Math.Max(1, (int)Math.Ceiling((a.Until - DateTime.Now).TotalMinutes)) + " хв");
        else if (a.Kind == AuthKind.Rejected) lockMark.Set(Color.FromRgb(255, 150, 30), null);
        else show = false;
        ToolTip.SetTip(this, show && a.Message != null ? "Записи з карти: " + a.Message : null);
        if (lockMark.IsVisible != show) { lockMark.IsVisible = show; PlaceTags(); }
        else if (show) PlaceTags();
    }

    // Написи — у кутах самого кадру (без чорних полів).
    public void PlaceTags()
    {
        double W = Bounds.Width, H = Bounds.Height;
        if (W <= 0 || H <= 0) return;
        var v = Video.HasFrame ? Video.VisibleRect() : new Rect(0, 0, W, H);
        double left = Math.Max(0, v.Left), right = Math.Min(W, v.Right), top = Math.Max(0, v.Top), bottom = Math.Min(H, v.Bottom);
        double room = Math.Min(right, W - TitleRightInset) - left - 16;
        string full = Cam.Name + "  ·  " + Cam.Ip;
        title.Set(Pill.Measure(full, title) + 24 <= room ? full : Cam.Name, status.Length == 0 ? Color.FromRgb(60, 200, 90) : Color.FromRgb(230, 50, 50), Color.FromRgb(220, 220, 220));
        Size(badge); Size(title); Size(rec); Size(lockMark);
        Canvas.SetLeft(badge, right - badge.DesiredSize.Width - 8); Canvas.SetTop(badge, top + 8);
        double before = right - badge.DesiredSize.Width - 8;
        if (lockMark.IsVisible)
        {
            Canvas.SetLeft(lockMark, before - lockMark.DesiredSize.Width - 4);
            Canvas.SetTop(lockMark, top + 8 + (badge.DesiredSize.Height - lockMark.DesiredSize.Height) / 2);
            before -= lockMark.DesiredSize.Width + 4;
        }
        Canvas.SetLeft(rec, before - rec.DesiredSize.Width - 6); Canvas.SetTop(rec, top + 8);
        Canvas.SetLeft(title, left + 8); Canvas.SetTop(title, bottom - 8 - title.DesiredSize.Height);
        sel.Width = W; sel.Height = H; Canvas.SetLeft(sel, 0); Canvas.SetTop(sel, 0);
        if (selected) { left = Math.Max(left, SelWidth); top = Math.Max(top, SelWidth); right = Math.Min(right, W - SelWidth); bottom = Math.Min(bottom, H - SelWidth); }
        frame.Width = Math.Max(0, right - left); frame.Height = Math.Max(0, bottom - top);
        Canvas.SetLeft(frame, left); Canvas.SetTop(frame, top);
        double x = left + 8;
        foreach (var m in marks)
        {
            if (!m.IsVisible) continue;
            Size(m);
            Canvas.SetLeft(m, x); Canvas.SetTop(m, top + 8);
            x += m.DesiredSize.Width + 6;
        }
    }

    static void Size(Control c) { c.Measure(Avalonia.Size.Infinity); }

    void SetStatus(string s)
    {
        if (s == status) return;
        status = s;
        Action a = () =>
        {
            if (s.Length == 0) badge.Set("Наживо", Color.FromRgb(255, 40, 40), Colors.White);
            else badge.Set(char.ToUpper(s[0]) + s.Substring(1), Colors.Gray, Color.FromRgb(192, 192, 192));
            placeholder.IsVisible = s.Length > 0;
            placeholder.InvalidateVisual();
            PlaceTags();
        };
        if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a);
    }

    public string Status { get { return status; } }

    // ---- Плеєр ----
    public void Start()
    {
        if (!Cam.Enabled) { SetStatus("вимкнено"); return; }
        wanted = true; offline = false;
        SetStatus("підключення…");
        ThreadPool.QueueUserWorkItem(_ => Restart());
    }

    public void Stop()
    {
        wanted = false;
        ThreadPool.QueueUserWorkItem(_ => { lock (sync) Release(); });
    }

    public void Disable() { Stop(); SetStatus("вимкнено"); Video.Clear(); }

    void Release()
    {
        if (player != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(player); LibVlc.libvlc_media_player_release(player); player = IntPtr.Zero; }
        if (media != IntPtr.Zero) { LibVlc.libvlc_media_release(media); media = IntPtr.Zero; }
        Video.ReleaseBuffers();
    }

    void Restart()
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
                Video.Attach(player);
                LibVlc.libvlc_media_player_play(player);
                startedAt = lastProgress = lastFrameAt = DateTime.Now; lastBytes = lastFrames = -1;
            }
            finally { busy = false; }
        }
    }

    public bool SnapshotNow(string path)
    {
        if (!Monitor.TryEnter(sync, 2000)) return false;
        try { return status.Length == 0 && Snapshots.FromPlayer(player, path); }
        finally { Monitor.Exit(sync); }
    }

    void RestartNow() { ThreadPool.QueueUserWorkItem(_ => Restart()); }

    // Раз на 2 с з UI-потоку: чи йде відео; якщо ні — перепідключення не частіше разу на 5 с.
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
            if (hasAudio) EnforceAudio();
            offline = false; SetStatus(Video.HasFrame ? "" : "підключення…"); return;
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
            if ((DateTime.Now - startedAt).TotalSeconds >= 5)
            {
                startedAt = DateTime.Now;
                ThreadPool.QueueUserWorkItem(_ => Restart());
            }
        }
        else SetStatus(offline ? "немає зв'язку" : "підключення…");
    }

    // Заставка, поки відео немає: перекреслена камера з поясненням.
    class Placeholder : Control
    {
        readonly CameraTile t;
        public Placeholder(CameraTile t) { this.t = t; IsHitTestVisible = false; }
        public override void Render(DrawingContext g)
        {
            if (t.status.Length == 0) return;
            double W = Bounds.Width, H = Bounds.Height;
            g.FillRectangle(Brushes.Black, new Rect(0, 0, W, H));
            double s = Math.Max(24, Math.Min(90, Math.Min(W, H) / 4));
            double cx = W / 2, cy = H / 2 - s * 0.25;
            bool off = !t.Cam.Enabled;
            byte c = (byte)(off ? 70 : 90);
            var col = new SolidColorBrush(Color.FromRgb(c, c, c));
            var pen = new Pen(col, Math.Max(2, s / 14)) { LineJoin = PenLineJoin.Round };
            var body = new Rect(cx - s * 0.55, cy - s * 0.32, s * 0.8, s * 0.64);
            g.DrawRectangle(null, pen, body, s * 0.1, s * 0.1);
            var lens = new StreamGeometry();
            using (var ctx = lens.Open())
            {
                ctx.BeginFigure(new Point(body.Right + s * 0.06, cy - s * 0.12), false);
                ctx.LineTo(new Point(cx + s * 0.55, cy - s * 0.28)); ctx.LineTo(new Point(cx + s * 0.55, cy + s * 0.28));
                ctx.LineTo(new Point(body.Right + s * 0.06, cy + s * 0.12)); ctx.EndFigure(true);
            }
            g.DrawGeometry(null, pen, lens);
            g.DrawEllipse(null, pen, new Point(body.X + body.Width / 2, cy), s * 0.14, s * 0.14);
            g.DrawLine(new Pen(Brushes.Black, pen.Thickness * 3), new Point(cx - s * 0.62, cy - s * 0.5), new Point(cx + s * 0.62, cy + s * 0.5));
            g.DrawLine(pen, new Point(cx - s * 0.62, cy - s * 0.5), new Point(cx + s * 0.62, cy + s * 0.5));
            string text = off ? "Камера вимкнена" : t.status == "немає зв'язку" ? "Камера недоступна" : "Підключення…";
            var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, Math.Max(12, s / 5.5), col);
            g.DrawText(ft, new Point(cx - ft.Width / 2, cy + s * 0.5));
        }
    }
}

// Напис на темній заокругленій підкладці (за потреби напівпрозорій) з кольоровою крапкою.
class Pill : Control
{
    public Color Back = Color.FromRgb(24, 24, 24);
    readonly double opacity;
    readonly bool round;
    string text = "";
    Color? dot;
    Color fore = Colors.White;
    static readonly Typeface Face = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    const double FontSize = 12.5;

    public Pill(double opacity, bool round) { this.opacity = opacity; this.round = round; IsHitTestVisible = false; }

    public void Set(string t, Color? d, Color f)
    {
        if (t == text && d == dot && f == fore) return;
        text = t; dot = d; fore = f;
        InvalidateMeasure(); InvalidateVisual();
    }

    FormattedText Ft() { return new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, FontSize, new SolidColorBrush(fore)); }

    public static double Measure(string t, Pill p)
    {
        return new FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, FontSize, Brushes.White).Width + (p.dot.HasValue ? 14 : 0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var ft = Ft();
        double d = dot.HasValue ? 12 : 0;
        return new Size(Math.Ceiling(ft.Width + d + (round ? 20 : 12)), Math.Ceiling(ft.Height + 8));
    }

    public override void Render(DrawingContext g)
    {
        double W = Bounds.Width, H = Bounds.Height;
        var bg = new SolidColorBrush(Back, opacity);
        double r = round ? H / 2 : 3;
        g.DrawRectangle(bg, null, new Rect(0, 0, W, H), r, r);
        double x = round ? 10 : 6;
        if (dot.HasValue)
        {
            double d = 7;
            g.DrawEllipse(new SolidColorBrush(dot.Value), null, new Point(x + d / 2, H / 2), d / 2, d / 2);
            x += d + 5;
        }
        var ft = Ft();
        g.DrawText(ft, new Point(x, (H - ft.Height) / 2));
    }
}

// Замок без фону: червоний (вхід заблоковано, поруч хвилини) чи помаранчевий (пароль не прийнято).
class LockMark : Control
{
    Color color = Colors.Red;
    string text;
    static readonly Typeface Face = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    public LockMark() { IsVisible = false; IsHitTestVisible = false; }

    public void Set(Color c, string t)
    {
        if (c == color && t == text) return;
        color = c; text = t;
        InvalidateMeasure(); InvalidateVisual();
    }

    FormattedText Ft() { return new FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 13, new SolidColorBrush(color)); }

    protected override Size MeasureOverride(Size availableSize)
    {
        double tw = string.IsNullOrEmpty(text) ? 0 : Ft().Width + 4;
        return new Size(16 + tw, 22);
    }

    public override void Render(DrawingContext g)
    {
        double H = Bounds.Height, bx = 1, bw = 12, bh = 9, by = H / 2 - 2;
        var br = new SolidColorBrush(color);
        var shadow = new SolidColorBrush(Colors.Black, 0.55);
        var pen = new Pen(br, 2);
        // Легка тінь, щоб замок було видно і на світлому кадрі.
        g.DrawRectangle(shadow, null, new Rect(bx + 1, by + 1, bw, bh), 1.5, 1.5);
        var arc = new StreamGeometry();
        using (var c = arc.Open())
        {
            c.BeginFigure(new Point(bx + 2.5, by), false);
            c.LineTo(new Point(bx + 2.5, by - 2.5));
            c.ArcTo(new Point(bx + bw - 2.5, by - 2.5), new Size((bw - 5) / 2, (bw - 5) / 2), 0, false, SweepDirection.Clockwise);
            c.LineTo(new Point(bx + bw - 2.5, by));
            c.EndFigure(false);
        }
        g.DrawGeometry(null, pen, arc);
        g.DrawRectangle(br, null, new Rect(bx, by, bw, bh), 1.5, 1.5);
        if (!string.IsNullOrEmpty(text))
        {
            var ft = Ft();
            var sh = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 13, shadow);
            g.DrawText(sh, new Point(bx + bw + 5, (H - ft.Height) / 2 + 1));
            g.DrawText(ft, new Point(bx + bw + 4, (H - ft.Height) / 2));
        }
    }
}
