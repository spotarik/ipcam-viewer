// Вікно налаштувань: список камер, адреса, логін і пароль, протокол і потоки, автовизначення.
using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

class SettingsWindow : Window
{
    // Перевірка оновлень (задає головне вікно): власник повідомлень — це вікно.
    public static Action<Window> CheckUpdates;

    public readonly List<Camera> Cameras = new List<Camera>();
    readonly ListBox list = new ListBox();
    readonly TextBox name = new TextBox(), host = new TextBox(), user = new TextBox(), pass = new TextBox { PasswordChar = '•' }, main = new TextBox(), sub = new TextBox();
    readonly ComboBox protocol = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }, preset = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly NumericUpDown port = Num(), onvifPort = Num();
    readonly CheckBox showPass = new CheckBox { Content = "Показати" }, enabled = new CheckBox { Content = "Камера увімкнена" };
    readonly TextBlock mainLabel = new TextBlock(), subLabel = new TextBlock(), portLabel = new TextBlock { Text = "Порт" };
    readonly TextBlock urlPreview = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, FontSize = 12 };
    readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(110, 170, 255)) };
    readonly Button onvifQuery = new Button { Content = "Опитати ONVIF" };
    readonly Button detect = new Button { Content = "Визначити автоматично" }, add = Btn("Додати"), range = Btn("Діапазон…"), remove = Btn("Видалити"), up = Btn("Вище"), down = Btn("Нижче");
    readonly Dictionary<Camera, string> notes = new Dictionary<Camera, string>();
    readonly HashSet<Camera> detecting = new HashSet<Camera>();
    readonly List<string> items = new List<string>();
    bool loading, closed;

    static readonly string[] Protocols = { "rtsp", "rtmp", "http", "url" };
    static readonly string[] ProtocolNames = { "RTSP (більшість IP-камер)", "RTMP", "HTTP (MJPEG, HLS, FLV)", "Повна адреса потоку (URL)" };

    static readonly string[][] Presets =
    {
        new[] { "TP-Link Tapo", "554", "stream1", "stream2", "2020", "onvif/service", "Логін і пароль — обліковий запис камери з додатка Tapo (Налаштування камери → Розширені → Обліковий запис камери)." },
        new[] { "Dahua / Imou", "554", "cam/realmonitor?channel=1&subtype=0", "cam/realmonitor?channel=1&subtype=1", "80", "onvif/device_service", "Логін admin, пароль — пароль пристрою з додатка DMSS (у камер Imou — Safety Code з наклейки). Для повороту в DMSS має бути увімкнений ONVIF." },
        new[] { "Dahua / Imou, другий об'єктив", "554", "cam/realmonitor?channel=2&subtype=0", "cam/realmonitor?channel=2&subtype=1", "80", "onvif/device_service", "Другий об'єктив двооб'єктивних камер (наприклад, Dahua P5D, Imou Cruiser Dual): та сама адреса, логін і пароль, що й у першого." },
        new[] { "Hikvision / Ezviz", "554", "Streaming/Channels/101", "Streaming/Channels/102", "80", "onvif/device_service", "Логін admin і пароль пристрою (у Ezviz — код підтвердження з наклейки)." },
        new[] { "Reolink", "554", "h264Preview_01_main", "h264Preview_01_sub", "8000", "onvif/device_service", "Логін admin і пароль пристрою. RTSP і ONVIF вмикаються в додатку Reolink (Мережа → Розширені → Порти)." },
    };

    Camera Cur { get { int i = list.SelectedIndex; return i >= 0 && i < Cameras.Count ? Cameras[i] : null; } }

    static NumericUpDown Num() { return new NumericUpDown { Minimum = 0, Maximum = 65535, Increment = 1, FormatString = "0", Width = 130, HorizontalAlignment = HorizontalAlignment.Left }; }
    static Button Btn(string t) { return new Button { Content = t, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; }

    public SettingsWindow(IEnumerable<Camera> cams)
    {
        foreach (var c in cams) Cameras.Add(c.Clone());
        Title = "Налаштування камер"; Width = 900; Height = 600; MinWidth = 760; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;

        // Ліворуч: список камер і кнопки.
        var left = new DockPanel { Width = 280, Margin = new Thickness(12, 12, 6, 12) };
        var listTitle = new TextBlock { Text = "Камери (до " + Config.MaxCameras + ")", Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(listTitle, Dock.Top); left.Children.Add(listTitle);
        var lb = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        Place(lb, add, 0, 0); Place(lb, range, 1, 0); Place(lb, remove, 2, 0); Place(lb, up, 0, 1); Place(lb, down, 1, 1);
        DockPanel.SetDock(lb, Dock.Bottom); left.Children.Add(lb);
        left.Children.Add(list);

        // Праворуч: поля вибраної камери.
        var f = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(10, 12, 14, 4) };
        foreach (var p in Presets) { }
        var presetItems = new List<string> { "Вибрати, щоб заповнити типові значення…" };
        foreach (var p in Presets) presetItems.Add(p[0]);
        preset.ItemsSource = presetItems; preset.SelectedIndex = 0;
        protocol.ItemsSource = ProtocolNames;
        Row(f, "Назва", name, null);
        Row(f, "Адреса (IP або ім'я)", host, null);
        Row(f, "Логін", user, null);
        Row(f, "Пароль", pass, showPass);
        Row(f, "Тип камери", preset, null);
        Row(f, "Протокол", protocol, null);
        Row(f, portLabel, port, null);
        Row(f, mainLabel, main, null);
        Row(f, subLabel, sub, null);
        ToolTip.SetTip(onvifQuery, "Взяти з камери через ONVIF адреси потоків RTSP (основного й для сітки) і поворот");
        // Кнопка — поруч із полем порту, щоб не розширювати колонку підказок.
        var onvifRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        onvifRow.Children.Add(onvifPort); onvifRow.Children.Add(onvifQuery);
        onvifQuery.VerticalAlignment = VerticalAlignment.Center;
        Row(f, "ONVIF-порт (поворот)", onvifRow, new TextBlock { Text = "0 — без повороту", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center });
        Row(f, "", enabled, null);
        detect.Margin = new Thickness(0, 8, 0, 0);
        Row(f, "", detect, null);
        Row(f, "", status, null);
        Row(f, "Адреси потоків", urlPreview, null);
        var scroll = new ScrollViewer { Content = f };

        // Унизу: зберегти / скасувати.
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(12, 6, 12, 12) };
        var ok = new Button { Content = "Зберегти", IsDefault = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Скасувати", IsCancel = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        // Оновлення програми — ліворуч від «Зберегти».
        bottom.Children.Add(ok); bottom.Children.Add(cancel);
        // Ліворуч, окремо від налаштувань камер: оновлення програми і версія.
        var update = new Button { Content = "Перевірити оновлення" };
        update.Click += (s, e) => { var h = CheckUpdates; if (h != null) h(this); };
        var updateBox = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 6, 12, 12) };
        updateBox.Children.Add(update);
        updateBox.Children.Add(new TextBlock { Text = "Версія " + AppInfo.Version, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 });
        var bottomBar = new Grid();
        bottomBar.Children.Add(updateBox); bottomBar.Children.Add(bottom);

        var dock = new DockPanel();
        DockPanel.SetDock(bottomBar, Dock.Bottom); dock.Children.Add(bottomBar);
        DockPanel.SetDock(left, Dock.Left); dock.Children.Add(left);
        dock.Children.Add(scroll);
        Content = dock;

        RefreshList();
        list.SelectionChanged += (s, e) => { if (!loading) LoadFields(); };
        foreach (var t in new[] { name, host, user, pass, main, sub }) t.TextChanged += (s, e) => StoreFields();
        port.ValueChanged += (s, e) => StoreFields();
        onvifPort.ValueChanged += (s, e) => StoreFields();
        enabled.IsCheckedChanged += (s, e) => StoreFields();
        protocol.SelectionChanged += (s, e) => ProtocolChanged();
        preset.SelectionChanged += (s, e) => { if (!loading) ApplyPreset(); };
        showPass.IsCheckedChanged += (s, e) => pass.PasswordChar = showPass.IsChecked == true ? '\0' : '•';
        add.Click += (s, e) => AddCamera();
        range.Click += (s, e) => AddRange();
        remove.Click += (s, e) => RemoveCamera();
        up.Click += (s, e) => MoveCamera(-1);
        down.Click += (s, e) => MoveCamera(1);
        detect.Click += (s, e) => { if (Cur != null) Detect(new List<Camera> { Cur }); };
        onvifQuery.Click += (s, e) => { if (Cur != null) Detect(new List<Camera> { Cur }, true); };
        ok.Click += (s, e) => Accept();
        cancel.Click += (s, e) => Close(false);
        Closed += (s, e) => closed = true;

        if (Cameras.Count > 0) list.SelectedIndex = 0; else LoadFields();
    }

    static void Place(Grid g, Control c, int col, int row) { c.Margin = new Thickness(2); Grid.SetColumn(c, col); Grid.SetRow(c, row); g.Children.Add(c); }

    static void Row(Grid g, object label, Control field, Control extra)
    {
        int r = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = label as TextBlock ?? new TextBlock { Text = (string)label };
        l.VerticalAlignment = VerticalAlignment.Center; l.Margin = new Thickness(0, 4, 12, 4);
        Grid.SetRow(l, r); Grid.SetColumn(l, 0); g.Children.Add(l);
        field.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(field, r); Grid.SetColumn(field, 1); g.Children.Add(field);
        if (extra != null) { extra.Margin = new Thickness(10, 4, 0, 4); Grid.SetRow(extra, r); Grid.SetColumn(extra, 2); g.Children.Add(extra); }
    }

    void RefreshList()
    {
        bool was = loading; loading = true;
        try
        {
            int sel = list.SelectedIndex;
            items.Clear();
            foreach (var c in Cameras) items.Add(c.ToString());
            list.ItemsSource = null; list.ItemsSource = items.ToArray();
            list.SelectedIndex = Math.Min(sel, Cameras.Count - 1);
        }
        finally { loading = was; }
    }

    void Select(int i) { list.SelectedIndex = i; LoadFields(); }

    void LoadFields()
    {
        loading = true;
        var c = Cur;
        foreach (Control x in new Control[] { name, host, user, pass, main, sub, preset, protocol, port, onvifPort, enabled, showPass, detect, remove })
            x.IsEnabled = c != null;
        if (c == null)
        {
            foreach (var t in new[] { name, host, user, pass, main, sub }) t.Text = "";
            status.Text = Cameras.Count == 0 ? "Додайте камеру кнопкою «Додати» або одразу кілька — «Діапазон…»." : "";
            urlPreview.Text = "";
        }
        else
        {
            SetText(name, c.Name); SetText(host, c.Host); SetText(user, c.User); SetText(pass, c.Password);
            SetText(main, c.Main); SetText(sub, c.Sub);
            int pi = Array.IndexOf(Protocols, c.Protocol); protocol.SelectedIndex = pi < 0 ? 0 : pi;
            port.Value = Math.Max(0, Math.Min(65535, c.Port));
            onvifPort.Value = Math.Max(0, Math.Min(65535, c.OnvifPort));
            enabled.IsChecked = c.Enabled;
            string note; status.Text = notes.TryGetValue(c, out note) ? note : "";
            detect.IsEnabled = onvifQuery.IsEnabled = !detecting.Contains(c);
        }
        UpdateLabels();
        UpdateButtons();
        loading = false;
    }

    static void SetText(TextBox t, string v) { if (t.Text != v) t.Text = v; }

    void StoreFields()
    {
        if (loading) return;
        var c = Cur; if (c == null) return;
        c.Name = (name.Text ?? "").Trim(); c.Host = (host.Text ?? "").Trim(); c.User = (user.Text ?? "").Trim(); c.Password = pass.Text ?? "";
        c.Main = (main.Text ?? "").Trim(); c.Sub = (sub.Text ?? "").Trim();
        c.Port = (int)(port.Value ?? 0); c.OnvifPort = (int)(onvifPort.Value ?? 0); c.Enabled = enabled.IsChecked == true;
        int i = list.SelectedIndex;
        if (i >= 0 && i < items.Count && items[i] != c.ToString()) RefreshList();
        UpdateLabels();
    }

    void ProtocolChanged()
    {
        if (loading) return;
        var c = Cur; if (c == null) return;
        string old = c.Protocol, now = Protocols[Math.Max(0, protocol.SelectedIndex)];
        if (old == now) return;
        c.Protocol = now;
        if (c.Port == 0 || c.Port == Camera.DefaultPort(old)) { loading = true; port.Value = Camera.DefaultPort(now); c.Port = Camera.DefaultPort(now); loading = false; }
        UpdateLabels();
    }

    void ApplyPreset()
    {
        var c = Cur; int i = preset.SelectedIndex - 1;
        if (c == null || i < 0) return;
        var p = Presets[i];
        c.Protocol = "rtsp"; c.Port = int.Parse(p[1]); c.Main = p[2]; c.Sub = p[3]; c.OnvifPort = int.Parse(p[4]); c.OnvifPath = p[5];
        if (c.User.Length == 0 && p[0] != "TP-Link Tapo") c.User = "admin";
        notes[c] = p[6];
        LoadFields();
        Dispatcher.UIThread.Post(() => { loading = true; preset.SelectedIndex = 0; loading = false; });
    }

    void UpdateLabels()
    {
        var c = Cur;
        bool url = c != null && c.Protocol == "url";
        port.IsEnabled = c != null && !url;
        mainLabel.Text = url ? "Адреса основного потоку" : "Основний потік (шлях)";
        subLabel.Text = url ? "Адреса потоку для сітки" : "Потік для сітки (шлях)";
        if (c == null || c.Host.Length == 0 && !url) { urlPreview.Text = ""; return; }
        // Пароль у підказці не показуємо.
        var shown = c.Clone(); if (shown.Password.Length > 0) shown.Password = "PASSWORD";
        string a = Config.Url(shown, false).Replace("PASSWORD", "•••"), b = Config.Url(shown, true).Replace("PASSWORD", "•••");
        urlPreview.Text = a == b ? a : a + "\n" + b;
    }

    void UpdateButtons()
    {
        int i = list.SelectedIndex;
        add.IsEnabled = range.IsEnabled = Cameras.Count < Config.MaxCameras;
        up.IsEnabled = i > 0; down.IsEnabled = i >= 0 && i < Cameras.Count - 1;
        remove.IsEnabled = i >= 0;
    }

    Camera NewFromCurrent()
    {
        var t = Cur ?? (Cameras.Count > 0 ? Cameras[Cameras.Count - 1] : null);
        var c = new Camera();
        if (t != null) { c.User = t.User; c.Password = t.Password; c.Protocol = t.Protocol; c.Port = t.Port; c.Main = t.Main; c.Sub = t.Sub; c.OnvifPort = t.OnvifPort; c.OnvifPath = t.OnvifPath; }
        return c;
    }

    string NextName()
    {
        for (int n = Cameras.Count + 1; ; n++)
        {
            string s = "Камера " + n;
            if (!Cameras.Exists(c => c.Name == s)) return s;
        }
    }

    void AddCamera()
    {
        if (Cameras.Count >= Config.MaxCameras) return;
        var c = NewFromCurrent(); c.Name = NextName();
        Cameras.Add(c); RefreshList();
        Select(Cameras.Count - 1);
        host.Focus();
    }

    async void AddRange()
    {
        var t = NewFromCurrent();
        var f = new RangeWindow(t.User, t.Password);
        if (!await f.ShowDialog<bool>(this)) return;
        var added = new List<Camera>();
        int skipped = 0;
        foreach (var ip in f.Hosts)
        {
            if (Cameras.Exists(x => string.Equals(x.Host, ip, StringComparison.OrdinalIgnoreCase))) continue;
            if (Cameras.Count >= Config.MaxCameras) { skipped++; continue; }
            var c = NewFromCurrent(); c.Name = NextName(); c.Host = ip; c.User = f.User; c.Password = f.Password;
            Cameras.Add(c); added.Add(c);
        }
        RefreshList();
        if (added.Count > 0) Select(Cameras.IndexOf(added[0]));
        if (skipped > 0) await MessageWindow.Show(this, "Додано лише " + added.Count + " камер: більше " + Config.MaxCameras + " не вміщується.");
        if (f.AutoDetect && added.Count > 0) Detect(added);
        UpdateButtons();
    }

    void RemoveCamera()
    {
        int i = list.SelectedIndex; if (i < 0) return;
        Cameras.RemoveAt(i); RefreshList();
        if (Cameras.Count > 0) Select(Math.Min(i, Cameras.Count - 1)); else LoadFields();
    }

    void MoveCamera(int by)
    {
        int i = list.SelectedIndex, j = i + by;
        if (i < 0 || j < 0 || j >= Cameras.Count) return;
        var c = Cameras[i]; Cameras.RemoveAt(i); Cameras.Insert(j, c);
        RefreshList();
        Select(j);
    }

    // Автовизначення у фоні: по черзі для кожної камери.
    void Detect(List<Camera> cams) { Detect(cams, false); }

    // onvifOnly: лише опитати вказаний ONVIF-порт (кнопка «Опитати ONVIF»).
    void Detect(List<Camera> cams, bool onvifOnly)
    {
        foreach (var c in cams) { detecting.Add(c); notes[c] = "Очікує перевірки…"; }
        if (Cur != null && cams.Contains(Cur)) { detect.IsEnabled = onvifQuery.IsEnabled = false; status.Text = notes[Cur]; }
        var t = new Thread(() =>
        {
            foreach (var c in cams)
            {
                if (closed) return;
                Camera probe = null;
                Dispatcher.UIThread.Invoke(() => { notes[c] = (onvifOnly ? "Опитую ONVIF " : "Перевіряю ") + c.Host + "…"; probe = c.Clone(); if (c == Cur) status.Text = notes[c]; });
                string result;
                try { result = onvifOnly ? Detector.FromOnvif(probe) : Detector.Run(probe); }
                catch (Exception ex) { result = "Помилка: " + ex.Message; }
                Dispatcher.UIThread.Post(() =>
                {
                    detecting.Remove(c);
                    notes[c] = result;
                    if (Cameras.Contains(c) && c.Host == probe.Host && c.User == probe.User && c.Password == probe.Password)
                    {
                        c.Protocol = probe.Protocol; c.Port = probe.Port; c.Main = probe.Main; c.Sub = probe.Sub;
                        c.OnvifPort = probe.OnvifPort; c.OnvifPath = probe.OnvifPath;
                    }
                    if (c == Cur) LoadFields();
                });
            }
        }) { IsBackground = true, Name = "detect" };
        t.Start();
    }

    async void Accept()
    {
        for (int i = 0; i < Cameras.Count; i++)
        {
            var c = Cameras[i];
            if (c.Host.Length == 0 && c.Protocol != "url" || c.Protocol == "url" && c.Main.Length == 0)
            {
                Select(i);
                await MessageWindow.Show(this, "У камери «" + c.Name + "» не вказано адресу.");
                return;
            }
            if (c.Name.Length == 0) c.Name = "Камера " + (i + 1);
        }
        Close(true);
    }
}

// Додавання кількох камер одразу: діапазон адрес і спільний логін/пароль.
class RangeWindow : Window
{
    public List<string> Hosts;
    public string User { get { return (user.Text ?? "").Trim(); } }
    public string Password { get { return pass.Text ?? ""; } }
    public bool AutoDetect { get { return auto.IsChecked == true; } }
    readonly TextBox range, user, pass;
    readonly CheckBox auto;

    public RangeWindow(string defUser, string defPass)
    {
        Title = "Додати камери за адресами"; SizeToContent = SizeToContent.WidthAndHeight; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,320"), Margin = new Thickness(16) };
        range = new TextBox { Text = "192.168.1.10-20" };
        user = new TextBox { Text = defUser };
        pass = new TextBox { Text = defPass, PasswordChar = '•' };
        auto = new CheckBox { Content = "Визначити протокол і потоки автоматично", IsChecked = true };
        var hint = new TextBlock { Text = "Наприклад: 192.168.1.10-13\nабо 192.168.1.10-192.168.1.13\nабо кілька адрес через кому", Foreground = Brushes.Gray, FontSize = 12 };
        AddRow(g, "Адреси", range); AddRow(g, "", hint); AddRow(g, "Логін", user); AddRow(g, "Пароль", pass); AddRow(g, "", auto);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Додати", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Скасувати", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        int r = g.RowDefinitions.Count; g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetRow(buttons, r); Grid.SetColumnSpan(buttons, 2); g.Children.Add(buttons);
        Content = g;
        ok.Click += async (s, e) =>
        {
            string err; Hosts = IpRange.Parse(range.Text ?? "", out err);
            if (err != null) { await MessageWindow.Show(this, err); return; }
            Close(true);
        };
        cancel.Click += (s, e) => Close(false);
        Opened += (s, e) => { range.Focus(); range.SelectAll(); };
    }

    static void AddRow(Grid g, string label, Control c)
    {
        int r = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
        Grid.SetRow(l, r); g.Children.Add(l);
        c.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(c, r); Grid.SetColumn(c, 1); g.Children.Add(c);
    }
}

// Введення пароля (з поясненням над полем).
class PasswordWindow : Window
{
    readonly TextBox box = new TextBox { PasswordChar = '•', Width = 340 };
    public string Password { get { return box.Text ?? ""; } }

    public PasswordWindow(string title, string text, bool allowEmpty)
    {
        Title = title; SizeToContent = SizeToContent.WidthAndHeight; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        var p = new StackPanel { Margin = new Thickness(16), Spacing = 10, MaxWidth = 440 };
        p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var show = new CheckBox { Content = "Показати пароль" };
        show.IsCheckedChanged += (s, e) => box.PasswordChar = show.IsChecked == true ? '\0' : '•';
        p.Children.Add(box); p.Children.Add(show);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Скасувати", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        row.Children.Add(ok); row.Children.Add(cancel);
        p.Children.Add(row);
        Content = p;
        ok.Click += (s, e) => { if (allowEmpty || Password.Length > 0) Close(true); };
        cancel.Click += (s, e) => Close(false);
        Opened += (s, e) => box.Focus();
    }
}
