using System.Runtime.InteropServices;
using Companion;
using Microsoft.Win32;

namespace OpenCalendarCompanion;

// Where events open: Outlook on the web (the default), Outlook Classic, or Teams when it's installed.
internal static class EventOpener
{
    public const string Web = "web", Classic = "classic", Teams = "teams";

    public static bool IsValid(string? value) => value is Web or Classic or Teams;
}

static class Program
{
    const string NewEventUrl = "https://outlook.office.com/calendar/deeplink/compose";

    [STAThread]
    static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ => new CalendarApplication());
    }

    // Returns a message to show when the event couldn't be opened anywhere.
    internal static string? OpenEvent(CalendarEvent item, string opener)
    {
        switch (opener)
        {
            case EventOpener.Classic:
                try
                {
                    OutlookClassic.Open(item.Subject, item.Start, item.End, item.IsAllDay);
                    return null;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or FormatException)
                {
                    if (string.IsNullOrEmpty(item.WebLink)) return ex.Message;
                }
                break;
            case EventOpener.Teams when OutlookRestSource.TeamsLink(item.Id) is { } teams && TeamsAvailable():
                PopupForm.OpenUrl(teams);
                return null;
        }
        if (string.IsNullOrEmpty(item.WebLink)) return "This event doesn't have a link to open.";
        PopupForm.OpenUrl(item.WebLink);
        return null;
    }

    internal static void NewEvent(string opener)
    {
        if (opener == EventOpener.Classic)
        {
            try { OutlookClassic.NewEvent(); return; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
        else if (opener == EventOpener.Teams && TeamsAvailable())
        {
            PopupForm.OpenUrl("msteams://teams.microsoft.com/l/meeting/new");
            return;
        }
        PopupForm.OpenUrl(NewEventUrl);
    }

    internal static bool TeamsAvailable()
    {
        using var key = Registry.ClassesRoot.OpenSubKey("msteams");
        return key != null;
    }
}
