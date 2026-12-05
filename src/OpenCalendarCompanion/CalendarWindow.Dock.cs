using System.Runtime.InteropServices;
using Companion;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Win32;
using Windows.Graphics;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace OpenCalendarCompanion;

// Sidebar mode: the calendar docks to the left or right edge of the screen as a Windows appbar.
// "Always visible" reserves screen space like the taskbar; auto-hide shows it when the mouse
// rests on the screen edge. Drag the inner edge to change the width.
public sealed partial class CalendarWindow : IDockablePopup
{
    const int AbmNew = 0, AbmRemove = 1, AbmQueryPos = 2, AbmSetPos = 3, AbmActivate = 6, AbmWindowPosChanged = 9, AbmSetAutoHideBarEx = 0x0C;
    const int AbnPosChanged = 1, AbnFullScreenApp = 2;
    const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002;
    const int MinDockWidth = 320, MaxDockWidth = 800;
    static readonly uint AppBarMessage = RegisterWindowMessage("CompanionAppBar");

    DispatcherQueueTimer? dockHover;
    string dock = "";
    bool dockAutoHide, registered, collapsed, resizing, positioning;
    int dockWidth = 420; // device-independent pixels
    DateTime? pendingSince;
    RectInt32 dockBounds;

    public string DockSide => dock;
    public bool DockAutoHide => dockAutoHide;
    bool Docked => dock != "";

    void LoadDock()
    {
        dockHover = DispatcherQueue.CreateTimer();
        dockHover.Interval = TimeSpan.FromMilliseconds(100);
        dockHover.Tick += (_, _) => OnDockHover();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
            if (key?.GetValue("DockWidth") is int width) dockWidth = Math.Clamp(width, MinDockWidth, MaxDockWidth);
            dockAutoHide = key?.GetValue("DockAutoHide") is 1;
            if (key?.GetValue("Dock") is string side and ("left" or "right")) SetDock(side, dockAutoHide);
        }
        catch (System.Security.SecurityException ex) { ShowStatus("Could not read sidebar preferences: " + ex.Message, false); }
    }

    void SaveDock()
    {
        SaveSetting("Dock", dock);
        SaveSetting("DockAutoHide", dockAutoHide);
        SaveSetting("DockWidth", dockWidth);
    }

    public void SetDock(string side, bool autoHide)
    {
        if (disposed) return;
        side = side is "left" or "right" ? side : "";
        UnregisterAppBar();
        dockHover?.Stop();
        (dock, dockAutoHide) = (side, autoHide);
        var corner = Docked ? 1 : 2; // DWMWCP_DONOTROUND : DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
        presenter.IsAlwaysOnTop = Docked || !keepOpen;
        UpdateDockChrome();
        if (!Docked)
        {
            SetCollapsed(false);
            SaveDock();
            ShowPopup();
            return;
        }

        Cloak(true);
        restoring = true;
        AppWindow.Show(false);
        presenter.Restore();
        restoring = false;
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        AppWindow.Move(new PointInt32(area.Left, area.Top));
        AppBar(AbmNew);
        registered = true;
        // The cursor slides past an edge shared with another monitor, so auto-hide could never be revealed there.
        if (dockAutoHide && (EdgeSharedWithAnotherScreen() || AppBar(AbmSetAutoHideBarEx, 1) == 0)) dockAutoHide = false;
        Reposition();
        SetCollapsed(false);
        if (dockAutoHide) dockHover?.Start();
        SaveDock();
    }

    void UpdateDockChrome()
    {
        DockGrip.Visibility = Docked ? Visibility.Visible : Visibility.Collapsed;
        DockGrip.HorizontalAlignment = dock == "left" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        DockButton.IsChecked = Docked;
        var label = Docked ? "Undock" : "Dock as sidebar";
        AutomationProperties.SetName(DockButton, label);
        ToolTipService.SetToolTip(DockButton, label);
    }

    double Scale => GetDpiForWindow(hwnd) / 96.0;

    void Reposition()
    {
        var screen = Forms.Screen.FromHandle(hwnd);
        var width = (int)(dockWidth * Scale);
        var data = Bar();
        data.rc = new Rect { Left = screen.Bounds.Left, Top = screen.WorkingArea.Top, Right = screen.Bounds.Right, Bottom = screen.WorkingArea.Bottom };
        if (!dockAutoHide) SHAppBarMessage(AbmQueryPos, ref data);
        if (dock == "left") data.rc.Right = data.rc.Left + width; else data.rc.Left = data.rc.Right - width;
        if (!dockAutoHide) SHAppBarMessage(AbmSetPos, ref data);
        dockBounds = new RectInt32(data.rc.Left, data.rc.Top, data.rc.Right - data.rc.Left, data.rc.Bottom - data.rc.Top);
        positioning = true;
        try { AppWindow.MoveAndResize(dockBounds); }
        finally { positioning = false; }
    }

    void OnDockHover()
    {
        var cursor = Forms.Cursor.Position;
        var edge = Forms.Screen.FromHandle(hwnd).Bounds;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var bounds = new Drawing.Rectangle(position.X, position.Y, size.Width, size.Height);
        var toggle = collapsed
            ? edge.Contains(cursor) && cursor.Y >= bounds.Top && cursor.Y < bounds.Bottom &&
              (dock == "left" ? cursor.X == edge.Left : cursor.X == edge.Right - 1)
            : !bounds.Contains(cursor) && GetForegroundWindow() != hwnd;
        if (!toggle) pendingSince = null;
        else if ((pendingSince ??= DateTime.UtcNow) < DateTime.UtcNow.AddMilliseconds(-Forms.SystemInformation.MouseHoverTime))
        {
            SetCollapsed(!collapsed);
            pendingSince = null;
        }
    }

    bool EdgeSharedWithAnotherScreen()
    {
        var bounds = Forms.Screen.FromHandle(hwnd).Bounds;
        var x = dock == "left" ? bounds.Left - 1 : bounds.Right;
        return Forms.Screen.AllScreens.Any(s => s.Bounds.IntersectsWith(new Drawing.Rectangle(x, bounds.Top, 1, bounds.Height)));
    }

    void SetCollapsed(bool on)
    {
        collapsed = on;
        Cloak(on);
    }

    void Cloak(bool on)
    {
        var value = on ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 13, ref value, sizeof(int)); // DWMWA_CLOAK
    }

    // Handles appbar notifications and keeps an always-visible sidebar in its reserved space.
    bool DockMessage(uint message, nuint wParam, nint lParam)
    {
        if (!registered) return false;
        if (message == 0x0046 && !dockAutoHide && !resizing && !positioning && dockBounds.Width > 0) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((position.Flags & SwpNoMove) == 0) { position.X = dockBounds.X; position.Y = dockBounds.Y; }
            if ((position.Flags & SwpNoSize) == 0) { position.Width = dockBounds.Width; position.Height = dockBounds.Height; }
            Marshal.StructureToPtr(position, lParam, false);
        }
        if (message == AppBarMessage)
        {
            if (wParam == AbnPosChanged && !resizing && !positioning) Reposition();
            else if (wParam == AbnFullScreenApp) presenter.IsAlwaysOnTop = lParam == 0;
            return true;
        }
        if (message == 0x0006) AppBar(AbmActivate); // WM_ACTIVATE
        if (message == 0x0047 && !resizing && !positioning) AppBar(AbmWindowPosChanged); // WM_WINDOWPOSCHANGED
        return false;
    }

    void OnGripPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!Docked || !args.GetCurrentPoint(DockGrip).Properties.IsLeftButtonPressed) return;
        resizing = DockGrip.CapturePointer(args.Pointer);
        args.Handled = true;
    }

    void OnGripMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!resizing) return;
        var cursor = Forms.Cursor.Position;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var right = position.X + size.Width;
        var width = Math.Clamp(dock == "left" ? cursor.X - position.X : right - cursor.X,
            (int)(MinDockWidth * Scale), (int)(MaxDockWidth * Scale));
        AppWindow.MoveAndResize(dock == "left"
            ? new RectInt32(position.X, position.Y, width, size.Height)
            : new RectInt32(right - width, position.Y, width, size.Height));
        args.Handled = true;
    }

    void OnGripReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!resizing) return;
        resizing = false;
        DockGrip.ReleasePointerCaptures();
        dockWidth = Math.Clamp((int)Math.Round(AppWindow.Size.Width / Scale), MinDockWidth, MaxDockWidth);
        SaveSetting("DockWidth", dockWidth);
        Reposition();
    }

    nint AppBar(int message, nint lParam = 0)
    {
        var data = Bar();
        var bounds = Forms.Screen.FromHandle(hwnd).Bounds;
        data.rc = new Rect { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
        data.lParam = lParam;
        return SHAppBarMessage(message, ref data);
    }

    void UnregisterAppBar()
    {
        if (!registered) return;
        if (dockAutoHide) AppBar(AbmSetAutoHideBarEx, 0);
        AppBar(AbmRemove);
        registered = false;
    }

    void CleanupDock()
    {
        dockHover?.Stop();
        UnregisterAppBar();
    }

    AppBarData Bar() => new()
    {
        cbSize = Marshal.SizeOf<AppBarData>(), hWnd = hwnd, uCallbackMessage = AppBarMessage, uEdge = dock == "left" ? 0u : 2u,
    };

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct AppBarData { public int cbSize; public nint hWnd; public uint uCallbackMessage, uEdge; public Rect rc; public nint lParam; }
    [StructLayout(LayoutKind.Sequential)] struct WindowPos { public nint Hwnd, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    [DllImport("shell32.dll")] static extern nint SHAppBarMessage(int message, ref AppBarData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
}

// The sidebar's inner edge: shows the resize cursor and receives the drag.
public sealed partial class ResizeGrip : Grid
{
    public ResizeGrip() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
}
