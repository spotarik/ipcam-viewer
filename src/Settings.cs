// Вікно налаштувань: список камер, адреса, логін і пароль, протокол і потоки, автовизначення.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

class SettingsForm : Form
{
    public readonly List<Camera> Cameras = new List<Camera>();
    readonly ListBox list;
    readonly TextBox name, host, user, pass, main, sub;
    readonly ComboBox protocol, preset;
    readonly NumericUpDown port, onvifPort;
    readonly CheckBox showPass, enabled;
    readonly Label mainLabel, subLabel, portLabel, urlPreview, status;
    readonly Button detect, onvifQuery, add, range, remove, up, down;
    readonly Dictionary<Camera, string> notes = new Dictionary<Camera, string>();
    readonly HashSet<Camera> detecting = new HashSet<Camera>();
    bool loading;

    static readonly string[] Protocols = { "rtsp", "rtmp", "http", "url" };
    static readonly string[] ProtocolNames = { "RTSP (більшість IP-камер)", "RTMP", "HTTP (MJPEG, HLS, FLV)", "Повна адреса потоку (URL)" };

    // Типові налаштування виробників: назва, порт RTSP, основний потік, потік для сітки, порт ONVIF, шлях ONVIF, підказка.
    static readonly string[][] Presets =
    {
        new[] { "TP-Link Tapo", "554", "stream1", "stream2", "2020", "onvif/service", "Логін і пароль — обліковий запис камери з додатка Tapo (Налаштування камери → Розширені → Обліковий запис камери)." },
        new[] { "Dahua / Imou", "554", "cam/realmonitor?channel=1&subtype=0", "cam/realmonitor?channel=1&subtype=1", "80", "onvif/device_service", "Логін admin, пароль — пароль пристрою з додатка DMSS (у камер Imou — Safety Code з наклейки). Для повороту в DMSS має бути увімкнений ONVIF." },
        new[] { "Dahua / Imou, другий об'єктив", "554", "cam/realmonitor?channel=2&subtype=0", "cam/realmonitor?channel=2&subtype=1", "80", "onvif/device_service", "Другий об'єктив двооб'єктивних камер (наприклад, Dahua P5D, Imou Cruiser Dual): та сама адреса, логін і пароль, що й у першого." },
        new[] { "Hikvision / Ezviz", "554", "Streaming/Channels/101", "Streaming/Channels/102", "80", "onvif/device_service", "Логін admin і пароль пристрою (у Ezviz — код підтвердження з наклейки)." },
        new[] { "Reolink", "554", "h264Preview_01_main", "h264Preview_01_sub", "8000", "onvif/device_service", "Логін admin і пароль пристрою. RTSP і ONVIF вмикаються в додатку Reolink (Мережа → Розширені → Порти)." },
    };

    Camera Cur { get { return list.SelectedIndex >= 0 && list.SelectedIndex < Cameras.Count ? Cameras[list.SelectedIndex] : null; } }

    public SettingsForm(IEnumerable<Camera> cams)
    {
        foreach (var c in cams) Cameras.Add(c.Clone());
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Налаштування камер"; Font = new Font("Segoe UI", 9f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(860, 540); MinimumSize = new Size(760, 500);
        ShowInTaskbar = false; MinimizeBox = false;

        // Ліворуч: список камер і кнопки.
        var left = new Panel { Dock = DockStyle.Left, Width = 280, Padding = new Padding(10, 10, 6, 10) };
        list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        var leftButtons = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 3, RowCount = 2, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        for (int i = 0; i < 3; i++) leftButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        leftButtons.RowStyles.Add(new RowStyle(SizeType.AutoSize)); leftButtons.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        add = Btn("Додати"); range = Btn("Діапазон…"); remove = Btn("Видалити"); up = Btn("Вище"); down = Btn("Нижче");
        leftButtons.Controls.Add(add, 0, 0); leftButtons.Controls.Add(range, 1, 0); leftButtons.Controls.Add(remove, 2, 0);
        leftButtons.Controls.Add(up, 0, 1); leftButtons.Controls.Add(down, 1, 1);
        var listTitle = new Label { Text = "Камери (до " + Config.MaxCameras + ")", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
        left.Controls.Add(list); left.Controls.Add(leftButtons); left.Controls.Add(listTitle);

        // Праворуч: поля вибраної камери.
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(10, 10, 14, 4), AutoScroll = true };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        name = new TextBox(); host = new TextBox(); user = new TextBox(); pass = new TextBox { UseSystemPasswordChar = true };
        main = new TextBox(); sub = new TextBox();
        protocol = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        preset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        preset.Items.Add("Вибрати, щоб заповнити типові значення…");
        foreach (var p in Presets) preset.Items.Add(p[0]);
        preset.SelectedIndex = 0;
        protocol.Items.AddRange(ProtocolNames);
        port = new NumericUpDown { Maximum = 65535, Width = 90, MinimumSize = new Size(90, 0) };
        onvifPort = new NumericUpDown { Maximum = 65535, Width = 90, MinimumSize = new Size(90, 0) };
        showPass = new CheckBox { Text = "Показати", AutoSize = true };
        enabled = new CheckBox { Text = "Камера увімкнена", AutoSize = true };
        mainLabel = new Label(); subLabel = new Label(); portLabel = new Label();
        detect = new Button { Text = "Визначити автоматично", AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
        status = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.FromArgb(40, 90, 160) };
        urlPreview = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DimGray };

        Row(fields, "Назва", name, null);
        Row(fields, "Адреса (IP або ім'я)", host, null);
        Row(fields, "Логін", user, null);
        Row(fields, "Пароль", pass, showPass);
        Row(fields, "Тип камери", preset, null);
        Row(fields, "Протокол", protocol, null);
        Row(fields, portLabel, port, null);
        Row(fields, mainLabel, main, null);
        Row(fields, subLabel, sub, null);
        onvifQuery = new Button { Text = "Опитати ONVIF", AutoSize = true, Padding = new Padding(4, 0, 4, 0), Margin = new Padding(8, 0, 0, 0) };
        new ToolTip().SetToolTip(onvifQuery, "Взяти з камери через ONVIF адреси потоків RTSP (основного й для сітки) і поворот");
        // Кнопка — поруч із полем порту (у тій самій колонці), щоб не розширювати колонку підказок.
        var onvifRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        onvifPort.Margin = new Padding(0, 3, 0, 0);
        onvifRow.Controls.Add(onvifPort); onvifRow.Controls.Add(onvifQuery);
        Row(fields, "ONVIF-порт (поворот)", onvifRow, new Label { Text = "0 — без повороту", AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left });
        Row(fields, "", enabled, null);
        var detectRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        detectRow.Controls.Add(detect);
        Row(fields, "", detectRow, null);
        Row(fields, "", status, null);
        Row(fields, "Адреси потоків", urlPreview, null);
        fields.RowCount++; fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Унизу: зберегти / скасувати.
        // Унизу: ліворуч — оновлення програми (окремо від налаштувань камер), праворуч — зберегти / скасувати.
        var bottomBar = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, RowCount = 1, Padding = new Padding(10, 6, 10, 10) };
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var cancel = new Button { Text = "Скасувати", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        var ok = new Button { Text = "Зберегти", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        var update = new Button { Text = "Перевірити оновлення", AutoSize = true, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 3, 3, 3) };
        update.Click += (s, e) => UpdateUi.Check(this, true);
        var verLabel = new Label { Text = "Версія " + AppInfo.Version, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 9, 0, 0) };
        var updateBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        updateBox.Controls.Add(update); updateBox.Controls.Add(verLabel);
        bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
        bottomBar.Controls.Add(updateBox, 0, 0); bottomBar.Controls.Add(bottom, 1, 0);
        AcceptButton = ok; CancelButton = cancel;

        Controls.Add(fields); Controls.Add(left); Controls.Add(bottomBar);
        ResumeLayout(false); PerformLayout();

        foreach (var c in Cameras) list.Items.Add(c.ToString());
        list.SelectedIndexChanged += (s, e) => { if (!loading) LoadFields(); };
        foreach (var t in new[] { name, host, user, pass, main, sub }) t.TextChanged += (s, e) => StoreFields();
        port.ValueChanged += (s, e) => StoreFields();
        onvifPort.ValueChanged += (s, e) => StoreFields();
        enabled.CheckedChanged += (s, e) => StoreFields();
        protocol.SelectedIndexChanged += (s, e) => ProtocolChanged();
        preset.SelectionChangeCommitted += (s, e) => ApplyPreset();
        showPass.CheckedChanged += (s, e) => pass.UseSystemPasswordChar = !showPass.Checked;
        add.Click += (s, e) => AddCamera();
        range.Click += (s, e) => AddRange();
        remove.Click += (s, e) => RemoveCamera();
        up.Click += (s, e) => MoveCamera(-1);
        down.Click += (s, e) => MoveCamera(1);
        detect.Click += (s, e) => { if (Cur != null) Detect(new List<Camera> { Cur }); };
        onvifQuery.Click += (s, e) => { if (Cur != null) Detect(new List<Camera> { Cur }, true); };
        ok.Click += (s, e) => Accept();

        if (Cameras.Count > 0) list.SelectedIndex = 0; else LoadFields();
    }

    static Button Btn(string text) { return new Button { Text = text, Anchor = AnchorStyles.Left | AnchorStyles.Right, AutoSize = true, Margin = new Padding(2) }; }

    static void Row(TableLayoutPanel t, object label, Control field, Control extra)
    {
        int r = t.RowCount++;
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var l = label as Label ?? new Label { Text = (string)label };
        l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 6, 10, 6);
        t.Controls.Add(l, 0, r);
        if (!(field is NumericUpDown) && !(field is CheckBox) && !(field is Label)) field.Dock = DockStyle.Fill;
        if (field is NumericUpDown || field is CheckBox) field.Anchor = AnchorStyles.Left;
        field.Margin = new Padding(0, 4, 0, 4);
        t.Controls.Add(field, 1, r);
        if (extra != null) { extra.Margin = new Padding(8, 6, 0, 4); t.Controls.Add(extra, 2, r); }
    }

    void LoadFields()
    {
        loading = true;
        var c = Cur;
        foreach (Control f in new Control[] { name, host, user, pass, main, sub, preset, protocol, port, onvifPort, enabled, showPass, detect, remove })
            f.Enabled = c != null;
        if (c == null)
        {
            foreach (var t in new[] { name, host, user, pass, main, sub }) t.Text = "";
            status.Text = Cameras.Count == 0 ? "Додайте камеру кнопкою «Додати» або одразу кілька — «Діапазон…»." : "";
            urlPreview.Text = "";
        }
        else
        {
            // Лише змінені поля: інакше курсор у полі, де людина саме друкує, стрибає на початок.
            SetText(name, c.Name); SetText(host, c.Host); SetText(user, c.User); SetText(pass, c.Password);
            SetText(main, c.Main); SetText(sub, c.Sub);
            int pi = Array.IndexOf(Protocols, c.Protocol); protocol.SelectedIndex = pi < 0 ? 0 : pi;
            port.Value = Math.Max(0, Math.Min(65535, c.Port));
            onvifPort.Value = Math.Max(0, Math.Min(65535, c.OnvifPort));
            enabled.Checked = c.Enabled;
            string note; status.Text = notes.TryGetValue(c, out note) ? note : "";
            detect.Enabled = onvifQuery.Enabled = !detecting.Contains(c);
        }
        UpdateLabels();
        UpdateButtons();
        loading = false;
    }

    static void SetText(TextBox t, string value) { if (t.Text != value) t.Text = value; }

    void StoreFields()
    {
        if (loading) return;
        var c = Cur; if (c == null) return;
        c.Name = name.Text.Trim(); c.Host = host.Text.Trim(); c.User = user.Text.Trim(); c.Password = pass.Text;
        c.Main = main.Text.Trim(); c.Sub = sub.Text.Trim();
        c.Port = (int)port.Value; c.OnvifPort = (int)onvifPort.Value; c.Enabled = enabled.Checked;
        RefreshItem(list.SelectedIndex);
        UpdateLabels();
    }

    void ProtocolChanged()
    {
        if (loading) return;
        var c = Cur; if (c == null) return;
        string old = c.Protocol, now = Protocols[Math.Max(0, protocol.SelectedIndex)];
        if (old == now) return;
        c.Protocol = now;
        if (c.Port == 0 || c.Port == Camera.DefaultPort(old)) { loading = true; port.Value = Camera.DefaultPort(now); c.Port = (int)port.Value; loading = false; }
        UpdateLabels();
    }

    void ApplyPreset()
    {
        var c = Cur; int i = preset.SelectedIndex - 1;
        if (c == null || i < 0) return;
        var p = Presets[i];
        c.Protocol = "rtsp"; c.Port = int.Parse(p[1]); c.Main = p[2]; c.Sub = p[3]; c.OnvifPort = int.Parse(p[4]); c.OnvifPath = p[5];
        if (c.User.Length == 0 && p[0] != "TP-Link Tapo") c.User = "admin";
        LoadFields();
        notes[c] = p[6];
        status.Text = p[6];
        BeginInvoke(new Action(() => preset.SelectedIndex = 0));
    }

    void UpdateLabels()
    {
        var c = Cur;
        bool url = c != null && c.Protocol == "url";
        portLabel.Text = "Порт";
        port.Enabled = c != null && !url;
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
        add.Enabled = range.Enabled = Cameras.Count < Config.MaxCameras;
        up.Enabled = i > 0; down.Enabled = i >= 0 && i < Cameras.Count - 1;
        remove.Enabled = i >= 0;
    }

    void RefreshItem(int i)
    {
        if (i < 0 || i >= Cameras.Count) return;
        string text = Cameras[i].ToString();
        if ((string)list.Items[i] == text) return;
        // Заміна рядка в ListBox на мить знімає виділення. Без захисту форма перечитувала поля посеред набору:
        // поля ставали неактивними, курсор перескакував, а введене губилося.
        bool was = loading; loading = true;
        try { list.Items[i] = text; if (list.SelectedIndex != i) list.SelectedIndex = i; }
        finally { loading = was; }
    }

    Camera Template()
    {
        // Нова камера бере логін, пароль і протокол з вибраної — зазвичай вони однакові.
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
        var c = Template(); c.Name = NextName();
        Cameras.Add(c); list.Items.Add(c.ToString());
        list.SelectedIndex = Cameras.Count - 1;
        host.Focus();
    }

    void AddRange()
    {
        var t = Template();
        using (var f = new RangeForm(t.User, t.Password))
        {
            if (f.ShowDialog(this) != DialogResult.OK) return;
            var added = new List<Camera>();
            int skipped = 0;
            foreach (var ip in f.Hosts)
            {
                if (Cameras.Exists(x => string.Equals(x.Host, ip, StringComparison.OrdinalIgnoreCase))) continue;
                if (Cameras.Count >= Config.MaxCameras) { skipped++; continue; }
                var c = Template(); c.Name = NextName(); c.Host = ip; c.User = f.User; c.Password = f.Password;
                Cameras.Add(c); list.Items.Add(c.ToString()); added.Add(c);
            }
            if (added.Count > 0) list.SelectedIndex = Cameras.IndexOf(added[0]);
            if (skipped > 0) MessageBox.Show(this, "Додано лише " + added.Count + " камер: більше " + Config.MaxCameras + " не вміщується.", Text);
            if (f.AutoDetect && added.Count > 0) Detect(added);
            UpdateButtons();
        }
    }

    void RemoveCamera()
    {
        int i = list.SelectedIndex; if (i < 0) return;
        Cameras.RemoveAt(i); list.Items.RemoveAt(i);
        if (Cameras.Count > 0) list.SelectedIndex = Math.Min(i, Cameras.Count - 1); else LoadFields();
    }

    void MoveCamera(int by)
    {
        int i = list.SelectedIndex, j = i + by;
        if (i < 0 || j < 0 || j >= Cameras.Count) return;
        var c = Cameras[i]; Cameras.RemoveAt(i); Cameras.Insert(j, c);
        loading = true; list.Items.RemoveAt(i); list.Items.Insert(j, c.ToString()); loading = false;
        list.SelectedIndex = j;
    }

    // Автовизначення у фоні: по черзі для кожної камери. Знахідки переносяться в налаштування камери.
    void Detect(List<Camera> cams) { Detect(cams, false); }

    // onvifOnly: лише опитати вказаний ONVIF-порт (кнопка «Опитати ONVIF»).
    void Detect(List<Camera> cams, bool onvifOnly)
    {
        foreach (var c in cams) { detecting.Add(c); notes[c] = "Очікує перевірки…"; }
        if (Cur != null && cams.Contains(Cur)) { detect.Enabled = false; onvifQuery.Enabled = false; status.Text = notes[Cur]; }
        var t = new Thread(() =>
        {
            foreach (var c in cams)
            {
                Camera probe = null;
                Invoke2(() => { notes[c] = (onvifOnly ? "Опитую ONVIF " : "Перевіряю ") + c.Host + "…"; probe = c.Clone(); ShowNote(c); });
                if (probe == null) return;
                string result;
                try { result = onvifOnly ? Detector.FromOnvif(probe) : Detector.Run(probe); }
                catch (Exception ex) { result = "Помилка: " + ex.Message; }
                Invoke2(() =>
                {
                    detecting.Remove(c);
                    notes[c] = result;
                    // Користувач міг змінити адресу чи логін, поки йшла перевірка, — тоді результат не застосовуємо.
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

    void ShowNote(Camera c) { if (c == Cur) status.Text = notes[c]; }

    void Invoke2(Action a)
    {
        try { if (!IsDisposed && IsHandleCreated) Invoke(a); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    void Accept()
    {
        for (int i = 0; i < Cameras.Count; i++)
        {
            var c = Cameras[i];
            if (c.Host.Length == 0 && c.Protocol != "url" || c.Protocol == "url" && c.Main.Length == 0)
            {
                list.SelectedIndex = i;
                MessageBox.Show(this, "У камери «" + c.Name + "» не вказано адресу.", Text);
                return;
            }
            if (c.Name.Length == 0) c.Name = "Камера " + (i + 1);
        }
        DialogResult = DialogResult.OK;
    }
}

// Додавання кількох камер одразу: діапазон адрес і спільний логін/пароль.
class RangeForm : Form
{
    public List<string> Hosts;
    public string User { get { return user.Text.Trim(); } }
    public string Password { get { return pass.Text; } }
    public bool AutoDetect { get { return auto.Checked; } }
    readonly TextBox range, user, pass;
    readonly CheckBox auto;

    public RangeForm(string defUser, string defPass)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Додати камери за адресами"; Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12), Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        range = new TextBox { Dock = DockStyle.Fill, Text = "192.168.1.10-20" };
        user = new TextBox { Dock = DockStyle.Fill, Text = defUser };
        pass = new TextBox { Dock = DockStyle.Fill, Text = defPass, UseSystemPasswordChar = true };
        auto = new CheckBox { Text = "Визначити протокол і потоки автоматично", Checked = true, AutoSize = true };
        var hint = new Label { Text = "Наприклад: 192.168.1.10-13\nабо 192.168.1.10-192.168.1.13\nабо кілька адрес через кому", AutoSize = true, ForeColor = Color.DimGray };
        AddRow(t, "Адреси", range); AddRow(t, "", hint); AddRow(t, "Логін", user); AddRow(t, "Пароль", pass); AddRow(t, "", auto);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        var cancel = new Button { Text = "Скасувати", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "Додати", AutoSize = true };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        t.Controls.Add(buttons, 0, t.RowCount); t.SetColumnSpan(buttons, 2); t.RowCount++;
        Controls.Add(t);
        AcceptButton = ok; CancelButton = cancel;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        ResumeLayout(false); PerformLayout();
        ok.Click += (s, e) =>
        {
            string err; Hosts = IpRange.Parse(range.Text, out err);
            if (err != null) { MessageBox.Show(this, err, Text); return; }
            DialogResult = DialogResult.OK;
        };
        Shown += (s, e) => { range.Focus(); range.SelectAll(); };
    }

    static void AddRow(TableLayoutPanel t, string label, Control c)
    {
        int r = t.RowCount++;
        t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 6) }, 0, r);
        c.Margin = new Padding(0, 4, 0, 4);
        t.Controls.Add(c, 1, r);
    }
}
