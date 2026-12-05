using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Companion;

public static class CompanionApp
{
    // configure wires the app's own web messages onto the popup before it loads.
    public static void Run(AppInfo app, Action<PopupForm, OwaTokenProvider> configure)
        => Run(app, async (env, tokens) =>
        {
            var popup = new PopupForm(app);
            configure(popup, tokens);
            await popup.InitAsync(env);
            return popup;
        }, context => Application.Run(context));

    // A native UI can supply its own popup and message loop while sharing the tray and authentication.
    public static bool Run(AppInfo app,
        Func<CoreWebView2Environment, OwaTokenProvider, Task<ICompanionPopup>> createPopup,
        Action<ApplicationContext> runLoop)
    {
        // When launched from a pinned taskbar icon the cursor is still on that icon; remember it
        // so the popup opens there once the app is ready.
        var launchPoint = Cursor.Position;
        var mutex = new Mutex(true, $@"Local\{app.Id}", out var first);
        var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{app.Id}.Show");
        if (!first)
        {
            showSignal.Set();
            showSignal.Dispose();
            mutex.Dispose();
            return false;
        }
        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitSignalName(app.Id));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var background = Environment.GetCommandLineArgs().Contains("--background");
        runLoop(new TrayContext(app, createPopup, mutex, showSignal, exitSignal, background ? null : launchPoint));
        return true;
    }

    // Lets the updater close a sibling app so its exe isn't locked while files are replaced.
    internal static string ExitSignalName(string id) => $@"Local\{id}.Exit";
}

sealed class TrayContext : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly AppInfo app;
    readonly Func<CoreWebView2Environment, OwaTokenProvider, Task<ICompanionPopup>> createPopup;
    readonly NotifyIcon tray;
    OwaTokenProvider? tokens;
    ICompanionPopup? popup;
    readonly RegisteredWaitHandle showWait, exitWait;
    readonly Mutex mutex;
    readonly EventWaitHandle showSignal, exitSignal;
    bool exiting;

    public TrayContext(AppInfo app,
        Func<CoreWebView2Environment, OwaTokenProvider, Task<ICompanionPopup>> createPopup,
        Mutex mutex, EventWaitHandle showSignal, EventWaitHandle exitSignal, Point? showAt)
    {
        this.app = app;
        this.createPopup = createPopup;
        this.mutex = mutex;
        this.showSignal = showSignal;
        this.exitSignal = exitSignal;
        if (!app.IsDemo && IsStartupEnabled()) SetStartup(true); // keep the Run entry pointing at this exe with --background
        var startup = new ToolStripMenuItem("Start with Windows") { Checked = !app.IsDemo && IsStartupEnabled(), CheckOnClick = true, Enabled = !app.IsDemo };
        startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);
        var menu = new ContextMenuStrip();
        menu.Items.Add($"{app.OpenLabel}\tCtrl+Alt+{app.Hotkey}", null, (_, _) => popup?.ShowPopup());
        menu.Items.Add("Refresh", null, (_, _) => popup?.RequestRefresh());
        var dock = DockMenu();
        menu.Items.Add(dock);
        menu.Items.Add("Sign in...", null, async (_, _) => await SignInAsync(false)).Enabled = !app.IsDemo;
        menu.Items.Add(startup);
        menu.Items.Add("Switch account...", null, async (_, _) => await SignInAsync(true)).Enabled = !app.IsDemo;
        menu.Items.Add("Check for updates...", null, async (_, _) => await Updater.CheckAsync(app, interactive: true)).Enabled = !app.IsDemo;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        // Docking is offered only by popups that support it.
        menu.Opening += (_, _) => dock.Visible = popup is IDockablePopup;

        tray = new NotifyIcon { Icon = AppIcon.Get(), Text = app.Name, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) popup?.Toggle(); };
        var sync = SynchronizationContext.Current!;
        showWait = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => sync.Post(_ => popup?.ShowPopupFromLauncher(), null), null, -1, false);
        exitWait = ThreadPool.RegisterWaitForSingleObject(exitSignal, (_, _) => sync.Post(_ => ExitThread(), null), null, -1, true);
        sync.Post(_ => _ = StartAsync(showAt), null);
        _ = Updater.CheckAsync(app, interactive: false);
    }

    async Task StartAsync(Point? showAt)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, app.DataFolder,
                new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = true });
            if (exiting) return;
            tokens = new OwaTokenProvider(env, app);
            popup = await createPopup(env, tokens);
            if (exiting) { popup.Dispose(); return; }
            popup.PopupClosed += (_, _) => ExitThread();
            if (showAt != null) popup.ShowPopup(showAt);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show($"{app.Name} needs the Microsoft Edge WebView2 Runtime.\n\nhttps://go.microsoft.com/fwlink/p/?LinkId=2124703", app.Name);
            ExitThread();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Startup failed: {ex}");
            MessageBox.Show($"{app.Name} couldn't start.\n\n" + ex.Message, app.Name);
            ExitThread();
        }
    }

    ToolStripMenuItem DockMenu()
    {
        var dock = new ToolStripMenuItem("Dock as sidebar");
        void Add(string text, Func<IDockablePopup, bool> isChecked, Action<IDockablePopup> click)
        {
            var item = new ToolStripMenuItem(text, null, (_, _) => { if (popup is IDockablePopup p) click(p); });
            dock.DropDownItems.Add(item);
            dock.DropDownOpening += (_, _) => item.Checked = popup is IDockablePopup p && isChecked(p);
        }
        Add("Left", p => p.DockSide == "left", p => p.SetDock("left", p.DockAutoHide));
        Add("Right", p => p.DockSide == "right", p => p.SetDock("right", p.DockAutoHide));
        Add("Auto-hide", p => p.DockAutoHide, p => p.SetDock(p.DockSide == "" ? "right" : p.DockSide, !p.DockAutoHide));
        Add("Undock", _ => false, p => p.SetDock("", p.DockAutoHide));
        return dock;
    }

    async Task SignInAsync(bool switchAccount)
    {
        if (tokens == null || exiting) return;
        try
        {
            if (switchAccount) await tokens.SwitchAccountAsync();
            else await tokens.SignInAsync();
            if (!exiting) popup?.RequestRefresh();
        }
        catch (Exception ex)
        {
            if (!exiting) MessageBox.Show($"Couldn't sign in to Microsoft 365.\n\n{ex.Message}", app.Name);
        }
    }

    bool IsStartupEnabled() => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue(app.Id) != null;

    void SetStartup(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(app.Id, $"\"{Environment.ProcessPath}\" --background");
        else key.DeleteValue(app.Id, false);
    }

    protected override void ExitThreadCore()
    {
        if (exiting) return;
        exiting = true;
        showWait.Unregister(null);
        exitWait.Unregister(null);
        tray.Visible = false;
        tray.Dispose();
        popup?.Dispose();
        tokens?.Dispose();
        showSignal.Dispose();
        exitSignal.Dispose();
        mutex.ReleaseMutex();
        mutex.Dispose();
        base.ExitThreadCore();
    }
}
