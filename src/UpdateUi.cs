// Оновлення у Windows: питання «оновити?», завантаження з поступом, запуск встановлення і перезапуск програми.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

static class UpdateUi
{
    const string Asset = "CctvViewer-Setup.exe";
    static bool busy, askedThisSession;
    // Головне вікно (його закриваємо перед встановленням) і чи йде запис.
    public static Form Main;
    public static Func<bool> Recording = () => false;

    // Тиха перевірка (при запуску і раз на 12 годин) або кнопкою в налаштуваннях (manual: показати й «оновлень немає»).
    public static void Check(Form owner, bool manual)
    {
        var recording = Recording;
        if (busy) return;
        if (!Updater.Enabled)
        {
            if (manual) MessageBox.Show(owner, "Версія " + AppInfo.Version + ".\n\nАвтооновлення в цій збірці вимкнене (не вказано репозиторій GitHub).", AppInfo.Name);
            return;
        }
        busy = true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            UpdateInfo u = null; string error = null;
            try { u = Updater.Check(Asset); }
            catch (Exception ex) { error = ex.Message; }
            try
            {
                owner.BeginInvoke(new Action(() =>
                {
                    busy = false;
                    if (error != null) { if (manual) MessageBox.Show(owner, "Не вдалося перевірити оновлення:\n" + error, AppInfo.Name); return; }
                    if (u == null) { if (manual) MessageBox.Show(owner, "У вас найновіша версія (" + AppInfo.Version + ").", AppInfo.Name); return; }
                    if (!manual && askedThisSession) return;
                    askedThisSession = true;
                    Offer(owner, u, recording);
                }));
            }
            catch (InvalidOperationException) { busy = false; }
        });
    }

    static void Offer(Form owner, UpdateInfo u, Func<bool> recording)
    {
        string notes = Updater.ShortNotes(u, 700);
        string text = "Доступна нова версія " + u.Version + " (у вас " + AppInfo.Version + ")." + (notes.Length > 0 ? "\n\n" + notes : "") +
            "\n\nОновити зараз? Програма закриється приблизно на хвилину і відкриється знову. Налаштування камер збережуться.";
        if (recording()) text += "\n\nУвага: іде запис із камер — він зупиниться (уже записане збережеться).";
        if (MessageBox.Show(owner, text, AppInfo.Name + ": оновлення", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        if (string.IsNullOrEmpty(u.AssetUrl))
        {
            MessageBox.Show(owner, "У випуску немає інсталятора. Відкрию сторінку випуску.", AppInfo.Name);
            try { Process.Start(u.PageUrl.Length > 0 ? u.PageUrl : AppInfo.ReleasesPage); } catch { }
            return;
        }
        new DownloadForm(owner, u).Show(owner);
    }

    class DownloadForm : Form
    {
        readonly ProgressBar bar = new ProgressBar { Width = 360, Maximum = 1000 };
        readonly Label label = new Label { AutoSize = true, Text = "Завантаження оновлення…" };
        volatile bool cancelled;

        public DownloadForm(Form owner, UpdateInfo u)
        {
            Text = AppInfo.Name + ": оновлення до " + u.Version; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(14);
            var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
            var cancel = new Button { Text = "Скасувати", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
            t.Controls.Add(label); t.Controls.Add(bar); t.Controls.Add(cancel);
            Controls.Add(t);
            cancel.Click += (s, e) => { cancelled = true; Close(); };
            busy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string file = null, error = null;
                try
                {
                    file = Updater.Download(u, (got, total) =>
                    {
                        if (cancelled) throw new OperationCanceledException();
                        if (total > 0) try { BeginInvoke(new Action(() => { bar.Value = (int)Math.Min(1000, got * 1000 / total); label.Text = "Завантаження оновлення… " + got / (1 << 20) + " з " + total / (1 << 20) + " МБ"; })); } catch (InvalidOperationException) { }
                    });
                }
                catch (OperationCanceledException) { busy = false; return; }
                catch (Exception ex) { error = ex.Message; }
                try { BeginInvoke(new Action(() => Done(owner, file, error))); } catch (InvalidOperationException) { busy = false; }
            });
        }

        void Done(Form owner, string file, string error)
        {
            busy = false;
            if (cancelled) return;
            Close();
            if (error != null) { MessageBox.Show(owner, "Не вдалося завантажити оновлення:\n" + error, AppInfo.Name); return; }
            try
            {
                // Інсталятор лише розпаковуємо (/T /C), а встановлення запускаємо самі — без запитань і з перезапуском програми.
                string dir = Path.Combine(Path.GetDirectoryName(file), "setup");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                var x = Process.Start(new ProcessStartInfo(file, "/Q /T:\"" + dir + "\" /C") { UseShellExecute = false });
                x.WaitForExit(120000);
                string ps1 = Path.Combine(dir, "install.ps1");
                if (!File.Exists(ps1)) throw new IOException("інсталятор не розпакувався");
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                Process.Start(new ProcessStartInfo(ps, "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps1 + "\" -Update -WaitPid " + Process.GetCurrentProcess().Id)
                    { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
            }
            catch (Exception ex) { MessageBox.Show(owner, "Не вдалося запустити оновлення:\n" + ex.Message, AppInfo.Name); return; }
            // Записи дописуються, камери відключаються; інсталятор дочекається виходу програми.
            var main = Main ?? owner;
            if (owner != main) owner.Close(); // вікно налаштувань
            main.BeginInvoke(new Action(main.Close));
        }
    }
}
