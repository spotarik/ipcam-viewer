// Головне вікно: сітка камер, одна камера на весь екран, кнопки, запис, знімки, розпізнавання.
using System;
using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

// Сітка: усі клітинки однакові, між ними Gap пікселів лінії; порожні клітинки чорні.
class GridPanel : Panel
{
    public const double Gap = 2;
    public int Cols = 1;
    public bool NoPad;
    readonly EmptyCells painter;

    public GridPanel()
    {
        Background = new SolidColorBrush(Color.FromRgb(40, 40, 40));
        painter = new EmptyCells(this);
        Children.Add(painter);
    }

    public int Count { get { return Children.Count - 1; } } // перший дочірній — фон порожніх клітинок
    public int Rows { get { return (Math.Max(Count, 1) + Cols - 1) / Cols; } }
    public void ClearTiles() { while (Children.Count > 1) Children.RemoveAt(1); }

    // Скільки стовпців дає найбільші кадри 16:9: широке вікно — поруч, вузьке й високе — одна під одною.
    public static int BestColumns(int n, double W, double H)
    {
        W = Math.Max(1, W); H = Math.Max(1, H);
        double best = -1; int bestCols = 1;
        for (int c = 1; c <= n; c++)
        {
            int r = (int)Math.Ceiling(n / (double)c);
            double w = W / c, h = H / r;
            double vw = Math.Min(w, h * 16 / 9), vh = vw * 9 / 16;
            double area = vw * vh * n;
            if (area > best * 1.02) { best = area; bestCols = c; }
        }
        return bestCols;
    }

    public Rect Cell(int c, int r, Size size)
    {
        double pad = NoPad ? 0 : 1;
        var area = new Rect(pad, pad, Math.Max(1, size.Width - 2 * pad), Math.Max(1, size.Height - 2 * pad));
        int rows = Rows;
        double x0 = Edge(area.X, area.Width, Cols, c), x1 = Edge(area.X, area.Width, Cols, c + 1) - Gap;
        double y0 = Edge(area.Y, area.Height, rows, r), y1 = Edge(area.Y, area.Height, rows, r + 1) - Gap;
        return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    static double Edge(double start, double length, int count, int i) { return start + Math.Round(i * (length + Gap) / count); }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(availableSize);
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int n = Count;
        if (n > 0) Cols = BestColumns(n, finalSize.Width, finalSize.Height);
        Cols = Math.Max(1, Math.Min(Cols, Math.Max(n, 1)));
        painter.Arrange(new Rect(finalSize));
        for (int k = 0; k < n; k++) Children[k + 1].Arrange(Cell(k % Cols, k / Cols, finalSize));
        painter.InvalidateVisual();
        return finalSize;
    }

    // Порожні клітинки (наприклад, 3 камери в сітці 2×2) — чорні, як вимкнений екран, а не сірі.
    class EmptyCells : Control
    {
        readonly GridPanel g;
        public EmptyCells(GridPanel g) { this.g = g; IsHitTestVisible = false; }
        public override void Render(DrawingContext dc)
        {
            int cells = g.Cols * g.Rows;
            for (int k = g.Count; k < cells; k++) dc.FillRectangle(Brushes.Black, g.Cell(k % g.Cols, k / g.Cols, Bounds.Size));
        }
    }
}
// Коротке повідомлення внизу ліворуч; клік відкриває папку зі збереженим файлом.
class Toast : Border
{
    readonly TextBlock text = new TextBlock { Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 };
    readonly Ellipse dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(60, 200, 90)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    public string File;
    public DateTime Until;

    public Toast()
    {
        Background = new SolidColorBrush(Color.FromRgb(24, 24, 24), 0.9);
        CornerRadius = new CornerRadius(8); Padding = new Thickness(12, 7);
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(10, 0, 0, 54); IsVisible = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot); row.Children.Add(text);
        Child = row;
    }

    public void Set(string t, string file, int seconds)
    {
        File = file; text.Text = t; dot.IsVisible = file != null;
        Cursor = file != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        Until = DateTime.Now.AddSeconds(seconds);
        IsVisible = true;
    }
}

class MainWindow : Window
{
    const double GridMaxZoom = 6, SingleMaxZoom = 12;
    readonly Config cfg;
    readonly IntPtr vlc;
    readonly Panel root = new Panel { Background = Brushes.Black };
    readonly GridPanel grid = new GridPanel();
    CameraTile active; // камера сітки, з якої зараз звук (обведена зеленим)
    readonly List<CameraTile> tiles = new List<CameraTile>();
    readonly IconButton fsButton, muteButton, ptzButton, setButton, snapButton;
    readonly StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 10) };
    readonly Joystick joystick = new Joystick { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 60) };
    readonly Toast toast = new Toast();
    CameraTile single;
    Ptz ptz;
    bool muted;
    readonly Dictionary<string, Recorder> recorders = new Dictionary<string, Recorder>(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer timer, recTimer, detTimer;
    readonly Dictionary<Camera, EventWatcher> watchers = new Dictionary<Camera, EventWatcher>();
    readonly Dictionary<Camera, DateTime[]> seenUntil = new Dictionary<Camera, DateTime[]>();
    readonly Dictionary<string, DateTime> lastNotified = new Dictionary<string, DateTime>();
    bool fullscreen;
    WindowState normalState;
    PlaybackWindow playback;

    public MainWindow(Config cfg, IntPtr vlc)
    {
        SettingsWindow.CheckUpdates = w => CheckUpdates(true, w);
        this.cfg = cfg; this.vlc = vlc;
        Title = AppInfo.Title; Background = Brushes.Black;
        Width = 1280; Height = 760; MinWidth = 400; MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CctvViewer/Assets/app.ico"))); } catch { }

        fsButton = new IconButton(IconKind.Fullscreen, OperatingSystem.IsMacOS() ? "Повний екран (F, Esc — вийти)" : "Повний екран (F11, Esc — вийти)");
        fsButton.Click += (s, e) => ToggleFullscreen();
        snapButton = new IconButton(IconKind.Snapshot, "Зробити знімок (S)") { IsVisible = false };
        snapButton.Click += (s, e) => { if (single != null) TakeSnapshot(single); };
        muteButton = new IconButton(IconKind.Mute, "Звук увімкнути / вимкнути (M)") { IsVisible = false };
        muteButton.Click += (s, e) => ToggleMute();
        ptzButton = new IconButton(IconKind.Ptz, "Джойстик повороту камери (P)") { IsVisible = false };
        ptzButton.Click += (s, e) => ToggleJoystick();
        setButton = new IconButton(IconKind.Settings, "Налаштування камер");
        setButton.Click += (s, e) => OpenSettings();
        // Праворуч наліво: повний екран, звук, знімок, джойстик, налаштування.
        foreach (var b in new[] { setButton, ptzButton, snapButton, muteButton, fsButton }) buttons.Children.Add(b);
        toast.PointerReleased += (s, e) => { if (toast.File != null) Shell.Reveal(Path.GetDirectoryName(toast.File), toast.File); };

        root.Children.Add(grid);
        root.Children.Add(toast);
        root.Children.Add(joystick);
        root.Children.Add(buttons);
        Content = root;
        BuildGrid();

        root.LayoutUpdated += (s, e) => PlaceInsets();
        KeyDown += OnKey;

        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (s, e) =>
        {
            foreach (var t in tiles) { t.Watchdog(); t.UpdateAuth(); }
            if (single != null) { single.Watchdog(); single.UpdateAuth(); }
        };
        recTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        recTimer.Tick += (s, e) => RecordingTick();
        detTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        detTimer.Tick += (s, e) => UpdateMarks();

        Opened += (s, e) =>
        {
            foreach (var t in tiles) { t.Start(); t.UpdateAuth(); }
            timer.Start();
            StartWatchers(); detTimer.Start();
            if (cfg.Cameras.Count == 0) Dispatcher.UIThread.Post(OpenSettings);
            // Нові версії: перша перевірка за 30 с після запуску, далі раз на 12 годин.
            var upd = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            upd.Tick += (s2, e2) => { upd.Interval = TimeSpan.FromHours(12); CheckUpdates(false); };
            upd.Start();
        };
        Closing += (s, e) =>
        {
            timer.Stop(); recTimer.Stop(); detTimer.Stop();
            StopWatchers();
            foreach (var r in recorders.Values) r.StopNow(null); // дописати кінець файлів
            foreach (var t in tiles) t.Stop(); if (single != null) single.Stop();
            if (ptz != null) { ptz.Dispose(); Thread.Sleep(300); }
            if (playback != null) playback.Close();
        };
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        if (e.Key == Key.F11 || (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None)) ToggleFullscreen();
        else if (e.Key == Key.Escape) { if (fullscreen) ToggleFullscreen(); else ShowGrid(); }
        else if (e.Key == Key.M && (single != null || active != null)) ToggleMute();
        else if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.None && single != null) TakeSnapshot(single);
        else if (e.Key == Key.P && single != null && ptzButton.IsVisible) ToggleJoystick();
        else return;
        e.Handled = true;
    }

    // ---- Сітка ----
    void BuildGrid()
    {
        SetActive(null);
        grid.ClearTiles();
        tiles.Clear();
        foreach (var cam in cfg.Cameras)
        {
            var t = new CameraTile(vlc, cam, Config.Url(cam, true), GridMaxZoom, false);
            t.DoubleClicked += (s, e) => { var v = (CameraTile)s; if (v.Cam.Enabled) ShowSingle(v.Cam); };
            t.Clicked += (s, e) => { var v = (CameraTile)s; SetActive(v == active || !v.Cam.Enabled ? null : v); };
            t.ContextMenu = BuildMenu(t);
            tiles.Add(t); grid.Children.Add(t);
        }
    }

    // Один клік у сітці: звук з цієї камери й зелена рамка; повторний клік — вимкнути.
    void SetActive(CameraTile v)
    {
        if (active != null && active != v) active.SetActive(false, true);
        active = v;
        if (v != null) v.SetActive(true, muted);
        UpdateMuteButton();
    }

    void UpdateMuteButton()
    {
        if (muteButton == null) return;
        muteButton.SetOn(muted);
        muteButton.IsVisible = single != null || active != null;
    }

    IEnumerable<CameraTile> Views { get { return single != null ? new[] { single } : (IEnumerable<CameraTile>)tiles; } }

    // Підпис камери, над якою кнопки, зсуваємо ліворуч від них.
    void PlaceInsets()
    {
        var bp = buttons.TranslatePoint(new Point(0, 0), root);
        if (bp == null) return;
        var area = new Rect(bp.Value, buttons.Bounds.Size);
        foreach (var v in Views)
        {
            var p = v.TranslatePoint(new Point(0, 0), root);
            if (p == null) continue;
            var r = new Rect(p.Value, v.Bounds.Size);
            double inset = r.Intersects(area) ? Math.Max(0, r.Right - area.Left - 8 + 6) : 0;
            if (Math.Abs(v.TitleRightInset - inset) > 0.5) { v.TitleRightInset = inset; v.PlaceTags(); }
        }
    }

    // ---- Меню по правому кліку ----
    static MenuItem Item(string text, Action a)
    {
        var m = new MenuItem { Header = text };
        m.Click += (s, e) => Dispatcher.UIThread.Post(a);
        return m;
    }

    ContextMenu BuildMenu(CameraTile t)
    {
        var menu = new ContextMenu();
        var record = Item("", () => ToggleRecording(t.Cam));
        var snap = Item("Зробити знімок", () => TakeSnapshot(t));
        var photos = Item("Відкрити папку зі знімками", () => Shell.Reveal(Snapshots.Folder, null));
        var folder = Item("Відкрити папку із записами", () => Shell.Reveal(Recorder.Folder, null));
        var sd = Item("Записи з карти пам'яті камери…", () => OpenPlayback(t.Cam));
        var first = Item("На початок", () => MoveTile(t, -100));
        var left = Item("Перемістити раніше", () => MoveTile(t, -1));
        var right = Item("Перемістити пізніше", () => MoveTile(t, 1));
        var last = Item("В кінець", () => MoveTile(t, 100));
        var toggle = Item("", () => ToggleCamera(t));
        var settings = Item("Налаштування…", OpenSettings);
        foreach (var x in new Control[] { sd, new Separator(), record, snap, new Separator(), folder, photos, new Separator(), BuildDetectionMenu(t), new Separator(), left, right, first, last, new Separator(), toggle, new Separator(), settings })
            menu.Items.Add(x);
        menu.Opening += (s, e) =>
        {
            int i = tiles.IndexOf(t);
            left.IsEnabled = first.IsEnabled = i > 0 && single == null;
            right.IsEnabled = last.IsEnabled = i >= 0 && i < tiles.Count - 1 && single == null;
            toggle.Header = t.Cam.Enabled ? "Вимкнути камеру" : "Увімкнути камеру";
            toggle.IsEnabled = single == null && i >= 0;
            Recorder r;
            bool rec = recorders.TryGetValue(RecKey(t.Cam), out r);
            record.Header = rec ? "Зупинити запис (" + Clock(r.Total) + ")" : "Записати відео";
            record.IsEnabled = t.Cam.Enabled || rec;
        };
        return menu;
    }

    MenuItem BuildDetectionMenu(CameraTile t)
    {
        var root = new MenuItem { Header = "Розпізнавання" };
        var kinds = new MenuItem[3];
        string[] labels = { "Позначати людей", "Позначати авто", "Позначати тварин" };
        for (int i = 0; i < 3; i++)
        {
            var d = (Detection)i;
            kinds[i] = new MenuItem { Header = labels[i], ToggleType = MenuItemToggleType.CheckBox };
            kinds[i].Click += (s, e) => { cfg.SetShows(d, !cfg.Shows(d)); UpdateMarks(); Save(); };
            var sw = new Border { Width = 12, Height = 12, Background = new SolidColorBrush(CameraTile.MarkColors[i]), CornerRadius = new CornerRadius(2) };
            ToolTip.SetTip(sw, null);
            kinds[i].Icon = sw;
        }
        var notify = new MenuItem { Header = OperatingSystem.IsMacOS() ? "Сповіщення macOS" : "Сповіщення у вікні програми", ToggleType = MenuItemToggleType.CheckBox };
        notify.Click += (s, e) => { cfg.Notify = !cfg.Notify; Save(); };
        var state = new MenuItem { Header = "", IsEnabled = false };
        var log = Item("Відкрити журнал подій", () =>
        {
            if (File.Exists(EventWatcher.LogPath)) Shell.OpenFile(EventWatcher.LogPath);
            else ShowToast("Журнал подій ще порожній", null, 5);
        });
        foreach (var x in new Control[] { kinds[0], kinds[1], kinds[2], new Separator(), notify, new Separator(), state, log }) root.Items.Add(x);
        root.SubmenuOpened += (s, e) =>
        {
            for (int i = 0; i < 3; i++) kinds[i].IsChecked = cfg.Shows((Detection)i);
            notify.IsChecked = cfg.Notify;
            EventWatcher w;
            if (!t.Cam.Enabled) state.Header = "Камера вимкнена";
            else if (!watchers.TryGetValue(t.Cam, out w)) state.Header = "Для цієї камери не вказано ONVIF";
            else if (w.Working) state.Header = "Ця камера надсилає події";
            else if (w.Unsupported) state.Header = "Ця камера не надсилає подій (прошивка)";
            else state.Header = "Підключаюся до подій камери…";
        };
        return root;
    }

    void MoveTile(CameraTile t, int by)
    {
        int i = tiles.IndexOf(t), j = Math.Max(0, Math.Min(tiles.Count - 1, i + by));
        if (i < 0 || i == j) return;
        tiles.RemoveAt(i); tiles.Insert(j, t);
        grid.Children.Move(i + 1, j + 1);
        cfg.Cameras.Remove(t.Cam); cfg.Cameras.Insert(j, t.Cam);
        Save();
    }

    void ToggleCamera(CameraTile t)
    {
        t.Cam.Enabled = !t.Cam.Enabled;
        Recorder rec;
        if (!t.Cam.Enabled && recorders.TryGetValue(RecKey(t.Cam), out rec)) StopRecording(rec, null);
        if (!t.Cam.Enabled && active == t) SetActive(null);
        if (t.Cam.Enabled) t.Start(); else t.Disable();
        StopWatchers(); StartWatchers(); // вимкнена камера — жодних запитів до неї, і подій теж
        Save();
    }

    void Save()
    {
        try { cfg.Save(); }
        catch (Exception ex) { _ = MessageWindow.Show(this, "Не вдалося зберегти налаштування:\n" + ex.Message); }
    }

    // ---- Записи з карти пам'яті ----
    void OpenPlayback(Camera cam)
    {
        if (fullscreen) ToggleFullscreen();
        if (playback != null) { playback.Activate(); return; }
        playback = new PlaybackWindow(cfg, vlc, cam);
        playback.Closed += (s, e) => playback = null;
        playback.Show(this);
    }

    // ---- Запис відео ----
    static string RecKey(Camera c) { return c.Host + "|" + c.Main; }

    static string Clock(TimeSpan t)
    {
        return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
    }

    const long WarnFreeBytes = 5L << 30, StopFreeBytes = 1L << 30, MaxPartBytes = 4L << 30;
    DateTime lastDiskCheck = DateTime.MinValue;

    void ToggleRecording(Camera cam)
    {
        Recorder r;
        if (recorders.TryGetValue(RecKey(cam), out r)) { StopRecording(r, null); return; }
        long free = FreeSpace();
        if (free >= 0 && free < StopFreeBytes) { _ = MessageWindow.Show(this, "На диску з папкою записів лишилося " + Gb(free) + ". Звільніть місце, щоб почати запис."); return; }
        try { r = new Recorder(vlc, cam); }
        catch (Exception ex) { _ = MessageWindow.Show(this, "Не вдалося почати запис:\n" + ex.Message); return; }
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
        r.Stop(file => Dispatcher.UIThread.Post(() =>
        {
            if (file != null) ShowToast("Збережено: " + Path.GetFileName(file) + (r.Part > 1 ? " (і попередні частини)" : "") + (error != null ? " — " + error : "") + "  ·  відкрити папку", file, 10);
            else ShowToast("Запис не збережено: " + (error ?? "камера нічого не надіслала"), null, 10);
        }));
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
        DispatcherTimer.RunOnce(() =>
            old.Stop(file => { if (why != null && file != null) Dispatcher.UIThread.Post(() => ShowToast(why, null, 15)); }),
            TimeSpan.FromMilliseconds(why == null ? 3000 : 10));
    }

    static long FreeSpace()
    {
        try { Directory.CreateDirectory(Recorder.Folder); return new DriveInfo(Path.GetPathRoot(Recorder.Folder)).AvailableFreeSpace; } catch { return -1; }
    }

    static string Gb(long bytes) { return (bytes / (double)(1L << 30)).ToString("0.0") + " ГБ"; }

    void RecordingTick()
    {
        foreach (var r in new List<Recorder>(recorders.Values))
        {
            if (r.Check())
                NextPart(r, r.Cam.Name + ": " + r.Error + ". Записане збережено, запис продовжиться, щойно камера з'явиться.");
            else if (r.Elapsed >= Recorder.PartLength || r.Size >= MaxPartBytes)
                NextPart(r, null);
        }
        if (recorders.Count > 0 && (DateTime.Now - lastDiskCheck).TotalSeconds >= 10)
        {
            lastDiskCheck = DateTime.Now;
            long free = FreeSpace();
            if (free >= 0 && free < StopFreeBytes)
            {
                foreach (var r in new List<Recorder>(recorders.Values)) StopRecording(r, "мало місця на диску");
                _ = MessageWindow.Show(this, "Запис зупинено: на диску з папкою записів лишилося " + Gb(free) + ".\n" + Recorder.Folder);
            }
            else if (free >= 0 && free < WarnFreeBytes)
            {
                double rate = 0;
                foreach (var r in recorders.Values) rate += r.Size / Math.Max(1, r.Elapsed.TotalSeconds);
                string left = rate > 0 ? ", вистачить приблизно на " + Clock(TimeSpan.FromSeconds((free - StopFreeBytes) / rate)) + " запису" : "";
                ShowToast("Мало місця на диску: " + Gb(free) + left + ". Запис зупиниться, коли лишиться 1 ГБ.", null, 12);
            }
        }
        foreach (var v in Views)
        {
            Recorder r;
            v.SetRecording(recorders.TryGetValue(RecKey(v.Cam), out r) ? "Запис " + Clock(r.Total) : null);
        }
        if (toast.IsVisible && DateTime.Now > toast.Until) toast.IsVisible = false;
        if (recorders.Count == 0 && !toast.IsVisible) recTimer.Stop();
    }

    void ShowToast(string text, string file, int seconds)
    {
        toast.Set(text, file, seconds);
        recTimer.Start();
    }

    // Знімок: в режимі однієї камери — кадр з екрана; у сітці — коротко з основного потоку (повна якість).
    void TakeSnapshot(CameraTile v)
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
            Dispatcher.UIThread.Post(() =>
            {
                if (path != null) Sounds.Play(SoundKind.Snapshot);
                if (path != null) ShowToast("Знімок збережено: " + Path.GetFileName(path) + "  ·  відкрити папку", path, 8);
                else ShowToast(cam.Name + ": знімок не вдався — " + error, null, 8);
            });
        });
    }

    // ---- Розпізнавання людей, авто й тварин (робить сама камера; програма слухає її події ONVIF) ----
    void StartWatchers()
    {
        foreach (var cam in cfg.Cameras)
        {
            if (!cam.Enabled || cam.Host.Trim().Length == 0 || cam.OnvifPort <= 0 || cam.Protocol == "url" || watchers.ContainsKey(cam)) continue;
            var w = new EventWatcher(cam);
            w.Detected += (src, kind, on) => Dispatcher.UIThread.Post(() => OnDetected(src, kind, on));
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
        if (!watchers.ContainsKey(w.Cam)) return;
        DateTime[] until;
        if (!seenUntil.TryGetValue(w.Cam, out until)) seenUntil[w.Cam] = until = new DateTime[3];
        int k = (int)kind;
        var now = DateTime.Now;
        bool was = until[k] > now;
        until[k] = on ? now.AddSeconds(60) : (was ? now.AddSeconds(10) : DateTime.MinValue);
        if (on && !was && cfg.Shows(kind) && cfg.Notify) Notify(w.Cam, kind);
        UpdateMarks();
    }

    void UpdateMarks()
    {
        var now = DateTime.Now;
        foreach (var v in Views)
        {
            DateTime[] until;
            seenUntil.TryGetValue(v.Cam, out until);
            var on = new bool[3];
            for (int i = 0; i < 3; i++) on[i] = until != null && until[i] > now && cfg.Shows((Detection)i);
            v.SetDetections(on);
        }
    }

    static readonly string[] NotifyWords = { "людину", "авто", "тварину" };

    // Для однієї камери й одного типу — не частіше разу на хвилину.
    void Notify(Camera cam, Detection kind)
    {
        string key = cam.Host + "|" + cam.Main + "|" + kind;
        DateTime last;
        if (lastNotified.TryGetValue(key, out last) && (DateTime.Now - last).TotalSeconds < 60) return;
        lastNotified[key] = DateTime.Now;
        string text = cam.Name + " помітила " + NotifyWords[(int)kind] + " о " + DateTime.Now.ToString("HH:mm:ss");
        if (OperatingSystem.IsMacOS() && !IsActive) Shell.Notify(CameraTile.MarkNames[(int)kind] + " — " + cam.Name, text);
        else ShowToast(text, null, 8);
    }

    // ---- Налаштування ----
    // Оновлення: на Mac — повідомлення й сторінка завантаження (нову програму перетягують у «Програми» замість старої).
    bool updateBusy, updateAsked;
    void CheckUpdates(bool manual) { CheckUpdates(manual, this); }
    void CheckUpdates(bool manual, Window owner)
    {
        if (updateBusy) return;
        if (!Updater.Enabled) { if (manual) _ = MessageWindow.Show(owner, "Версія " + AppInfo.Version + ".\n\nАвтооновлення в цій збірці вимкнене (не вказано репозиторій GitHub)."); return; }
        updateBusy = true;
        bool arm = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
        string suffix = OperatingSystem.IsMacOS() ? (arm ? "-mac-arm64.zip" : "-mac-x64.zip")
            : OperatingSystem.IsLinux() ? (arm ? "-linux-arm64.tar.gz" : "-linux-x64.tar.gz") : "-Setup.exe";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            UpdateInfo u = null; string error = null;
            try { u = Updater.Check(suffix); } catch (Exception ex) { error = ex.Message; }
            Dispatcher.UIThread.Post(async () =>
            {
                updateBusy = false;
                if (error != null) { if (manual) await MessageWindow.Show(owner, "Не вдалося перевірити оновлення:\n" + error); return; }
                if (u == null) { if (manual) await MessageWindow.Show(owner, "У вас найновіша версія (" + AppInfo.Version + ")."); return; }
                if (!manual && updateAsked) return;
                updateAsked = true;
                string notes = Updater.ShortNotes(u, 700);
                if (OperatingSystem.IsLinux()) { LinuxUpdate(owner, u, notes); return; }
                string answer = await MessageWindow.Show(owner, "Доступна нова версія " + u.Version + " (у вас " + AppInfo.Version + ")." + (notes.Length > 0 ? "\n\n" + notes : "") +
                    "\n\nВідкрити сторінку завантаження? Завантажте архів, розпакуйте й перетягніть «Мої камери» в «Програми» (стару «Камери», якщо є, можна видалити). Налаштування камер збережуться.",
                    "Відкрити сторінку", "Пізніше");
                if (answer == "Відкрити сторінку") Shell.OpenUrl(string.IsNullOrEmpty(u.PageUrl) ? AppInfo.ReleasesPage : u.PageUrl);
            });
        });
    }
    // Linux: завантажити архів, перевірити, розпакувати й запустити його install.sh --update (він дочекається виходу
    // програми, замінить файли в ~/.local/share/CctvViewer і відкриє нову версію). Налаштування лежать окремо, у ~/.config.
    async void LinuxUpdate(Window owner, UpdateInfo u, string notes)
    {
        string warn = recorders.Count > 0 ? "\n\nЗараз іде запис: він зупиниться, записане лишиться." : "";
        string answer = await MessageWindow.Show(owner, "Доступна нова версія " + u.Version + " (у вас " + AppInfo.Version + ")." + (notes.Length > 0 ? "\n\n" + notes : "") +
            "\n\nОновити зараз? Програма завантажить оновлення, закриється на кілька секунд і відкриється знову. Налаштування камер збережуться." + warn,
            "Оновити", "Пізніше");
        if (answer != "Оновити") return;
        updateBusy = true;
        string error = null, script = null;
        await System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                string file = Updater.Download(u, null);
                string dir = Path.Combine(Path.GetDirectoryName(file), "unpacked");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                var tar = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tar") { ArgumentList = { "-xzf", file, "-C", dir }, UseShellExecute = false });
                tar.WaitForExit();
                if (tar.ExitCode != 0) throw new Exception("не вдалося розпакувати архів");
                var found = Directory.GetFiles(dir, "install.sh", SearchOption.AllDirectories); script = found.Length > 0 ? found[0] : null;
                if (script == null) throw new Exception("в архіві немає install.sh");
            }
            catch (Exception ex) { error = ex.Message; }
        });
        updateBusy = false;
        if (error != null) { await MessageWindow.Show(owner, "Не вдалося оновити: " + error); return; }
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("setsid") { UseShellExecute = false };
            foreach (var a in new[] { "bash", script, "--update", Environment.ProcessId.ToString() }) psi.ArgumentList.Add(a);
            try { System.Diagnostics.Process.Start(psi); }
            catch { psi.FileName = "bash"; psi.ArgumentList.RemoveAt(0); System.Diagnostics.Process.Start(psi); } // без setsid
        }
        catch (Exception ex) { await MessageWindow.Show(owner, "Не вдалося запустити оновлення: " + ex.Message); return; }
        if (owner != this) owner.Close();
        Close();
    }

    async void OpenSettings()
    {
        if (fullscreen) ToggleFullscreen();
        var f = new SettingsWindow(cfg.Cameras);
        bool ok = await f.ShowDialog<bool>(this);
        if (!ok) return;
        ShowGrid();
        foreach (var t in tiles) t.Stop();
        StopWatchers();
        cfg.Cameras.Clear(); cfg.Cameras.AddRange(f.Cameras);
        Save();
        StartWatchers();
        BuildGrid();
        foreach (var t in tiles) { t.Start(); t.UpdateAuth(); }
    }

    // ---- Кнопки ----
    void ToggleMute()
    {
        muted = !muted;
        muteButton.SetOn(muted);
        if (single != null) single.SetMuted(muted);
        else if (active != null) active.SetMuted(muted);
    }

    void ToggleJoystick()
    {
        if (joystick.IsVisible) joystick.Release();
        joystick.IsVisible = !joystick.IsVisible;
        ptzButton.SetOn(joystick.IsVisible);
    }

    // Повний екран (у macOS — окремий простір, як у інших програм). Діє і для сітки, і для однієї камери.
    void ToggleFullscreen()
    {
        if (!fullscreen) { normalState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState; WindowState = WindowState.FullScreen; fullscreen = true; }
        else { WindowState = normalState; fullscreen = false; }
        grid.NoPad = fullscreen;
        grid.InvalidateArrange();
        fsButton.SetOn(fullscreen);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Вихід з повного екрана зеленою кнопкою macOS чи жестом — синхронізуємо стан.
        if (change.Property == WindowStateProperty && fsButton != null)
        {
            bool fs = WindowState == WindowState.FullScreen;
            if (fs != fullscreen) { fullscreen = fs; grid.NoPad = fs; grid.InvalidateArrange(); fsButton.SetOn(fs); }
        }
    }

    // ---- Одна камера на все вікно: повна якість, звук, поворот; плитки сітки зупиняються ----
    void ShowSingle(Camera cam)
    {
        if (single != null) return;
        foreach (var t in tiles) t.Stop();
        grid.IsVisible = false;
        single = new CameraTile(vlc, cam, Config.Url(cam, false), SingleMaxZoom, true);
        single.DoubleClicked += (s, e) => ShowGrid();
        single.ContextMenu = BuildMenu(single);
        single.SetMuted(muted);
        root.Children.Insert(1, single);
        bool hasPtz = cam.OnvifPort > 0 && cam.Host.Length > 0;
        if (hasPtz) { ptz = new Ptz(cam); joystick.Ptz = ptz; }
        muteButton.SetOn(muted);
        muteButton.IsVisible = snapButton.IsVisible = true; ptzButton.IsVisible = hasPtz;
        single.Start();
        single.UpdateAuth();
        UpdateMarks();
        Title = AppInfo.Title + " — " + cam.Name + " (подвійний клік або Esc — назад до сітки)";
    }

    void ShowGrid()
    {
        if (single == null) return;
        joystick.Release();
        joystick.IsVisible = false; ptzButton.SetOn(false);
        snapButton.IsVisible = ptzButton.IsVisible = false;
        muteButton.IsVisible = active != null;
        if (ptz != null) { ptz.Dispose(); ptz = null; joystick.Ptz = null; }
        var old = single; single = null;
        old.Stop();
        root.Children.Remove(old);
        grid.IsVisible = true;
        foreach (var t in tiles) t.Start();
        Title = AppInfo.Title;
        RecordingTick();
        UpdateMarks();
    }
}
