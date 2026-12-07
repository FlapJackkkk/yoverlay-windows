using System.Diagnostics;
using System.Drawing.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace YOverlay;

enum Tab { Notes, Gemini, Claude, ChatGPT, Copilot, Browser }

// The overlay: a borderless always-on-top window toggled by a global shortcut, hidden from
// screen capture, with Notes, an AI dropdown (Gemini / Claude / ChatGPT / Copilot as the real sites,
// using your own logins), a mini browser and settings. Ctrl+Alt+Y screenshots into the AI tab.
sealed class MainForm : Form
{
    static readonly Tab[] AITabs = { Tab.Gemini, Tab.Claude, Tab.ChatGPT, Tab.Copilot };
    static readonly Dictionary<Tab, string> Urls = new()
    {
        [Tab.Gemini] = "https://gemini.google.com/app",
        [Tab.Claude] = "https://claude.ai/new",
        [Tab.ChatGPT] = "https://chatgpt.com/",
        [Tab.Copilot] = "https://copilot.microsoft.com/",
    };
    static readonly string[] LoginHosts = { "google.com", "claude.ai", "anthropic.com", "apple.com", "chatgpt.com", "openai.com", "microsoft.com", "live.com", "microsoftonline.com" };

    // Plain Ctrl+Y is Redo in most Windows apps, so every choice adds another modifier.
    public static readonly (string Name, uint Mods, Keys Key)[] HotKeyChoices =
    {
        ("Ctrl+Shift+Y", Native.MOD_CONTROL | Native.MOD_SHIFT, Keys.Y),
        ("Alt+Shift+Y", Native.MOD_ALT | Native.MOD_SHIFT, Keys.Y),
        ("Ctrl+Alt+Space", Native.MOD_CONTROL | Native.MOD_ALT, Keys.Space),
    };
    const int ToggleId = 1, EscapeId = 2, ScreenshotId = 3, SnipEscapeId = 4;

    static readonly Color Back = Color.FromArgb(30, 31, 36);
    static readonly Color Bar = Color.FromArgb(42, 43, 50);
    static readonly Color Raised = Color.FromArgb(56, 58, 66);
    static readonly Color Accent = Color.FromArgb(64, 132, 255);
    static readonly Color Fg = Color.FromArgb(236, 237, 240);
    static readonly Color Muted = Color.FromArgb(160, 163, 172);

    readonly AppSettings settings = AppSettings.Load();
    readonly Panel topBar = new() { Dock = DockStyle.Top, Height = 44, BackColor = Bar };
    readonly Label notice = new() { Dock = DockStyle.Top, Height = 0, BackColor = Accent, ForeColor = Color.White, Padding = new Padding(12, 8, 12, 8), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Visible = false };
    readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = Back };
    readonly TextBox notes = new() { Multiline = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Back, ForeColor = Fg, ScrollBars = ScrollBars.Vertical, AcceptsTab = true };
    readonly Panel notesBox = new() { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), BackColor = Back };
    readonly Panel settingsBox = new() { Dock = DockStyle.Fill, BackColor = Back, AutoScroll = true };
    readonly Dictionary<Tab, Panel> tabViews = new();
    readonly Dictionary<Tab, WebView2> webViews = new();
    readonly HashSet<Tab> loaded = new();
    readonly Dictionary<Tab, Button> tabButtons = new();
    readonly ContextMenuStrip aiMenu = new();
    readonly NotifyIcon tray = new();
    readonly System.Windows.Forms.Timer saveNotes = new() { Interval = 500 };
    readonly System.Windows.Forms.Timer noticeTimer = new();
    Button gearButton = null!;
    Button aiButton = null!;
    TextBox address = null!;
    Button backButton = null!, forwardButton = null!;
    Task<CoreWebView2Environment>? environment;
    Tab current = Tab.Notes;
    bool showingSettings;
    bool paused;
    bool capturing;
    bool snipReopen;
    bool firstShow = true;
    List<SnipForm> snipForms = new();
    Bitmap? snipShot;
    EventWaitHandle? showEvent, quitEvent;

    public MainForm()
    {
        Text = "YOverlay";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Bar;
        Padding = new Padding(5);   // a thin edge the mouse can resize from
        MinimumSize = new Size(420, 280);
        KeyPreview = true;
        Icon = MakeIcon();
        Opacity = Math.Clamp(settings.Opacity, 30, 100) / 100.0;

        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Size = new Size(Math.Min(560, area.Width), Math.Min(720, area.Height));
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        if (settings.Bounds is { Length: 4 } b && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(b[0], b[1], b[2], b[3]))))
            Bounds = new Rectangle(b[0], b[1], Math.Max(b[2], 420), Math.Max(b[3], 280));

        BuildTopBar();
        BuildNotes();
        BuildSettings();
        BuildTray();
        Controls.Add(content);
        Controls.Add(notice);
        Controls.Add(topBar);
        content.BringToFront();

        saveNotes.Tick += (_, _) => { saveNotes.Stop(); SaveNotes(); };
        noticeTimer.Tick += (_, _) => { noticeTimer.Stop(); notice.Visible = false; };
        ResizeEnd += (_, _) => SaveBounds();
        FormClosing += (_, _) => { SaveNotes(); SaveBounds(); tray.Visible = false; };

        Select(Enum.TryParse(settings.Tab, out Tab saved) ? saved : Tab.Notes);
    }

    // Starts hidden: Application.Run would otherwise show the window at launch.
    protected override void SetVisibleCore(bool value)
    {
        if (firstShow)
        {
            firstShow = false;
            CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;   // keeps it out of Alt+Tab
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.RoundCorners(Handle);
        ApplyCaptureSetting();
        RegisterHotKeys();
        ListenForOtherCopies();
        // If a shortcut couldn't be registered at sign-in, keep trying.
        var retry = new System.Windows.Forms.Timer { Interval = 5000 };
        retry.Tick += (_, _) => RegisterHotKeys();
        retry.Start();
    }

    void ApplyCaptureSetting()
    {
        if (IsHandleCreated)
            Native.SetWindowDisplayAffinity(Handle, settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    // MARK: Show / hide

    void ShowOverlay()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        Native.SetForegroundWindow(Handle);
        Native.RegisterHotKey(Handle, EscapeId, Native.MOD_NOREPEAT, (uint)Keys.Escape);
        FocusCurrent();
    }

    void HideOverlay()
    {
        Native.UnregisterHotKey(Handle, EscapeId);
        Hide();
    }

    void Toggle()
    {
        if (Visible) HideOverlay(); else ShowOverlay();
    }

    // Another copy was started (double-click, Start menu) or a newer version is installing.
    void ListenForOtherCopies()
    {
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEventName);
        ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => BeginInvoke(() => { if (!Visible) ShowOverlay(); }), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) => BeginInvoke(Application.Exit), null, -1, false);
    }

    // MARK: Hotkeys

    bool toggleRegistered, screenshotRegistered, warnedHotKey;

    void RegisterHotKeys()
    {
        if (paused || !IsHandleCreated) return;
        var choice = HotKeyChoices[Math.Clamp(settings.HotKey, 0, HotKeyChoices.Length - 1)];
        if (!toggleRegistered)
        {
            toggleRegistered = Native.RegisterHotKey(Handle, ToggleId, choice.Mods | Native.MOD_NOREPEAT, (uint)choice.Key);
            if (!toggleRegistered && !warnedHotKey)
            {
                warnedHotKey = true;
                tray.ShowBalloonTip(8000, "YOverlay", $"{choice.Name} is being used by another app. Pick a different shortcut in YOverlay's settings.", ToolTipIcon.Warning);
            }
        }
        if (!screenshotRegistered)
            screenshotRegistered = Native.RegisterHotKey(Handle, ScreenshotId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, (uint)Keys.Y);
    }

    void UnregisterHotKeys()
    {
        Native.UnregisterHotKey(Handle, ToggleId);
        Native.UnregisterHotKey(Handle, ScreenshotId);
        toggleRegistered = screenshotRegistered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY)
        {
            switch (m.WParam.ToInt32())
            {
                case ToggleId: Toggle(); break;
                case EscapeId: HideOverlay(); break;
                case ScreenshotId: TakeScreenshot(); break;
                case SnipEscapeId: snipForms.FirstOrDefault()?.Finish(null); break;
            }
            return;
        }
        base.WndProc(ref m);
        // Borderless window: let the thin outer edge resize it.
        if (m.Msg == Native.WM_NCHITTEST && (int)m.Result == 1)
        {
            var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            const int edge = 6;
            bool left = p.X < edge, right = p.X >= ClientSize.Width - edge, top = p.Y < edge, bottom = p.Y >= ClientSize.Height - edge;
            if (top && left) m.Result = Native.HTTOPLEFT;
            else if (top && right) m.Result = Native.HTTOPRIGHT;
            else if (bottom && left) m.Result = Native.HTBOTTOMLEFT;
            else if (bottom && right) m.Result = Native.HTBOTTOMRIGHT;
            else if (left) m.Result = Native.HTLEFT;
            else if (right) m.Result = Native.HTRIGHT;
            else if (top) m.Result = Native.HTTOP;
            else if (bottom) m.Result = Native.HTBOTTOM;
        }
    }

    // MARK: Top bar

    void BuildTopBar()
    {
        var camera = BarButton("📷", "Screenshot to AI (Ctrl+Alt+Y)");
        camera.Click += (_, _) => TakeScreenshot();
        gearButton = BarButton("⚙", "Settings");
        gearButton.Click += (_, _) => ToggleSettings();

        tabButtons[Tab.Notes] = TabButton("Notes");
        aiButton = TabButton("AI ▾");
        tabButtons[Tab.Browser] = TabButton("Browser");
        tabButtons[Tab.Notes].Click += (_, _) => Select(Tab.Notes);
        tabButtons[Tab.Browser].Click += (_, _) => Select(Tab.Browser);
        aiButton.Click += (_, _) => aiMenu.Show(aiButton, new Point(0, aiButton.Height));

        foreach (var tab in AITabs)
        {
            var item = new ToolStripMenuItem(tab.ToString()) { Tag = tab };
            item.Click += (_, _) => Select(tab);
            aiMenu.Items.Add(item);
        }
        aiMenu.Opening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in aiMenu.Items) item.Checked = (Tab)item.Tag! == current;
        };

        topBar.Controls.AddRange(new Control[] { camera, tabButtons[Tab.Notes], aiButton, tabButtons[Tab.Browser], gearButton });
        topBar.Resize += (_, _) => LayoutTopBar(camera);
        LayoutTopBar(camera);

        // The empty parts of the bar drag the window.
        topBar.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Native.ReleaseCapture();
            Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, IntPtr.Zero);
            SaveBounds();
        };
    }

    void LayoutTopBar(Button camera)
    {
        int y = (topBar.Height - 30) / 2;
        camera.SetBounds(10, y, 36, 30);
        gearButton.SetBounds(topBar.Width - 46, y, 36, 30);
        var tabs = new[] { tabButtons[Tab.Notes], aiButton, tabButtons[Tab.Browser] };
        int width = 84, total = width * tabs.Length + 4 * (tabs.Length - 1);
        int x = (topBar.Width - total) / 2;
        foreach (var b in tabs) { b.SetBounds(x, y, width, 30); x += width + 4; }
    }

    Button BarButton(string text, string tip)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Raised, ForeColor = Fg, Font = new Font("Segoe UI Emoji", 11f), TabStop = false, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        new ToolTip().SetToolTip(b, tip);
        return b;
    }

    Button TabButton(string text)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Raised, ForeColor = Fg, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), TabStop = false, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    void UpdateTabButtons()
    {
        tabButtons[Tab.Notes].BackColor = !showingSettings && current == Tab.Notes ? Accent : Raised;
        aiButton.BackColor = !showingSettings && AITabs.Contains(current) ? Accent : Raised;
        tabButtons[Tab.Browser].BackColor = !showingSettings && current == Tab.Browser ? Accent : Raised;
        gearButton.BackColor = showingSettings ? Accent : Raised;
    }

    void ShowNotice(string text, int seconds = 10)
    {
        notice.Text = text;
        notice.Height = 52;
        notice.Visible = true;
        noticeTimer.Stop();
        noticeTimer.Interval = seconds * 1000;
        noticeTimer.Start();
    }

    // MARK: Tabs

    void Select(Tab tab)
    {
        current = tab;
        showingSettings = false;
        settings.Tab = tab.ToString();
        if (AITabs.Contains(tab)) settings.LastAI = tab.ToString();
        settings.Save();
        var view = ViewFor(tab);
        foreach (Control c in content.Controls) c.Visible = c == view;
        view.BringToFront();
        UpdateTabButtons();
        if (Visible) FocusCurrent();
    }

    Panel ViewFor(Tab tab)
    {
        if (tab == Tab.Notes) return notesBox;
        if (tabViews.TryGetValue(tab, out var existing)) return existing;

        var box = new Panel { Dock = DockStyle.Fill, BackColor = Back };
        var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Back };
        box.Controls.Add(web);
        if (tab == Tab.Browser) box.Controls.Add(BuildBrowserBar());
        web.BringToFront();
        content.Controls.Add(box);
        tabViews[tab] = box;
        webViews[tab] = web;
        _ = StartWeb(tab, web);
        return box;
    }

    async Task StartWeb(Tab tab, WebView2 web)
    {
        try
        {
            environment ??= CoreWebView2Environment.CreateAsync(null, Paths.WebData);
            await web.EnsureCoreWebView2Async(await environment);
        }
        catch (Exception e)
        {
            ShowNotice("The web view couldn't start. Install the Microsoft Edge WebView2 Runtime from microsoft.com, then reopen YOverlay. (" + e.Message + ")", 30);
            return;
        }
        var core = web.CoreWebView2;
        core.NewWindowRequested += (_, e) => OnNewWindow(tab, e);
        core.NavigationCompleted += (_, _) => loaded.Add(tab);
        if (tab == Tab.Browser)
        {
            core.SourceChanged += (_, _) => { if (!address.Focused) address.Text = core.Source; };
            core.HistoryChanged += (_, _) => { backButton.Enabled = core.CanGoBack; forwardButton.Enabled = core.CanGoForward; };
        }
        string? url = tab == Tab.Browser ? AddressUrl(settings.HomePage) : Urls.GetValueOrDefault(tab);
        if (url != null && core.Source is "about:blank" or "") core.Navigate(url);
        if (Visible && current == tab) FocusCurrent();
    }

    void FocusCurrent()
    {
        if (showingSettings) return;
        if (current == Tab.Notes) { notes.Focus(); return; }
        if (!webViews.TryGetValue(current, out var web)) return;
        if (current == Tab.Browser && string.IsNullOrEmpty(address.Text)) { address.Focus(); return; }
        web.Focus();
        if (current != Tab.Browser && web.CoreWebView2 != null)
            _ = web.CoreWebView2.ExecuteScriptAsync("document.querySelector('[contenteditable=true], textarea')?.focus()");
    }

    // MARK: Browser

    Control BuildBrowserBar()
    {
        var bar = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Bar, Padding = new Padding(8, 5, 8, 5) };
        backButton = BarButton("◀", "Back");
        forwardButton = BarButton("▶", "Forward");
        var reload = BarButton("⟳", "Reload");
        backButton.Click += (_, _) => webViews[Tab.Browser].CoreWebView2?.GoBack();
        forwardButton.Click += (_, _) => webViews[Tab.Browser].CoreWebView2?.GoForward();
        reload.Click += (_, _) => webViews[Tab.Browser].CoreWebView2?.Reload();
        foreach (var b in new[] { backButton, forwardButton, reload }) { b.Width = 32; b.Dock = DockStyle.Left; b.Font = new Font("Segoe UI", 10f); }
        address = new TextBox { Dock = DockStyle.Fill, BackColor = Raised, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10f), PlaceholderText = "Search Google or type a URL" };
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (AddressUrl(address.Text) is string url) webViews[Tab.Browser].CoreWebView2?.Navigate(url);
            webViews[Tab.Browser].Focus();
        };
        var spacer = new Panel { Dock = DockStyle.Left, Width = 8 };
        bar.Controls.Add(address);
        bar.Controls.Add(spacer);
        bar.Controls.Add(reload);
        bar.Controls.Add(forwardButton);
        bar.Controls.Add(backButton);
        return bar;
    }

    // What the address bar typed means: a URL, a bare domain, or a Google search.
    static string? AddressUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (text.Contains("://")) return text;
        if (!text.Contains(' ') && text.Contains('.')) return "https://" + text;
        return "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
    }

    void OpenInBrowser(string url)
    {
        Select(Tab.Browser);
        var web = webViews[Tab.Browser];
        if (web.CoreWebView2 != null) web.CoreWebView2.Navigate(url);
        else web.Source = new Uri(url);
    }

    // Sign-in popups open as a real child web view over the tab: Google and Apple hand the login
    // back through window.opener, so loading them in place of the page would leave it blank.
    // Other new-window links open in the Browser tab.
    async void OnNewWindow(Tab tab, CoreWebView2NewWindowRequestedEventArgs e)
    {
        string host = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ? uri.Host : "";
        bool signIn = LoginHosts.Any(h => host == h || host.EndsWith("." + h)) || e.WindowFeatures.HasSize;
        if (!signIn)
        {
            e.Handled = true;
            BeginInvoke(() => OpenInBrowser(e.Uri));
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            var holder = new Panel { Dock = DockStyle.Fill, BackColor = Bar };
            var cancel = new Button { Text = "Cancel sign-in", Dock = DockStyle.Top, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Raised, ForeColor = Fg };
            cancel.FlatAppearance.BorderSize = 0;
            var popup = new WebView2 { Dock = DockStyle.Fill };
            holder.Controls.Add(popup);
            holder.Controls.Add(cancel);
            popup.BringToFront();
            tabViews[tab].Controls.Add(holder);
            holder.BringToFront();
            cancel.Click += (_, _) => { holder.Dispose(); FocusCurrent(); };
            await popup.EnsureCoreWebView2Async(await environment!);
            popup.CoreWebView2.WindowCloseRequested += (_, _) => BeginInvoke(() => { holder.Dispose(); FocusCurrent(); });
            popup.CoreWebView2.NewWindowRequested += (_, inner) => { inner.Handled = true; popup.CoreWebView2.Navigate(inner.Uri); };
            e.NewWindow = popup.CoreWebView2;
            e.Handled = true;
            popup.Focus();
        }
        finally
        {
            deferral.Complete();
        }
    }

    // MARK: Notes

    void BuildNotes()
    {
        notes.Font = new Font("Consolas", settings.NotesFontSize);
        try { notes.Text = File.Exists(Paths.Notes) ? File.ReadAllText(Paths.Notes) : ""; } catch { }
        notes.TextChanged += (_, _) => { saveNotes.Stop(); saveNotes.Start(); };
        notesBox.Controls.Add(notes);
        content.Controls.Add(notesBox);
        tabViews[Tab.Notes] = notesBox;
    }

    void SaveNotes()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllText(Paths.Notes, notes.Text);
        }
        catch { }
    }

    void SaveBounds()
    {
        settings.Bounds = new[] { Left, Top, Width, Height };
        settings.Save();
    }

    // MARK: Settings

    void ToggleSettings()
    {
        if (showingSettings) { Select(current); return; }
        showingSettings = true;
        foreach (Control c in content.Controls) c.Visible = c == settingsBox;
        settingsBox.BringToFront();
        UpdateTabButtons();
    }

    void BuildSettings()
    {
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Location = new Point(24, 20), BackColor = Back, ForeColor = Fg, Font = new Font("Segoe UI", 10f) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Row(string label, Control control)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Muted, Anchor = AnchorStyles.Right, Margin = new Padding(0, 8, 14, 8) });
            control.Margin = new Padding(0, 4, 0, 4);
            grid.Controls.Add(control);
        }

        var title = new Label { Text = "Settings", AutoSize = true, Font = new Font("Segoe UI", 16f, FontStyle.Bold), ForeColor = Fg };
        grid.Controls.Add(title);
        grid.SetColumnSpan(title, 2);

        var shortcut = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, BackColor = Raised, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        shortcut.Items.AddRange(HotKeyChoices.Select(c => (object)c.Name).ToArray());
        shortcut.SelectedIndex = Math.Clamp(settings.HotKey, 0, HotKeyChoices.Length - 1);
        shortcut.SelectedIndexChanged += (_, _) =>
        {
            settings.HotKey = shortcut.SelectedIndex;
            settings.Save();
            UnregisterHotKeys();
            warnedHotKey = false;
            RegisterHotKeys();
        };
        Row("Open / hide", shortcut);

        Row("Screenshot", new Label { Text = "Ctrl+Alt+Y", AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 8, 0, 8) });

        var opacity = new TrackBar { Minimum = 30, Maximum = 100, TickFrequency = 10, Value = Math.Clamp(settings.Opacity, 30, 100), Width = 200, BackColor = Back };
        opacity.ValueChanged += (_, _) => { Opacity = opacity.Value / 100.0; settings.Opacity = opacity.Value; settings.Save(); };
        Row("Opacity", opacity);

        var hide = new CheckBox { Text = "Hide from screenshots, recordings and screen sharing", AutoSize = true, Checked = settings.HideFromCapture, ForeColor = Fg };
        hide.CheckedChanged += (_, _) => { settings.HideFromCapture = hide.Checked; settings.Save(); ApplyCaptureSetting(); };
        Row("Privacy", hide);

        var sizes = new[] { 9f, 10f, 11f, 12f, 14f, 16f, 20f };
        var fontSize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80, BackColor = Raised, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        fontSize.Items.AddRange(sizes.Select(s => (object)$"{s:0} pt").ToArray());
        fontSize.SelectedIndex = Math.Max(0, Array.IndexOf(sizes, settings.NotesFontSize));
        fontSize.SelectedIndexChanged += (_, _) =>
        {
            settings.NotesFontSize = sizes[fontSize.SelectedIndex];
            settings.Save();
            notes.Font = new Font("Consolas", settings.NotesFontSize);
        };
        Row("Notes text", fontSize);

        var home = new TextBox { Text = settings.HomePage, Width = 280, BackColor = Raised, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle };
        home.Leave += (_, _) => { settings.HomePage = home.Text.Trim(); settings.Save(); };
        Row("Browser home", home);

        var startup = new CheckBox { Text = "Start YOverlay when I sign in", AutoSize = true, Checked = settings.StartAtLogin, ForeColor = Fg };
        startup.CheckedChanged += (_, _) => { settings.StartAtLogin = startup.Checked; settings.Save(); StartupEntry.Set(startup.Checked); };
        Row("Startup", startup);

        var quit = new Button { Text = "Quit YOverlay", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Raised, ForeColor = Fg };
        quit.FlatAppearance.BorderSize = 0;
        quit.Click += (_, _) => Application.Exit();
        Row("", quit);

        settingsBox.Controls.Add(grid);
        content.Controls.Add(settingsBox);
        settingsBox.Visible = false;
    }

    // MARK: Tray

    void BuildTray()
    {
        tray.Icon = Icon;
        tray.Text = "YOverlay";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open / hide", null, (_, _) => Toggle());
        menu.Items.Add("Screenshot to AI (Ctrl+Alt+Y)", null, (_, _) => TakeScreenshot());
        var pause = new ToolStripMenuItem("Pause shortcuts");
        pause.Click += (_, _) =>
        {
            paused = !paused;
            pause.Checked = paused;
            if (paused) UnregisterHotKeys(); else RegisterHotKeys();
        };
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit YOverlay", null, (_, _) => Application.Exit());
        menu.Items.Add("Uninstall YOverlay", null, (_, _) => Uninstall());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
        tray.Visible = true;
    }

    // Removes the startup entry and the installed app; notes stay in %APPDATA%\YOverlay.
    void Uninstall()
    {
        var answer = MessageBox.Show(this, "Remove YOverlay from this PC? Your notes are kept.", "Uninstall YOverlay", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;
        StartupEntry.Set(false);
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 3 /nobreak >nul & rmdir /s /q \"{Paths.InstallDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        }
        catch { }
        Application.Exit();
    }

    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var back = new SolidBrush(Accent);
            g.FillRectangle(back, 2, 2, 28, 28);
            using var font = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("Y", font, Brushes.White, 8, 5);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    // MARK: Screenshot

    void TakeScreenshot()
    {
        if (capturing) return;
        capturing = true;
        snipReopen = Visible;
        if (Visible) HideOverlay();
        // Give the overlay a moment to leave the screen before the capture.
        var wait = new System.Windows.Forms.Timer { Interval = 200 };
        wait.Tick += (_, _) => { wait.Stop(); wait.Dispose(); StartSnip(); };
        wait.Start();
    }

    void StartSnip()
    {
        var all = SystemInformation.VirtualScreen;
        try
        {
            snipShot = new Bitmap(all.Width, all.Height);
            using var g = Graphics.FromImage(snipShot);
            g.CopyFromScreen(all.Location, Point.Empty, all.Size);
        }
        catch (Exception e)
        {
            capturing = false;
            if (snipReopen) ShowOverlay();
            ShowNotice("Couldn't take the screenshot: " + e.Message);
            return;
        }
        snipForms = Screen.AllScreens.Select(s => new SnipForm(snipShot, s.Bounds, all.Location, EndSnip)).ToList();
        foreach (var f in snipForms) f.Show();
        var under = Screen.FromPoint(Cursor.Position);
        var focus = snipForms.FirstOrDefault(f => f.Bounds.Contains(Cursor.Position)) ?? snipForms[0];
        focus.Activate();
        Native.SetForegroundWindow(focus.Handle);
        Native.RegisterHotKey(Handle, SnipEscapeId, Native.MOD_NOREPEAT, (uint)Keys.Escape);
    }

    void EndSnip(Bitmap? crop)
    {
        Native.UnregisterHotKey(Handle, SnipEscapeId);
        foreach (var f in snipForms) f.Close();
        snipForms.Clear();
        snipShot?.Dispose();
        snipShot = null;
        capturing = false;
        if (crop == null)
        {
            if (snipReopen) ShowOverlay();
            return;
        }
        try
        {
            var data = new DataObject();
            data.SetImage(crop);
            using (var png = new MemoryStream())
            {
                crop.Save(png, ImageFormat.Png);
                data.SetData("PNG", false, new MemoryStream(png.ToArray()));
            }
            Clipboard.SetDataObject(data, true);
        }
        catch (Exception e)
        {
            ShowOverlay();
            ShowNotice("Couldn't copy the screenshot: " + e.Message);
            return;
        }
        finally
        {
            crop.Dispose();
        }
        var target = AITabs.Contains(current) ? current : (Enum.TryParse(settings.LastAI, out Tab last) && AITabs.Contains(last) ? last : Tab.Claude);
        Select(target);
        ShowOverlay();
        PasteWhenReady(target, 0);
    }

    // A tab opened for the first time is still loading; its chat box appears a moment after.
    void PasteWhenReady(Tab tab, int waitedMs)
    {
        bool ready = loaded.Contains(tab) && webViews.TryGetValue(tab, out var web) && web.CoreWebView2 != null;
        if (!ready && waitedMs < 20000)
        {
            Delay(500, () => PasteWhenReady(tab, waitedMs + 500));
            return;
        }
        Delay(waitedMs > 0 ? 2000 : 300, () =>
        {
            if (current != tab || !Visible) return;
            Activate();
            FocusCurrent();
            Delay(250, () => SendKeys.SendWait("^v"));
        });
    }

    void Delay(int ms, Action action)
    {
        var t = new System.Windows.Forms.Timer { Interval = ms };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); action(); };
        t.Start();
    }
}
