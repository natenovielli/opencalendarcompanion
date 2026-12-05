using System.Reflection;

namespace Companion;

// Everything that differs between the companion apps. The rest of the host is shared.
public sealed record AppInfo(
    string Id,            // e.g. "OpenCalendarCompanion": exe name, data folder, mutex, Run key
    string Name,          // e.g. "Open Calendar Companion"
    string OpenLabel,     // tray menu text, e.g. "Open calendar"
    string OwaUrl,        // the Outlook on the web page whose sign-in tokens we borrow
    Keys Hotkey,          // used with Ctrl+Alt
    Assembly Resources)   // app assembly: version, icon, and any embedded web UI
{
    // Every companion exe that ships in the same release ZIP (see Updater).
    public static readonly string[] AllIds = ["OpenCalendarCompanion", "OpenPeopleCompanion"];

    // The GitHub repository that publishes releases (see Updater) and hosts the project page.
    public const string ReleaseOwner = "shanselman";
    public const string ReleaseRepository = "opencalendarcompanion";
    public const string ProjectUrl = $"https://github.com/{ReleaseOwner}/{ReleaseRepository}";

    public string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id);
    public string VirtualHost => "app." + Id.ToLowerInvariant();
    public bool IsDemo => Id.EndsWith(".Demo", StringComparison.Ordinal);
}
