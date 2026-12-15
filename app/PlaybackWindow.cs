// Вікно записів з карти пам'яті: дата, шкала часу з подіями, список подій і відтворення.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

// Кольори й значки подій з карти.
static class SdIcons
{
    public static Color ColorOf(int kind) { return kind < 3 ? CameraTile.MarkColors[kind] : Color.FromRgb(150, 150, 150); }

    // Значок типу події в квадраті r: людина, авто, лапа тварини, крапка — інше.
    public static void Draw(DrawingContext g, int kind, Rect r, Color c)
    {
        double s = Math.Min(r.Width, r.Height), x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
        var b = new SolidColorBrush(c);
        if (kind == 0)
        {
            g.DrawEllipse(b, null, new Point(x + s * 0.5, y + s * 0.2), s * 0.16, s * 0.16);
            g.DrawRectangle(b, null, new Rect(x + s * 0.2, y + s * 0.42, s * 0.6, s * 0.58), s * 0.22, s * 0.22);
        }
        else if (kind == 1)
        {
            g.DrawGeometry(b, null, IconButton.Poly(new[] { new Point(x + s * 0.22, y + s * 0.48), new Point(x + s * 0.32, y + s * 0.22), new Point(x + s * 0.68, y + s * 0.22), new Point(x + s * 0.78, y + s * 0.48) }, true));
            g.DrawRectangle(b, null, new Rect(x + s * 0.04, y + s * 0.44, s * 0.92, s * 0.3), s * 0.08, s * 0.08);
            g.DrawEllipse(b, null, new Point(x + s * 0.26, y + s * 0.74), s * 0.12, s * 0.12);
            g.DrawEllipse(b, null, new Point(x + s * 0.74, y + s * 0.74), s * 0.12, s * 0.12);
        }
        else if (kind == 2)
        {
            g.DrawEllipse(b, null, new Point(x + s * 0.5, y + s * 0.69), s * 0.22, s * 0.19);
            g.DrawEllipse(b, null, new Point(x + s * 0.16, y + s * 0.46), s * 0.1, s * 0.12);
            g.DrawEllipse(b, null, new Point(x + s * 0.84, y + s * 0.46), s * 0.1, s * 0.12);
            g.DrawEllipse(b, null, new Point(x + s * 0.35, y + s * 0.23), s * 0.1, s * 0.13);
            g.DrawEllipse(b, null, new Point(x + s * 0.65, y + s * 0.23), s * 0.1, s * 0.13);
        }
        else g.DrawEllipse(b, null, new Point(x + s * 0.5, y + s * 0.5), s * 0.2, s * 0.2);
    }
}

// Значки всіх об'єктів події (людина й авто — два значки).
class KindIcons : Control
{
    readonly List<int> kinds;
    public KindIcons(SdEvent ev) { kinds = ev.Kinds.Count > 0 ? ev.Kinds : new List<int> { ev.Kind }; Height = 16; Width = kinds.Count * 22; ToolTip.SetTip(this, ev.Name); }
    public override void Render(DrawingContext g)
    {
        double x = 0;
        foreach (int k in kinds) { SdIcons.Draw(g, k, new Rect(x, 0, 16, 16), k < 3 ? SdIcons.ColorOf(k) : Colors.Gainsboro); x += 22; }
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
    double dragX = -1, dragStart; bool dragged;
    static readonly Typeface Face = new Typeface(FontFamily.Default);

    public Timeline() { Cursor = new Cursor(StandardCursorType.Hand); ClipToBounds = true; }

    public void CenterOn(DateTime t) { viewStart = (t - Day).TotalSeconds - viewSpan / 2; Clamp(); InvalidateVisual(); }
    // Якщо t поза видимою частиною шкали — показати його.
    public void Follow(DateTime t) { double s = (t - Day).TotalSeconds; if (s < viewStart || s > viewStart + viewSpan) CenterOn(t); }

    void Clamp()
    {
        viewSpan = Math.Max(600, Math.Min(86400, viewSpan));
        viewStart = Math.Max(0, Math.Min(86400 - viewSpan, viewStart));
    }

    double W { get { return Math.Max(1, Bounds.Width); } }
    double X(double sec) { return (sec - viewStart) / viewSpan * W; }
    double Sec(double x) { return viewStart + x / W * viewSpan; }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double px = e.GetPosition(this).X, at = Sec(px), k = e.Delta.Y > 0 ? 0.7 : 1 / 0.7;
        viewSpan = Math.Max(600, Math.Min(86400, viewSpan * k));
        viewStart = at - px / W * viewSpan;
        Clamp(); InvalidateVisual(); e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        dragX = e.GetPosition(this).X; dragStart = viewStart; dragged = false;
        e.Pointer.Capture(this);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragX < 0) return;
        double x = e.GetPosition(this).X;
        if (Math.Abs(x - dragX) > 4) dragged = true;
        if (dragged) { viewStart = dragStart - (x - dragX) / W * viewSpan; Clamp(); InvalidateVisual(); }
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (dragX >= 0 && !dragged && Seek != null) Seek(Day.AddSeconds(Math.Max(0, Math.Min(86399, Sec(e.GetPosition(this).X)))));
        dragX = -1;
        e.Pointer.Capture(null);
    }

    public override void Render(DrawingContext g)
    {
        double H = Bounds.Height, bandTop = 26, bandH = H - bandTop - 6;
        g.FillRectangle(new SolidColorBrush(Color.FromRgb(28, 28, 28)), new Rect(Bounds.Size));
        var seg = new SolidColorBrush(Color.FromRgb(48, 66, 92));
        foreach (var s in Segments)
        {
            double x1 = X((s[0] - Day).TotalSeconds), x2 = X((s[1] - Day).TotalSeconds);
            if (x2 < 0 || x1 > W) continue;
            g.FillRectangle(seg, new Rect(x1, bandTop, Math.Max(1, x2 - x1), bandH));
        }
        foreach (var ev in SdEvents)
        {
            double x1 = X((ev.Start - Day).TotalSeconds), x2 = X((ev.End - Day).TotalSeconds);
            if (x2 < -3 || x1 > W + 3) continue;
            g.FillRectangle(new SolidColorBrush(SdIcons.ColorOf(ev.Kind)), new Rect(x1, bandTop + 4, Math.Max(3, x2 - x1), Math.Max(1, bandH - 8)));
        }
        int[] steps = { 300, 600, 900, 1800, 3600, 7200, 10800 };
        int step = steps.FirstOrDefault(st => viewSpan / st <= 8);
        if (step == 0) step = 10800;
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(70, 70, 70)), 1);
        var txt = new SolidColorBrush(Color.FromRgb(170, 170, 170));
        for (double t = Math.Ceiling(viewStart / step) * step; t <= viewStart + viewSpan; t += step)
        {
            double x = X(t);
            g.DrawLine(pen, new Point(x, bandTop - 4), new Point(x, H));
            string label = t >= 86400 ? "24:00" : TimeSpan.FromSeconds(t).ToString(@"hh\:mm");
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11.5, txt);
            g.DrawText(ft, new Point(Math.Max(0, Math.Min(W - ft.Width, x - ft.Width / 2)), 4));
        }
        if (Playhead > DateTime.MinValue && Playhead.Date == Day)
        {
            double x = X((Playhead - Day).TotalSeconds);
            if (x >= 0 && x <= W) g.DrawLine(new Pen(Brushes.White, 2), new Point(x, bandTop - 6), new Point(x, H));
        }
    }
}

class PlaybackWindow : Window
{
    readonly Config cfg;
    readonly IntPtr vlc;
    readonly ComboBox camBox = new ComboBox { Width = 240 };
    readonly CalendarDatePicker datePick = new CalendarDatePicker { Width = 170 };
    readonly TextBlock status = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(150, 170, 200)), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 0, 0) };
    readonly TextBlock countLabel = new TextBlock { Text = "Виявлені події", FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(4, 4, 0, 6) };
    readonly TextBlock timeLabel = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly TextBlock hintText = new TextBlock { Text = "Оберіть подію або місце на шкалі", Foreground = new SolidColorBrush(Color.FromRgb(110, 110, 110)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    readonly VideoSurface video = new VideoSurface();
    readonly Timeline timeline = new Timeline { Height = 72 };
    readonly ListBox list = new ListBox { Background = new SolidColorBrush(Color.FromRgb(26, 26, 26)) };
    readonly Button playButton = new Button { Content = "⏸", Width = 44 };
    readonly Button saveButton = new Button { Content = "Зберегти на ПК…", Margin = new Thickness(14, 0, 0, 0) };
    readonly ComboBox speedBox = new ComboBox { Width = 76, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button fsButton = new Button { Content = "⛶", Width = 40, Margin = new Thickness(6, 0, 0, 0) };
    readonly Button muteButton = new Button { Width = 40, Margin = new Thickness(6, 0, 0, 0) };
    // Звук: вимикаємо доріжкою плеєра (libvlc_audio_set_mute у Windows глушить усю програму). Вибір діє до кінця сеансу.
    static bool muted;
    int audioTrack = -1;
    // Швидкість: 2× віддає сама камера (scale 2/1), повільніше — VLC сповільнює відтворення.
    static readonly double[] Speeds = { 0.25, 0.5, 1, 2 };
    double speed = 1, posFactor = 1; // posFactor: секунд запису на секунду часу плеєра
    Control topBar, rightBar; DockPanel centerBox; WindowState normalState;
    bool vPressed, vDragged; Point vDragStart; double vDragCx, vDragCy;
    SdDownload download;
    readonly DispatcherTimer tick;
    readonly List<Camera> cams = new List<Camera>();
    List<SdEvent> events = new List<SdEvent>();
    // Клієнти живуть увесь сеанс програми: кожен вхід камера рахує як спробу, тож не входимо зайвий раз.
    static readonly Dictionary<string, TapoClient> clients = new Dictionary<string, TapoClient>();

    TapoClient client;
    Camera cam;
    int loadToken;
    IntPtr media, player;
    TapoStream stream;
    LocalRelay relay;
    DateTime playStart;
    bool paused, loadingList;
    readonly object playLock = new object();
    int playToken;
    int lastState = -1;

    public PlaybackWindow(Config cfg, IntPtr vlc, Camera start)
    {
        this.cfg = cfg; this.vlc = vlc;
        Title = "Записи з карти пам'яті"; Width = 1240; Height = 780; MinWidth = 820; MinHeight = 520;
        Background = new SolidColorBrush(Color.FromRgb(18, 18, 18));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var c in cfg.Cameras) if (c.Enabled && c.Host.Trim().Length > 0 && c.Protocol != "url") cams.Add(c);
        camBox.ItemsSource = cams.Select(c => c.ToString()).ToList();
        datePick.SelectedDate = DateTime.Today;
        datePick.DisplayDateEnd = DateTime.Today;
        var prev = SmallBtn("◀", "Попередній день"); var next = SmallBtn("▶", "Наступний день");
        var pwd = Link("Пароль акаунта Tapo", null);

        var top = new DockPanel { Margin = new Thickness(8, 8, 8, 8) }; topBar = top;
        var topLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var c in new Control[] { camBox, prev, datePick, next, pwd }) topLeft.Children.Add(c);
        pwd.Margin = new Thickness(14, 0, 0, 0);
        DockPanel.SetDock(topLeft, Dock.Left); top.Children.Add(topLeft); top.Children.Add(status);

        var right = new DockPanel { Width = 330, Margin = new Thickness(8, 0, 8, 8) }; rightBar = right;
        DockPanel.SetDock(countLabel, Dock.Top); right.Children.Add(countLabel); right.Children.Add(list);

        var videoBox = new Panel { Background = Brushes.Black };
        // Кадр перемотки: лишається на екрані, поки камера віддає наступний.
        trickImage = new Image { Stretch = Stretch.Uniform, IsVisible = false, IsHitTestVisible = false };
        videoBox.Children.Add(video); videoBox.Children.Add(trickImage); videoBox.Children.Add(hintText);
        videoBox.PointerWheelChanged += (s, e) =>
        {
            if (video.ZoomAt(e.GetPosition(video), e.Delta.Y)) e.Handled = true;
            videoBox.Cursor = video.Zoom >= 1 ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
        };
        // Перетягування — зсув наближеного кадру; подвійний клік — повний екран.
        videoBox.PointerPressed += (s, e) =>
        {
            var pt = e.GetCurrentPoint(videoBox);
            if (!pt.Properties.IsLeftButtonPressed) return;
            if (e.ClickCount >= 2) { vPressed = false; ToggleFullscreen(); return; }
            vPressed = true; vDragged = false; vDragStart = pt.Position; vDragCx = video.Cx; vDragCy = video.Cy;
            e.Pointer.Capture(videoBox);
        };
        videoBox.PointerMoved += (s, e) =>
        {
            if (!vPressed || video.Zoom < 1) return;
            var p = e.GetPosition(videoBox);
            double dx = p.X - vDragStart.X, dy = p.Y - vDragStart.Y;
            if (!vDragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
            vDragged = true;
            video.Pan(vDragCx, vDragCy, dx, dy);
        };
        videoBox.PointerReleased += (s, e) => { vPressed = false; e.Pointer.Capture(null); };
        speedBox.ItemsSource = Speeds.Select(SpeedText).ToList();
        speedBox.SelectedIndex = Array.IndexOf(Speeds, 1.0);
        ToolTip.SetTip(speedBox, "Швидкість відтворення ([ і ] — повільніше / швидше)");
        muteButton.Content = muted ? "🔇" : "🔊";
        ToolTip.SetTip(muteButton, "Звук увімкнути / вимкнути (M)");
        ToolTip.SetTip(fsButton, "Повний екран (F11 або подвійний клік по відео; Esc — вийти)");
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        ToolTip.SetTip(playButton, "Пауза / продовжити (пробіл)");
        ToolTip.SetTip(saveButton, "Зберегти вибрану подію або проміжок часу у файл MP4 на комп'ютері");
        var backButton = new Button { Content = "⏪", Width = 40, Margin = new Thickness(0, 0, 6, 0) };
        var fwdButton = new Button { Content = "⏩", Width = 40, Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(backButton, "Перемотка назад: ще раз — швидше (4×, 8×, 16×, 32×), ▶ або пробіл — звичайне відтворення (Ctrl+←).\nСтрілка ← — назад на 10 с, Shift+← — на хвилину");
        ToolTip.SetTip(fwdButton, "Перемотка вперед: ще раз — швидше (4×, 8×, 16×, 32×), ▶ або пробіл — звичайне відтворення (Ctrl+→).\nСтрілка → — вперед на 10 с, Shift+→ — на хвилину");
        backButton.Click += (s, e) => Trick(-1);
        fwdButton.Click += (s, e) => Trick(1);
        controls.Children.Add(backButton); controls.Children.Add(playButton); controls.Children.Add(fwdButton); controls.Children.Add(muteButton); controls.Children.Add(speedBox); controls.Children.Add(fsButton); controls.Children.Add(timeLabel); controls.Children.Add(saveButton);
        controls.Children.Add(new TextBlock { Text = "Шкала: клік — відтворити звідси, колесо — масштаб. Відео: колесо — наближення, подвійний клік — повний екран", TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(120, 120, 120)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) });
        var bottom = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
        bottom.Children.Add(controls); bottom.Children.Add(timeline);
        var center = new DockPanel { Margin = new Thickness(8, 0, 0, 8) }; centerBox = center;
        DockPanel.SetDock(bottom, Dock.Bottom); center.Children.Add(bottom); center.Children.Add(videoBox);

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        DockPanel.SetDock(right, Dock.Right); dock.Children.Add(right);
        dock.Children.Add(center);
        Content = dock;

        camBox.SelectionChanged += (s, e) => { int i = camBox.SelectedIndex; cam = i >= 0 ? cams[i] : null; StopPlayback(); LoadDay(); };
        datePick.SelectedDateChanged += (s, e) => { StopPlayback(); LoadDay(); };
        prev.Click += (s, e) => datePick.SelectedDate = Day.AddDays(-1);
        next.Click += (s, e) => { if (Day < DateTime.Today) datePick.SelectedDate = Day.AddDays(1); };
        pwd.Click += async (s, e) => { if (await AskPassword()) { lock (clients) clients.Clear(); LoadDay(); } };
        timeline.Seek += t => PlayFrom(t);
        list.SelectionChanged += (s, e) =>
        {
            if (loadingList) return;
            int i = list.SelectedIndex;
            if (i < 0 || i >= events.Count) return;
            var ev = events[i];
            timeline.CenterOn(ev.Start);
            PlayFrom(ev.Start.AddSeconds(-2));
        };
        playButton.Click += (s, e) => TogglePause();
        speedBox.SelectionChanged += (s, e) => { if (speedBox.SelectedIndex >= 0) SetSpeed(Speeds[speedBox.SelectedIndex]); };
        fsButton.Click += (s, e) => ToggleFullscreen();
        muteButton.Click += (s, e) => ToggleMute();
        saveButton.Click += (s, e) => SaveClicked(null);
        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Space && !(e.Source is ComboBox) && !(e.Source is TextBox)) { TogglePause(); e.Handled = true; }
            else if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; }
            else if (e.Key == Key.M && !(e.Source is TextBox) && !(e.Source is ComboBox)) { ToggleMute(); e.Handled = true; }
            else if ((e.Key == Key.OemOpenBrackets || e.Key == Key.OemCloseBrackets) && !(e.Source is TextBox))
            {
                int i = speedBox.SelectedIndex + (e.Key == Key.OemCloseBrackets ? 1 : -1);
                if (i >= 0 && i < Speeds.Length) speedBox.SelectedIndex = i;
                e.Handled = true;
            }
            else if ((e.Key == Key.Left || e.Key == Key.Right) && !(e.Source is TextBox) && !(e.Source is ComboBox) && !(e.Source is DatePicker))
            {
                if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) Trick(e.Key == Key.Left ? -1 : 1);
                else { int sec = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 60 : 10; Jump(e.Key == Key.Left ? -sec : sec); }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { if (WindowState == WindowState.FullScreen) ToggleFullscreen(); else Close(); }
        };
        tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        tick.Tick += (s, e) => UpdatePosition();
        Closing += (s, e) => { if (download != null && !download.Done) download.Cancel(); tick.Stop(); StopPlayback(); };

        Opened += async (s, e) =>
        {
            tick.Start();
            if (cfg.CloudPassword.Length == 0 && !await AskPassword()) { Close(); return; }
            int i = start != null ? cams.IndexOf(start) : -1;
            if (cams.Count > 0) camBox.SelectedIndex = Math.Max(0, i); // запускає LoadDay
            else SetStatus("немає увімкнених камер");
        };
    }

    DateTime Day { get { return (datePick.SelectedDate ?? DateTime.Today).Date; } }

    static Button SmallBtn(string text, string tip)
    {
        var b = new Button { Content = text, Width = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(b, tip);
        return b;
    }

    static Button Link(string text, string tip)
    {
        var b = new Button { Content = text, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(Color.FromRgb(120, 160, 230)), Cursor = new Cursor(StandardCursorType.Hand), Padding = new Thickness(2) };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    void SetStatus(string s) { status.Text = s; ToolTip.SetTip(status, string.IsNullOrEmpty(s) ? null : s); }

    static string Friendly(Exception ex)
    {
        var te = ex as TapoException;
        if (te != null && te.Code == -71103) return "камера зайнята: записи з неї вже переглядають (можливо, у застосунку Tapo); закрийте перегляд і спробуйте ще раз";
        if (te != null) return ex.Message;
        if (ex is System.Net.Sockets.SocketException || ex is System.IO.IOException || ex is TimeoutException) return "камера недоступна або не відповідає";
        if (ex is System.Security.Authentication.AuthenticationException) return "не вдалося встановити захищене з'єднання з камерою";
        return ex.Message;
    }

    static string Where { get { return OperatingSystem.IsMacOS() ? "у Зв'язці ключів macOS" : OperatingSystem.IsLinux() ? "у файлі, доступному лише вашому користувачу" : "для вашого користувача Windows"; } }

    async System.Threading.Tasks.Task<bool> AskPassword()
    {
        var f = new PasswordWindow("Пароль акаунта Tapo",
            "Камери Tapo віддають записи з карти пам'яті лише з паролем вашого акаунта Tapo (TP-Link ID) — того, з яким ви входите в застосунок на телефоні. Пароль камери тут не підходить.\n\nПрограма збереже пароль зашифрованим (ключ — " + Where + ") і звертатиметься лише до ваших камер у локальній мережі.", false);
        if (!await f.ShowDialog<bool>(this)) return false;
        // Колишній пароль іде в попередні: камера, що ще не отримала новий, пустить зі старим.
        cfg.SetCloudPassword(f.Password, null);
        try { cfg.Save(); } catch (Exception ex) { await MessageWindow.Show(this, "Не вдалося зберегти пароль: " + ex.Message); }
        return true;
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
        var day = Day;
        var c = cam;
        int token = ++loadToken;
        client = ClientFor(c);
        var cl = client;
        timeline.Day = day; timeline.Segments = new List<DateTime[]>(); timeline.SdEvents = new List<SdEvent>(); timeline.InvalidateVisual();
        FillList(new List<SdEvent>()); countLabel.Text = "Виявлені події";
        SetStatus("завантаження…");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            List<DateTime[]> segs = null; List<SdEvent> evs = null; string error = null; int code = 0;
            try
            {
                cl.SyncTime();
                List<long[]> rawSegs;
                try { rawSegs = cl.Segments(day); }
                catch (TapoException ex) { if (ex.Code != -71103) throw; Thread.Sleep(3000); rawSegs = cl.Segments(day); }
                segs = rawSegs.Select(s => new[] { cl.CamToLocal(s[0]), cl.CamToLocal(s[1]) }).ToList();
                var raw = cl.Detections(cl.LocalToCam(day), cl.LocalToCam(day.AddDays(1)) - 1);
                evs = raw.Select(d => SdEvent.FromTapo(cl, d)).Where(e => e != null).OrderByDescending(e => e.Start).ToList();
                if (raw.Count > 0) cl.Log("приклад події: " + TapoClient.ToJson(raw[0]));
                cl.Log("день " + day.ToString("yyyy-MM-dd") + ": відрізків " + segs.Count + ", подій " + evs.Count);
            }
            catch (Exception ex) { error = Friendly(ex); code = ex is TapoException ? ((TapoException)ex).Code : 0; cl.Log("помилка: " + ex.Message); }
            Dispatcher.UIThread.Post(async () =>
            {
                if (token != loadToken) return;
                if (code == TapoClient.RiskyCode)
                {
                    SetStatus("вхід не виконано: " + error);
                    string answer = await MessageWindow.Show(this, c.Name + " (" + c.Host + ") вже не прийняла пароль акаунта Tapo, і " + error + ".\n\n" +
                        "Після останньої спроби камера заблокує вхід на 30 хвилин. Спершу відкрийте цю камеру в застосунку Tapo " +
                        "(телефон у тій самій мережі Wi-Fi), щоб вона отримала новий пароль.\n\nСпробувати увійти зараз?", "Ні", "Так, спробувати");
                    if (answer == "Так, спробувати") { TapoClient.AllowAttempt(c.Host); LoadDay(); }
                    return;
                }
                if (error != null) { SetStatus(error); return; }
                timeline.Segments = segs; timeline.SdEvents = evs;
                if (evs.Count > 0) timeline.CenterOn(evs[0].Start);
                else if (segs.Count > 0) timeline.CenterOn(segs[segs.Count - 1][1]);
                timeline.InvalidateVisual();
                FillList(evs);
                SetStatus(segs.Count == 0 ? "за цей день записів на карті немає" : "");
            });
        });
    }

    void FillList(List<SdEvent> evs)
    {
        loadingList = true;
        events = evs;
        var rows = new List<Control>();
        foreach (var ev in evs)
        {
            var dur = ev.End - ev.Start;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("90,80,*") };
            var fg = new SolidColorBrush(ev.Kind < 3 ? SdIcons.ColorOf(ev.Kind) : Colors.Gainsboro);
            var t = new TextBlock { Text = ev.Start.ToString("HH:mm:ss"), Foreground = fg, VerticalAlignment = VerticalAlignment.Center };
            var icons = new KindIcons(ev) { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            var d = new TextBlock { Text = dur.TotalSeconds >= 1 ? dur.ToString(@"mm\:ss") : "", Foreground = fg, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(icons, 1); Grid.SetColumn(d, 2);
            g.Children.Add(t); g.Children.Add(icons); g.Children.Add(d);
            ToolTip.SetTip(g, ev.Name);
            // Контекстне меню події: відтворити або зберегти саме її (без перемикання відтворення).
            g.Background = Brushes.Transparent;
            var item = ev;
            var miPlay = new MenuItem { Header = "Відтворити" };
            var miSave = new MenuItem { Header = "Зберегти на ПК…", FontWeight = FontWeight.SemiBold };
            miPlay.Click += (s, e) => { timeline.CenterOn(item.Start); PlayFrom(item.Start.AddSeconds(-2)); };
            miSave.Click += (s, e) => SaveClicked(item);
            var menu = new ContextMenu { ItemsSource = new[] { miPlay, miSave } };
            menu.Opening += (s, e) => { bool busy = download != null && !download.Done; miPlay.IsEnabled = miSave.IsEnabled = !busy; };
            g.ContextMenu = menu;
            rows.Add(g);
        }
        list.ItemsSource = rows;
        list.SelectedIndex = -1;
        countLabel.Text = evs.Count > 0 ? "Виявлені події (" + evs.Count + ")" : "Виявлені події";
        loadingList = false;
    }

    // ---- Відтворення ----
    // Перемотка: кілька натискань поспіль складаються, а потік перезапускається один раз, коли натискання скінчились.
    DispatcherTimer jumpTimer;
    DateTime jumpTarget = DateTime.MinValue;
    void Jump(int seconds)
    {
        if (client == null || cam == null || timeline.Playhead == DateTime.MinValue) return;
        if (trick != 0) { var at = trickPos; StopTrick(false); timeline.Playhead = at; }
        if (jumpTimer == null)
        {
            jumpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            jumpTimer.Tick += (s, e) => { jumpTimer.Stop(); var target = jumpTarget; jumpTarget = DateTime.MinValue; if (target > DateTime.MinValue) PlayFrom(target); };
        }
        var from = jumpTarget > DateTime.MinValue ? jumpTarget : timeline.Playhead;
        var day = from.Date;
        var t = from.AddSeconds(seconds);
        if (t < day) t = day;
        if (t > day.AddSeconds(86399)) t = day.AddSeconds(86399);
        if (t > DateTime.Now.AddSeconds(-5)) t = DateTime.Now.AddSeconds(-5);
        jumpTarget = t;
        timeline.Playhead = t; timeline.InvalidateVisual();
        timeLabel.Text = t.ToString("HH:mm:ss");
        jumpTimer.Stop(); jumpTimer.Start();
    }

    // ---- Перемотка як у відеоплеєрі ----
    // Кроки (див. TrickFrame): кадр з потрібного місця, показ, далі наступне місце. Крок = швидкість × час, що минув,
    // тож 8× назад — це 8 секунд запису за секунду, як у звичайному плеєрі, лише кадри змінюються рідше.
    static readonly int[] TrickRates = { 4, 8, 16, 32 };
    int trick; // 0 — звичайне відтворення; <0 — назад, >0 — вперед; модуль — швидкість
    int trickGen;
    DateTime trickPos, trickWall;
    bool stepBusy, trickFirst;
    Image trickImage;
    DispatcherTimer trickTimer;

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
            jumpTarget = DateTime.MinValue; if (jumpTimer != null) jumpTimer.Stop();
            lock (playLock) playToken++;
            StopPlayback(false); // камера віддає записи одним потоком
            video.Zoom = 0; video.Cx = video.Cy = 0.5;
            trickImage.IsVisible = true;
            trickGen++; trickFirst = true; trickWall = DateTime.Now;
            if (trickTimer == null) { trickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; trickTimer.Tick += (s, e) => TrickTick(); }
            trickTimer.Start();
        }
        trick = dir * next;
        playButton.Content = "▶";
        TrickLabel();
    }

    void TrickLabel() { timeLabel.Text = (trick < 0 ? "⏪ " : "⏩ ") + Math.Abs(trick) + "×  " + trickPos.ToString("HH:mm:ss"); }

    void StopTrick(bool play)
    {
        if (trick == 0) return;
        trick = 0; trickGen++; trickTimer.Stop();
        timeLabel.Text = trickPos.ToString("HH:mm:ss");
        if (play) Start(trickPos); else HideTrick();
    }

    void HideTrick() { trickImage.IsVisible = false; trickImage.Source = null; }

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
        timeline.Playhead = trickPos; timeline.Follow(trickPos); timeline.InvalidateVisual();
        TrickLabel();
        stepBusy = true;
        int gen = trickGen; var cl = client; var at = trickPos;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            TrickImage frame = TrickFrame.Grab(cl, at, () => gen != trickGen);
            Dispatcher.UIThread.Post(() =>
            {
                stepBusy = false;
                if (gen != trickGen || frame == null) return;
                var wb = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                using (var fb = wb.Lock())
                    for (int y = 0; y < frame.Height; y++)
                        Marshal.Copy(frame.Bgra, y * frame.Width * 4, fb.Address + y * fb.RowBytes, frame.Width * 4);
                trickImage.Source = wb;
                hintText.IsVisible = false;
            });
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
        paused = false; playButton.Content = "⏸";
        playStart = t; timeline.Playhead = t; timeline.InvalidateVisual();
        video.Zoom = 0; video.Cx = video.Cy = 0.5; audioTrack = -1;
        double sp = speed; posFactor = sp >= 2 ? 2 : 1;
        timeLabel.Text = t.ToString("HH:mm:ss");
        SetStatus("підключення до відео…");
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
            lock (playLock)
            {
                if (token != playToken) { if (st != null) st.Close(); return; }
                if (st != null) { StartPlayer(st); if (sp < 1) LibVlc.libvlc_media_player_set_rate(player, (float)sp); }
            }
            Dispatcher.UIThread.Post(() => { if (token == playToken) { SetStatus(error ?? ""); if (error != null) HideTrick(); hintText.IsVisible = player == IntPtr.Zero && !trickImage.IsVisible; } });
        });
    }

    void StartPlayer(TapoStream st)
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
        video.Clear();
        video.Attach(player);
        LibVlc.libvlc_media_player_play(player);
    }

    void StopPlayback()
    {
        lock (playLock) playToken++;
        if (trick != 0) { trick = 0; trickGen++; trickTimer.Stop(); }
        HideTrick();
        StopPlayback(true);
    }

    void StopPlayback(bool clear)
    {
        IntPtr m, p; TapoStream st; LocalRelay r;
        lock (playLock) { m = media; p = player; st = stream; r = relay; media = player = IntPtr.Zero; stream = null; relay = null; }
        if (st != null) st.Close(); // Read повертає 0 — VLC закінчує
        if (r != null) r.Dispose();
        if (p != IntPtr.Zero || m != IntPtr.Zero)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (p != IntPtr.Zero) { LibVlc.libvlc_media_player_stop(p); LibVlc.libvlc_media_player_release(p); }
                if (m != IntPtr.Zero) LibVlc.libvlc_media_release(m);
            });
        }
        if (clear) { video.Clear(); hintText.IsVisible = true; }
    }

    void ToggleMute()
    {
        muted = !muted;
        muteButton.Content = muted ? "🔇" : "🔊";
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
        LibVlc.libvlc_media_player_set_rate(player, (float)s);
    }

    // Повний екран: лише відео й панель керування; Esc, F11 або подвійний клік — назад.
    void ToggleFullscreen()
    {
        bool on = WindowState != WindowState.FullScreen;
        if (on) { normalState = WindowState; WindowState = WindowState.FullScreen; }
        else WindowState = normalState == WindowState.FullScreen ? WindowState.Normal : normalState;
        topBar.IsVisible = rightBar.IsVisible = !on;
        centerBox.Margin = on ? new Thickness(0) : new Thickness(8, 0, 0, 8);
    }

    void TogglePause()
    {
        if (trick != 0) { StopTrick(true); return; }
        if (player == IntPtr.Zero) return;
        paused = !paused;
        LibVlc.libvlc_media_player_set_pause(player, paused ? 1 : 0);
        playButton.Content = paused ? "▶" : "⏸";
    }

    // ---- Збереження на ПК ----
    // ev: подія з контекстного меню; null — вибрана в списку (або місце на шкалі).
    async void SaveClicked(SdEvent ev)
    {
        if (download != null && !download.Done) { if (ev == null) { download.Cancel(); saveButton.IsEnabled = false; } return; }
        if (client == null || cam == null) return;
        DateTime from, to;
        int i = list.SelectedIndex;
        if (ev == null) ev = i >= 0 && i < events.Count ? events[i] : null;
        if (ev != null) { from = ev.Start.AddSeconds(-3); to = (ev.End > ev.Start ? ev.End : ev.Start.AddSeconds(20)).AddSeconds(3); }
        else
        {
            from = timeline.Playhead > DateTime.MinValue && timeline.Playhead.Date == timeline.Day ? timeline.Playhead : timeline.Day.AddHours(DateTime.Now.Hour);
            to = from.AddMinutes(1);
        }
        var f = new SaveRangeWindow(timeline.Day, from, to);
        if (!await f.ShowDialog<bool>(this)) return;
        from = f.From; to = f.To;
        StopPlayback();
        var c = cam; var cl = client;
        string file = SdDownload.NewPath(c, from);
        saveButton.IsEnabled = false;
        SetStatus("підготовка збереження…");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            SdDownload d = null; string error = null;
            try { string uid = cl.UserId; d = new SdDownload(vlc, c.Host, cl.StreamPassword, uid, cl.LocalToCam(from), cl.LocalToCam(to), file); }
            catch (Exception ex) { error = Friendly(ex); }
            Dispatcher.UIThread.Post(() =>
            {
                saveButton.IsEnabled = true;
                if (d == null) { SetStatus("не вдалося зберегти: " + error); return; }
                download = d;
                d.Finished += x => Dispatcher.UIThread.Post(() => DownloadDone(x));
                d.Start();
                saveButton.Content = "Скасувати збереження";
            });
        });
    }

    async void DownloadDone(SdDownload d)
    {
        saveButton.Content = "Зберегти на ПК…"; saveButton.IsEnabled = true;
        if (!System.IO.File.Exists(d.File)) { SetStatus("не збережено: " + d.Error); return; }
        SetStatus((d.Error == "скасовано" ? "Збережено частину (" + Clock(d.Position) + "): " : "Збережено: ") + System.IO.Path.GetFileName(d.File));
        if (await MessageWindow.Show(this, "Збережено у файл:\n" + d.File, "Показати у папці", "Закрити") == "Показати у папці")
            Shell.Reveal(System.IO.Path.GetDirectoryName(d.File), d.File);
    }

    static string Clock(TimeSpan t) { return ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00"); }

    void UpdatePosition()
    {
        var dl = download;
        if (dl != null && !dl.Done) SetStatus("Збереження на ПК: " + Clock(dl.Position) + " з " + Clock(dl.Duration) + " (камера віддає записи в реальному часі)");
        IntPtr p = player;
        var st = stream;
        if (p == IntPtr.Zero) return;
        if (video.HasFrame) hintText.IsVisible = false;
        EnforceAudio(p);
        long ms = LibVlc.libvlc_media_player_get_time(p);
        // Звичайне відтворення після перемотки показало кадр — прибираємо застиглий кадр перемотки.
        if (trick == 0 && trickImage.IsVisible && video.HasFrame) HideTrick();
        if (ms > 0 && jumpTarget == DateTime.MinValue && trick == 0)
        {
            var now = playStart.AddMilliseconds(ms * posFactor);
            timeLabel.Text = now.ToString("HH:mm:ss");
            timeline.Playhead = now; timeline.InvalidateVisual();
        }
        if (st != null && st.Error != null && string.IsNullOrEmpty(status.Text)) SetStatus(st.Error);
        int state = LibVlc.libvlc_media_player_get_state(p);
        if (state != lastState)
        {
            if (client != null) client.Log("плеєр: стан " + state + " на " + (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " с, отримано " + (st != null ? st.BytesReceived / 1024 : 0) + " КБ" + (st != null && st.Finished ? ", потік завершено" : "") + (st != null && st.Error != null ? ", " + st.Error : ""));
            lastState = state;
        }
        if (string.IsNullOrEmpty(status.Text) && ms <= 0 && state == LibVlc.Error) SetStatus("VLC не зміг відтворити відео з камери");
    }
}

// Проміжок для збереження на ПК: час початку й кінця в межах вибраного дня.
class SaveRangeWindow : Window
{
    readonly DateTime day;
    readonly TimePicker from = new TimePicker { UseSeconds = true, ClockIdentifier = "24HourClock" }, to = new TimePicker { UseSeconds = true, ClockIdentifier = "24HourClock" };
    readonly TextBlock info = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, MaxWidth = 380, FontSize = 12 };
    public DateTime From { get { return day + (from.SelectedTime ?? TimeSpan.Zero); } }
    public DateTime To { get { return day + (to.SelectedTime ?? TimeSpan.Zero); } }

    public SaveRangeWindow(DateTime day, DateTime start, DateTime end)
    {
        this.day = day.Date;
        Title = "Зберегти запис на ПК"; SizeToContent = SizeToContent.WidthAndHeight; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        from.SelectedTime = TimeSpan.FromSeconds(Math.Floor(start.TimeOfDay.TotalSeconds));
        to.SelectedTime = end.Date > start.Date ? new TimeSpan(23, 59, 59) : TimeSpan.FromSeconds(Math.Ceiling(end.TimeOfDay.TotalSeconds));
        var p = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        p.Children.Add(new TextBlock { Text = "Дата: " + day.ToString("d MMMM yyyy") });
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        var l1 = new TextBlock { Text = "Від", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
        var l2 = new TextBlock { Text = "До", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
        Grid.SetRow(l2, 1); Grid.SetColumn(from, 1); Grid.SetColumn(to, 1); Grid.SetRow(to, 1);
        from.Margin = to.Margin = new Thickness(0, 4, 0, 4);
        g.Children.Add(l1); g.Children.Add(from); g.Children.Add(l2); g.Children.Add(to);
        p.Children.Add(g); p.Children.Add(info);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var ok = new Button { Content = "Зберегти", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Скасувати", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        row.Children.Add(ok); row.Children.Add(cancel);
        p.Children.Add(row);
        Content = p;
        from.SelectedTimeChanged += (s, e) => UpdateInfo(); to.SelectedTimeChanged += (s, e) => UpdateInfo();
        ok.Click += (s, e) =>
        {
            var d = To - From;
            if (d.TotalSeconds >= 2 && d.TotalHours <= 2) Close(true);
            else UpdateInfo();
        };
        cancel.Click += (s, e) => Close(false);
        UpdateInfo();
    }

    void UpdateInfo()
    {
        var d = To - From;
        info.Text = d.TotalSeconds < 2 ? "Кінець має бути пізніше за початок." : d.TotalHours > 2 ? "За один раз можна зберегти до 2 годин." :
            "Тривалість " + ((int)d.TotalMinutes) + ":" + d.Seconds.ToString("00") + ". Камера віддає записи лише в реальному часі, тож збереження триватиме приблизно стільки ж. Файл MP4 — у папці «" + (OperatingSystem.IsMacOS() ? "Фільми" : "Відео") + "», підпапка CctvViewer.";
    }
}