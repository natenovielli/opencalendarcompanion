using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Companion;
using Microsoft.Win32;

namespace OpenCalendarCompanion;

static class Program
{
    [STAThread]
    static void Main()
    {
        var app = new AppInfo("OpenCalendarCompanion", "Open Calendar Companion", "Open calendar",
            "https://outlook.office.com/calendar/view/day", Keys.C, Assembly.GetExecutingAssembly());
        CompanionApp.Run(app, (popup, tokens) =>
        {
            var source = new OutlookRestSource(tokens);
            popup.AppMessage = async (type, m) =>
            {
                switch (type)
                {
                    case "load":
                        var id = m.GetProperty("id").GetInt32();
                        try
                        {
                            var data = await source.GetAsync(DateTime.Parse(PopupForm.Str(m, "start")), DateTime.Parse(PopupForm.Str(m, "end")));
                            popup.Post(new { type = "data", id, data.Events, data.Categories });
                        }
                        catch (Exception ex)
                        {
                            popup.Post(new { type = "error", id, message = ex.Message });
                        }
                        break;
                    case "newEvent": OpenNewEvent(popup, PopupForm.Str(m, "destination")); break;
                    case "getEventDestinations":
                        popup.Post(new { type = "eventDestinations", teamsAvailable = IsTeamsAvailable() });
                        break;
                    case "openInTeams":
                        if (!OpenInTeams(PopupForm.Str(m, "url")))
                            popup.Post(new { type = "openError", message = "Could not open this event in Teams. Check that the Teams desktop app is installed." });
                        break;
                    case "openInBrowser":
                        if (!OpenInBrowser(PopupForm.Str(m, "url")))
                            popup.Post(new { type = "openError", message = "Could not open Outlook in your default browser." });
                        break;
                }
            };
        });
    }

    static void OpenNewEvent(PopupForm popup, string destination)
    {
        const string outlookCompose = "https://outlook.office.com/calendar/deeplink/compose";
        switch (destination)
        {
            case "web":
                if (!OpenInBrowser(outlookCompose))
                    popup.Post(new { type = "openError", message = "Could not open Outlook in your default browser." });
                break;
            case "teams":
                if (!LaunchTeams("msteams://teams.microsoft.com/l/meeting/new"))
                    popup.Post(new { type = "openError", message = "Could not open Teams. Check that the Teams desktop app is installed." });
                break;
            default: PopupForm.OpenUrl(outlookCompose); break;
        }
    }

    static bool OpenInBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        // Start the browser itself so apps registered for Outlook's website (Apps for websites) can't claim the link.
        if (DefaultBrowser() is not { } browser)
        {
            PopupForm.OpenUrl(url);
            return true;
        }

        try { Process.Start(new ProcessStartInfo(browser) { ArgumentList = { url } }); return true; }
        catch (Win32Exception) { return false; }
    }

    static string? DefaultBrowser()
    {
        const int IsProtocol = 0x1000, Executable = 2;
        var length = 1024u;
        var path = new StringBuilder((int)length);
        return AssocQueryString(IsProtocol, Executable, "https", "open", path, ref length) == 0 && File.Exists(path.ToString())
            ? path.ToString() : null;
    }

    static bool IsTeamsAvailable()
    {
        using var key = Registry.ClassesRoot.OpenSubKey("msteams");
        return key != null;
    }

    static bool OpenInTeams(string url) =>
        url.StartsWith(OutlookRestSource.TeamsMeetingUrl, StringComparison.Ordinal) && LaunchTeams(url);

    static bool LaunchTeams(string url)
    {
        if (!IsTeamsAvailable())
            return false;

        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); return true; }
        catch (Win32Exception) { return false; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder output, ref uint length);
}
