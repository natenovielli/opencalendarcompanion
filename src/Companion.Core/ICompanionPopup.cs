namespace Companion;

public interface ICompanionPopup : IDisposable
{
    event EventHandler? PopupClosed;
    void ShowPopup(Point? anchor = null);
    // Opened by launching the exe again (for example from a pinned taskbar icon).
    void ShowPopupFromLauncher();
    void Toggle();
    void RequestRefresh();
}

// A popup that can dock to a screen edge as a sidebar.
public interface IDockablePopup
{
    string DockSide { get; }
    bool DockAutoHide { get; }
    void SetDock(string side, bool autoHide);
}
