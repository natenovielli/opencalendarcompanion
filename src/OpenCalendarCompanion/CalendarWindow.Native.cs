using System.ComponentModel;
using System.Runtime.InteropServices;
using Companion;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace OpenCalendarCompanion;

public sealed partial class CalendarWindow : ICompanionPopup
{
    const uint HotkeyId = 1;
    readonly SubclassProc windowProc;
    readonly nint hwnd;
    readonly OverlappedPresenter presenter;
    readonly PopupScreenPreference screenPreference = new();
    Drawing.Point? lastAnchor;
    DateTime lastHidden;
    bool restoring, disposed, minimized;
    // Keep open: a normal window that stays put when you click away and can be dragged by its header.
    bool keepOpen;
    RectInt32? keptBounds;

    public event EventHandler? PopupClosed;

    void InitializePopup(AppInfo app)
    {
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = true;
        presenter.IsAlwaysOnTop = !keepOpen;
        RemoveDialogFrame();
        UpdateWindowBorder();
        if (!SetWindowSubclass(hwnd, windowProc, 1, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not initialize the calendar window.");
        if (!app.IsDemo && !RegisterHotKey(hwnd, HotkeyId, 0x0001 | 0x0002 | 0x4000, (uint)app.Hotkey))
            ShowStatus("Ctrl+Alt+C is already in use. You can still open Calendar from the taskbar or tray.", false);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated && !keepOpen) HidePopup();
        };
        Closed += (_, _) =>
        {
            if (disposed) return;
            Cleanup();
            PopupClosed?.Invoke(this, EventArgs.Empty);
        };
        LoadDock();
    }

    void SetKeepOpen(bool on)
    {
        keepOpen = on;
        presenter.IsAlwaysOnTop = Docked || !on;
        if (!on) keptBounds = null;
        SaveSetting("KeepOpen", on);
    }

    void OnHeaderPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        // Buttons handle their own presses, so this only fires on the header's empty space and labels.
        if (!keepOpen || Docked || !IsOpen || !args.GetCurrentPoint(Header).Properties.IsLeftButtonPressed) return;
        args.Handled = true;
        ReleaseCapture();
        SendMessage(hwnd, 0x00A1, 2, 0); // WM_NCLBUTTONDOWN on HTCAPTION: Windows moves the window until release
        keptBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
    }

    public void ShowPopupFromLauncher()
    {
        var cursor = Forms.Cursor.Position;
        var onTaskbar = !Forms.Screen.FromPoint(cursor).WorkingArea.Contains(cursor);
        ShowPopup(screenPreference.LauncherAnchor(cursor, onTaskbar));
    }

    // anchor: where the user clicked (taskbar button, tray icon, or the pinned icon that launched us).
    // If it's on the taskbar, the popup opens right next to it; otherwise it goes in the corner.
    public void ShowPopup(Drawing.Point? anchor = null)
    {
        if (disposed) return;
        if (Docked)
        {
            if (presenter.State == OverlappedPresenterState.Minimized)
            {
                restoring = true;
                presenter.Restore();
                restoring = false;
            }
            SetCollapsed(false);
            Activate();
            _ = OnShownAsync();
            return;
        }
        var screen = Forms.Screen.FromPoint(screenPreference.Select(anchor, Forms.Cursor.Position));
        screenPreference.Remember(screen.Bounds.Location);
        var area = screen.WorkingArea;
        var monitor = MonitorFromPoint(new NativePoint(area.Left, area.Top), 2);
        var dpi = GetDpiForMonitor(monitor, 0, out var monitorDpi, out _) == 0 ? monitorDpi : GetDpiForWindow(hwnd);
        var scale = dpi / 96.0;
        var margin = (int)(12 * scale);
        var width = Math.Min((int)(460 * scale), area.Width - margin * 2);
        var height = Math.Min((int)(760 * scale), area.Height - margin * 2);
        if (anchor is { } point && screen.Bounds.Contains(point) && !area.Contains(point)) lastAnchor = point;
        else if (anchor != null) lastAnchor = null;
        var x = area.Left > screen.Bounds.Left ? area.Left + margin : area.Right - width - margin;
        var y = area.Top > screen.Bounds.Top ? area.Top + margin : area.Bottom - height - margin;
        if (lastAnchor is { } location && screen.Bounds.Contains(location))
        {
            if (area.Width == screen.Bounds.Width)
                x = Math.Clamp(location.X - width / 2, area.Left + margin, area.Right - width - margin);
            else
                y = Math.Clamp(location.Y - height / 2, area.Top + margin, area.Bottom - height - margin);
        }
        var bounds = new RectInt32(x, y, width, height);
        if (keepOpen && keptBounds is { } kept && Forms.Screen.AllScreens.Any(s =>
            s.WorkingArea.IntersectsWith(new Drawing.Rectangle(kept.X, kept.Y, kept.Width, kept.Height))))
            bounds = kept;
        restoring = true;
        Cloak(true);
        presenter.Restore();
        RemoveDialogFrame();
        AppWindow.MoveAndResize(bounds);
        AppWindow.Show();
        Cloak(false);
        restoring = false;
        Activate();
        _ = OnShownAsync();
    }

    void HidePopup()
    {
        if (disposed) return;
        if (Docked) { if (DockAutoHide) SetCollapsed(true); return; }
        if (!IsOpen) return;
        presenter.Minimize();
        lastHidden = DateTime.UtcNow;
    }

    public void Toggle()
    {
        if (IsOpen) HidePopup();
        // Clicking the tray icon deactivates (minimizes) us first; don't immediately re-show.
        else if ((DateTime.UtcNow - lastHidden).TotalMilliseconds >= 300) ShowPopup(screenPreference.LauncherAnchor(Forms.Cursor.Position));
    }

    // A docked sidebar counts as open only while it's in use, so the hotkey and tray bring it forward.
    bool IsOpen => AppWindow.IsVisible && presenter.State != OverlappedPresenterState.Minimized && !collapsed &&
        (!Docked || GetForegroundWindow() == hwnd);

    public void RequestRefresh() => _ = LoadAsync(true);

    void RemoveDialogFrame()
    {
        // WinUI can leave WS_DLGFRAME on non-resizable windows despite SetBorderAndTitleBar(false, false).
        const int GwlStyle = -16, WsDlgFrame = 0x00400000;
        const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004,
            SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020;
        var style = GetWindowLongPtr(hwnd, GwlStyle);
        if ((style & WsDlgFrame) == 0) return;
        SetWindowLongPtr(hwnd, GwlStyle, style & ~WsDlgFrame);
        if (!SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged))
            System.Diagnostics.Debug.WriteLine($"Could not remove the calendar window frame: {Marshal.GetLastWin32Error()}");
    }

    void UpdateWindowBorder()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int DwmwaBorderColor = 34, DwmColorNone = -2, DwmColorDefault = -1;
        var color = accessibility.HighContrast ? DwmColorDefault : DwmColorNone;
        var result = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref color, sizeof(int));
        if (result < 0)
            System.Diagnostics.Debug.WriteLine($"Could not update the calendar window border: 0x{result:X8}");
    }

    nint WindowMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (DockMessage(message, wParam, lParam)) return 0;
        if (message == 0x0312 && wParam == HotkeyId) { if (IsOpen) HidePopup(); else ShowPopup(); return 0; }
        if (message == 0x0112)
        {
            var command = wParam & 0xFFF0;
            if (command == 0xF020) { HidePopup(); return 0; }
            if (command == 0xF120)
            {
                if ((DateTime.UtcNow - lastHidden).TotalMilliseconds >= 300) ShowPopup(Forms.Cursor.Position);
                return 0;
            }
        }
        if (message == 0x0005)
        {
            var wasMinimized = minimized;
            minimized = wParam == 1;
            // Restored by something other than the taskbar (e.g. Alt+Tab): put it in the right place.
            if (wasMinimized && !minimized && !restoring && !Docked)
                DispatcherQueue.TryEnqueue(() => { if (!disposed) ShowPopup(); });
        }
        if (message is 0x001A or 0x031A)
            DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed) return;
                UpdateWindowBorder();
                Render(false);
            });
        return DefSubclassProc(window, message, wParam, lParam);
    }

    void Cleanup()
    {
        disposed = true;
        loadVersion++;
        refreshTimer.Stop();
        minuteTimer.Stop();
        searchTimer.Stop();
        loadCancellation?.Cancel();
        loadCancellation?.Dispose();
        UnregisterHotKey(hwnd, HotkeyId);
        CleanupDock();
        RemoveWindowSubclass(hwnd, windowProc, 1);
    }

    public void Dispose()
    {
        if (disposed) return;
        Cleanup();
        Close();
    }

    delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [StructLayout(LayoutKind.Sequential)] readonly record struct NativePoint(int X, int Y);
    [DllImport("comctl32.dll", SetLastError = true)] static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint hwnd, uint id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, uint id);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
}
