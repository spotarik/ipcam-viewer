// Дрібні елементи інтерфейсу: круглі кнопки-значки, джойстик повороту, просте вікно-повідомлення, системні дії.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

enum IconKind { Fullscreen, Mute, Ptz, Settings, Snapshot }

class IconButton : Control
{
    public readonly IconKind Kind;
    public bool On; // Fullscreen: увімкнено; Mute: звук вимкнено; Ptz: джойстик відкритий
    bool hover;
    public event EventHandler Click;
    static readonly Color Back = Color.FromRgb(24, 24, 24);

    public IconButton(IconKind kind, string tip)
    {
        Kind = kind; Width = 40; Height = 40;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, tip);
    }
    public void SetOn(bool on) { if (On != on) { On = on; InvalidateVisual(); } }
    protected override void OnPointerEntered(PointerEventArgs e) { hover = true; InvalidateVisual(); base.OnPointerEntered(e); }
    protected override void OnPointerExited(PointerEventArgs e) { hover = false; InvalidateVisual(); base.OnPointerExited(e); }
    protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); e.Handled = true; }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Handled = true;
        if (e.InitialPressMouseButton == MouseButton.Left && new Rect(Bounds.Size).Contains(e.GetPosition(this)) && Click != null) Click(this, EventArgs.Empty);
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height;
        bool active = Kind == IconKind.Ptz && On;
        var bg = hover ? Color.FromRgb(60, 60, 60) : active ? Color.FromRgb(45, 45, 45) : Back;
        g.DrawRectangle(new SolidColorBrush(bg, 0.92), null, new Rect(0, 0, w, h), 8, 8);
        var pen = new Pen(Brushes.White, 2) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var fill = Brushes.White;
        if (Kind == IconKind.Fullscreen)
        {
            double m = 11, L = 7;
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
            foreach (var p in c) g.DrawGeometry(null, pen, Poly(p, false));
        }
        else if (Kind == IconKind.Mute)
        {
            g.DrawGeometry(fill, null, Poly(new[] { new Point(10, 16), new Point(15, 16), new Point(21, 10), new Point(21, 30), new Point(15, 24), new Point(10, 24) }, true));
            if (On) { g.DrawLine(pen, new Point(25, 15), new Point(32, 25)); g.DrawLine(pen, new Point(32, 15), new Point(25, 25)); }
            else
            {
                g.DrawGeometry(null, pen, Arc(new Point(23, 20), 4, 6));
                g.DrawGeometry(null, pen, Arc(new Point(25, 20), 7, 10));
            }
        }
        else if (Kind == IconKind.Snapshot)
        {
            g.DrawGeometry(null, pen, Poly(new[] { new Point(9, 15), new Point(15, 15), new Point(17, 11), new Point(23, 11), new Point(25, 15), new Point(31, 15), new Point(31, 29), new Point(9, 29) }, true));
            g.DrawEllipse(null, pen, new Point(20, 22), 5, 5);
        }
        else if (Kind == IconKind.Settings)
        {
            double cx = w / 2, cy = h / 2;
            var pts = new Point[32];
            for (int i = 0; i < 32; i++)
            {
                double a = (i - 1.5) * Math.PI / 16, r = (i / 2) % 2 == 0 ? 12.5 : 9.5;
                pts[i] = new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
            }
            g.DrawGeometry(fill, null, Poly(pts, true));
            g.DrawEllipse(new SolidColorBrush(bg), null, new Point(cx, cy), 4.5, 4.5);
        }
        else
        {
            g.DrawEllipse(null, pen, new Point(20, 20), 5, 5);
            g.DrawGeometry(fill, null, Poly(new[] { new Point(20, 6), new Point(16, 11), new Point(24, 11) }, true));
            g.DrawGeometry(fill, null, Poly(new[] { new Point(20, 34), new Point(16, 29), new Point(24, 29) }, true));
            g.DrawGeometry(fill, null, Poly(new[] { new Point(6, 20), new Point(11, 16), new Point(11, 24) }, true));
            g.DrawGeometry(fill, null, Poly(new[] { new Point(34, 20), new Point(29, 16), new Point(29, 24) }, true));
        }
    }

    public static Geometry Poly(Point[] pts, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], closed);
            for (int i = 1; i < pts.Length; i++) c.LineTo(pts[i]);
            c.EndFigure(closed);
        }
        return g;
    }

    // Дуга динаміка: праворуч від центру, висота 2·ry.
    static Geometry Arc(Point c, double rx, double ry)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X + rx * Math.Cos(-0.95), c.Y + ry * Math.Sin(-0.95)), false);
            x.ArcTo(new Point(c.X + rx * Math.Cos(0.95), c.Y + ry * Math.Sin(0.95)), new Size(rx, ry), 0, false, SweepDirection.Clockwise);
            x.EndFigure(false);
        }
        return g;
    }
}

// Джойстик повороту: натисни й тримай, напрямок і швидкість — від центру до курсора.
class Joystick : Control
{
    public Ptz Ptz;
    bool pressed;
    Point knob; // -1..1
    DateTime lastSend = DateTime.MinValue;

    public Joystick() { Width = 170; Height = 170; IsVisible = false; Cursor = new Cursor(StandardCursorType.Hand); }

    Point Vec(Point p)
    {
        double r = Bounds.Width / 2 - 14, cx = Bounds.Width / 2, cy = Bounds.Height / 2;
        double x = (p.X - cx) / r, y = (p.Y - cy) / r, len = Math.Sqrt(x * x + y * y);
        if (len > 1) { x /= len; y /= len; }
        return new Point(x, y);
    }

    void Send(bool force)
    {
        if (Ptz == null) return;
        if (!force && (DateTime.Now - lastSend).TotalMilliseconds < 150) return;
        lastSend = DateTime.Now;
        double sx = Math.Sign(knob.X) * Math.Min(1, knob.X * knob.X * 1.2 + 0.15);
        double sy = Math.Sign(-knob.Y) * Math.Min(1, knob.Y * knob.Y * 1.2 + 0.15);
        if (Math.Abs(knob.X) < 0.2) sx = 0;
        if (Math.Abs(knob.Y) < 0.2) sy = 0;
        Ptz.Move(sx, sy);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e); e.Handled = true;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        pressed = true; knob = Vec(e.GetPosition(this)); Send(true); InvalidateVisual();
        e.Pointer.Capture(this);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!pressed) return;
        knob = Vec(e.GetPosition(this)); Send(false); InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); e.Handled = true; e.Pointer.Capture(null); Release(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); Release(); }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); e.Handled = true; }

    public void Release()
    {
        if (!pressed) return;
        pressed = false; knob = new Point();
        if (Ptz != null) Ptz.Stop();
        InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        double cx = Bounds.Width / 2, cy = Bounds.Height / 2, r = Bounds.Width / 2 - 2;
        g.DrawEllipse(new SolidColorBrush(Color.FromRgb(24, 24, 24), 0.92), new Pen(new SolidColorBrush(Color.FromRgb(90, 90, 90)), 1.5), new Point(cx, cy), r, r);
        var a = new SolidColorBrush(Color.FromRgb(200, 200, 200));
        double d = r - 14, s = 8;
        g.DrawGeometry(a, null, IconButton.Poly(new[] { new Point(cx, cy - d - s), new Point(cx - s, cy - d + s / 2), new Point(cx + s, cy - d + s / 2) }, true));
        g.DrawGeometry(a, null, IconButton.Poly(new[] { new Point(cx, cy + d + s), new Point(cx - s, cy + d - s / 2), new Point(cx + s, cy + d - s / 2) }, true));
        g.DrawGeometry(a, null, IconButton.Poly(new[] { new Point(cx - d - s, cy), new Point(cx - d + s / 2, cy - s), new Point(cx - d + s / 2, cy + s) }, true));
        g.DrawGeometry(a, null, IconButton.Poly(new[] { new Point(cx + d + s, cy), new Point(cx + d - s / 2, cy - s), new Point(cx + d - s / 2, cy + s) }, true));
        double kr = 22, kx = cx + knob.X * (r - 14 - kr / 2), ky = cy + knob.Y * (r - 14 - kr / 2);
        g.DrawEllipse(new SolidColorBrush(pressed ? Color.FromRgb(255, 60, 60) : Color.FromRgb(120, 120, 120)), null, new Point(kx, ky), kr, kr);
        if (Ptz != null && Ptz.LastError != null)
        {
            var ft = new FormattedText("немає зв'язку з PTZ", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Orange);
            g.DrawText(ft, new Point(cx - ft.Width / 2, Bounds.Height - 22));
        }
    }
}

// Просте вікно з повідомленням і кнопками (замість MessageBox).
class MessageWindow : Window
{
    public string Result;

    public MessageWindow(string title, string text, params string[] buttons)
    {
        Title = title; SizeToContent = SizeToContent.WidthAndHeight; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (buttons.Length == 0) buttons = new[] { "OK" };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 16, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        for (int i = 0; i < buttons.Length; i++)
        {
            string b = buttons[i];
            var btn = new Button { Content = b, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            btn.Click += (s, e) => { Result = b; Close(b); };
            row.Children.Add(btn);
        }
        panel.Children.Add(row);
        Content = panel;
    }

    public static Task<string> Show(Window owner, string text, params string[] buttons)
    {
        var w = new MessageWindow(AppInfo.Name, text, buttons);
        if (owner == null) { w.Show(); return Task.FromResult<string>(null); }
        return w.ShowDialog<string>(owner);
    }
}

static class Shell
{
    // Відкрити папку (і виділити файл, якщо вказано) у Провіднику чи Finder.
    public static void Reveal(string folder, string file)
    {
        try
        {
            Directory.CreateDirectory(folder);
            if (OperatingSystem.IsMacOS())
            {
                if (file != null && File.Exists(file)) Process.Start("open", new[] { "-R", file });
                else Process.Start("open", new[] { folder });
            }
            else if (OperatingSystem.IsWindows())
            {
                if (file != null && File.Exists(file)) Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            else Process.Start("xdg-open", new[] { folder });
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { url });
            else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else Process.Start("xdg-open", new[] { url });
        }
        catch { }
    }

    public static void OpenFile(string file)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { "-t", file });
            else if (OperatingSystem.IsWindows()) Process.Start("notepad.exe", "\"" + file + "\"");
            else Process.Start("xdg-open", new[] { file });
        }
        catch { }
    }

    // Системне сповіщення. macOS — через «osascript» (є в кожній системі). У Windows сповіщення показує саме вікно програми.
    public static void Notify(string title, string text)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var psi = new ProcessStartInfo("osascript") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add("display notification " + Q(text) + " with title " + Q(title) + " sound name \"Glass\"");
            Process.Start(psi);
        }
        catch { }
    }

    static string Q(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
}
