// Точка входу кросплатформної версії: налаштування, libvlc, вікно.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

static class Program
{
    public static Config Cfg;
    public static IntPtr Vlc;
    public static string VlcError;

    [STAThread]
    public static int Main(string[] args)
    {
        Cfg = Config.Load(args.Length > 0 ? args[0] : AppPaths.ConfigFile);
        if (Cfg.NeedsSave) { try { Cfg.Save(); } catch { } }
        string logDir = Path.GetDirectoryName(Path.GetFullPath(Cfg.Path));
        EventWatcher.LogPath = Path.Combine(logDir, "events.log");
        LiveLog.Path = Path.Combine(logDir, "live.log");
        TapoClient.LogPath = TapoStream.LogPath = Path.Combine(logDir, "playback.log");
        TapoClient.AuthStatePath = Path.Combine(logDir, "tapo-access.txt");
        VlcInit.Start();
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new MacOSPlatformOptions { ShowInDock = true })
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}

// Де лежать налаштування: у Windows — поруч із програмою (як у попередній версії),
// у macOS — у ~/Library/Application Support/CctvViewer (усередину .app писати не можна), у Linux — у ~/.config/CctvViewer.
static class AppPaths
{
    public static string DataDir
    {
        get
        {
            if (OperatingSystem.IsMacOS())
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "CctvViewer");
                Directory.CreateDirectory(d);
                return d;
            }
            if (OperatingSystem.IsLinux())
            {
                var d = Path.Combine(LinuxConfigHome, "CctvViewer");
                Directory.CreateDirectory(d);
                return d;
            }
            return AppContext.BaseDirectory;
        }
    }
    public static string LinuxConfigHome
    {
        get
        {
            var x = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            return string.IsNullOrEmpty(x) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config") : x;
        }
    }
    public static string ConfigFile { get { return Path.Combine(DataDir, "cameras.ini"); } }
}

class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
        Name = AppInfo.Name;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            if (Program.Vlc == IntPtr.Zero)
            {
                var w = new MessageWindow(AppInfo.Name, Program.VlcError ?? "Не вдалося запустити VLC.");
                d.MainWindow = w;
            }
            else d.MainWindow = new MainWindow(Program.Cfg, Program.Vlc);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

// Пошук і запуск libvlc. Відео декодує VLC, малює — наша програма (кадри в пам'ять), тож написи й кнопки
// можна класти поверх відео однаково у Windows і macOS.
static class VlcInit
{
    static string libDir;

    public static void Start()
    {
        try
        {
            libDir = FindLib();
            if (libDir == null)
            {
                Program.VlcError = OperatingSystem.IsWindows()
                    ? "Не знайдено VLC (64-біт). Встановіть VLC 3.x з videolan.org."
                    : OperatingSystem.IsLinux()
                    ? "Не знайдено бібліотеку VLC (libvlc.so.5). Встановіть VLC із пакетів системи:\n\nUbuntu, Debian, Mint:  sudo apt install vlc\nFedora (з RPM Fusion):  sudo dnf install vlc\nArch, Manjaro:  sudo pacman -S vlc\nopenSUSE:  sudo zypper install vlc\n\nVLC зі Snap чи Flatpak не підходить: йому потрібна бібліотека в системі."
                    : "Не знайдено бібліотеку VLC усередині програми.";
                return;
            }
            NativeLibrary.SetDllImportResolver(typeof(LibVlc).Assembly, (name, asm, path) =>
            {
                if (name != "libvlc") return IntPtr.Zero;
                return NativeLibrary.Load(Path.Combine(libDir, OperatingSystem.IsWindows() ? "libvlc.dll" : OperatingSystem.IsLinux() ? "libvlc.so.5" : "libvlc.dylib"));
            });
            if (OperatingSystem.IsWindows()) LibVlc.SetDllDirectory(libDir); // libvlccore.dll поруч
            else if (OperatingSystem.IsLinux()) { } // системний VLC сам знаходить libvlccore і модулі
            else
            {
                // У macOS libvlc шукає модулі за змінною середовища.
                string plugins = Path.Combine(libDir, "vlc", "plugins");
                if (Directory.Exists(plugins)) Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", plugins);
                // libvlccore лежить поруч; завантажуємо явно, щоб libvlc її знайшов.
                string core = Path.Combine(libDir, "libvlccore.dylib");
                if (File.Exists(core)) NativeLibrary.Load(core);
            }
            Program.Vlc = LibVlc.libvlc_new(5, new[] { "--no-osd", "--no-video-title-show", "--no-snapshot-preview", "--snapshot-format=jpg", "--quiet" });
            if (Program.Vlc == IntPtr.Zero) Program.VlcError = "Не вдалося запустити libvlc.";
        }
        catch (Exception ex) { Program.VlcError = "Не вдалося запустити VLC: " + ex.Message; }
    }

    static string FindLib()
    {
        string dir = AppContext.BaseDirectory;
        if (OperatingSystem.IsWindows())
        {
            foreach (var d in new[] { dir, Path.Combine(dir, "vlc"), Path.Combine(dir, "..", "bin", "vlc"), @"C:\Program Files\VideoLAN\VLC" })
                if (File.Exists(Path.Combine(d, "libvlc.dll"))) return Path.GetFullPath(d);
            return null;
        }
        if (OperatingSystem.IsLinux())
        {
            // VLC із пакетів дистрибутива (apt, dnf, pacman, zypper).
            foreach (var d in new[] { Path.Combine(dir, "lib"), "/usr/lib/x86_64-linux-gnu", "/usr/lib/aarch64-linux-gnu", "/usr/lib64", "/usr/lib", "/usr/local/lib", "/lib/x86_64-linux-gnu", "/lib/aarch64-linux-gnu" })
                if (File.Exists(Path.Combine(d, "libvlc.so.5"))) return d;
            return null;
        }
        string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        foreach (var d in new[] { Path.Combine(dir, "libvlc", rid, "lib"), Path.Combine(dir, "lib"), "/Applications/VLC.app/Contents/MacOS/lib" })
            if (File.Exists(Path.Combine(d, "libvlc.dylib"))) return d;
        return null;
    }
}
