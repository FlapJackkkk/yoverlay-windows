using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace YOverlay;

// Double-clicking the downloaded YOverlay.exe installs it: the exe copies itself to
// %LOCALAPPDATA%\YOverlay, adds itself to startup and launches that copy. Running a newer
// exe the same way replaces the installed one. Only one copy may run at a time.
static class Program
{
    const string MutexName = @"Local\YOverlay.Instance";
    public const string ShowEventName = @"Local\YOverlay.Show";
    public const string QuitEventName = @"Local\YOverlay.Quit";

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        string self = Environment.ProcessPath ?? Application.ExecutablePath;
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(Paths.InstalledExe), StringComparison.OrdinalIgnoreCase))
        {
            Install(self);
            return;
        }

        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first && !Acquire(mutex, 3000))
        {
            // Already running: show that one instead of starting a second.
            Signal(ShowEventName);
            return;
        }
        Application.Run(new MainForm());
    }

    // An old copy being replaced can take a moment to exit, so wait for it.
    static bool Acquire(Mutex mutex, int milliseconds)
    {
        try { return mutex.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; }
    }

    static void Install(string self)
    {
        // Ask a running copy to quit, then wait until it has.
        Signal(QuitEventName);
        using (var mutex = new Mutex(false, MutexName))
        {
            if (Acquire(mutex, 8000)) mutex.ReleaseMutex();
        }
        try
        {
            Directory.CreateDirectory(Paths.InstallDir);
            // Copy just the file's contents (a plain new file), rather than File.Copy plus deleting
            // the downloaded-file mark afterwards, which antivirus treats as suspicious.
            using (var source = File.OpenRead(self))
            using (var target = File.Create(Paths.InstalledExe))
                source.CopyTo(target);
        }
        catch (Exception e)
        {
            MessageBox.Show("YOverlay couldn't install:\n\n" + e.Message, "YOverlay", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        StartupEntry.Set(AppSettings.Load().StartAtLogin);
        Process.Start(new ProcessStartInfo(Paths.InstalledExe) { UseShellExecute = true });
        MessageBox.Show(
            "YOverlay is installed and running.\n\n" +
            "Ctrl+Shift+Y opens and hides it (Esc hides it too).\n" +
            "Ctrl+Alt+Y takes a screenshot and puts it in the AI chat.\n\n" +
            "It starts by itself when you sign in to Windows. Its icon in the taskbar corner (^) has more options.",
            "YOverlay installed", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static void Signal(string name)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name);
            handle.Set();
        }
        catch { }
    }
}

static class Paths
{
    public static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YOverlay");
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YOverlay");
    public static string InstalledExe => Path.Combine(InstallDir, "YOverlay.exe");
    public static string WebData => Path.Combine(InstallDir, "WebView2");
    public static string Notes => Path.Combine(Data, "notes.txt");
}

static class StartupEntry
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue("YOverlay", "\"" + Paths.InstalledExe + "\"");
            else key.DeleteValue("YOverlay", false);
        }
        catch { }
    }
}

sealed class AppSettings
{
    public int HotKey { get; set; }
    public int Opacity { get; set; } = 100;
    public bool HideFromCapture { get; set; } = true;
    public float NotesFontSize { get; set; } = 11f;
    public string HomePage { get; set; } = "https://www.google.com";
    public bool StartAtLogin { get; set; } = true;
    public string Tab { get; set; } = "Notes";
    public string LastAI { get; set; } = "Claude";
    public int[]? Bounds { get; set; }

    static string FilePath => Path.Combine(Paths.Data, "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings(); }
        catch { return new AppSettings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}
