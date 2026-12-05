using System.Reflection;
using Companion;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace OpenCalendarCompanion;

public sealed partial class CalendarApplication : Application
{
    System.Windows.Forms.ApplicationContext? trayContext;

    public CalendarApplication() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
        var demo = Environment.GetCommandLineArgs().Contains("--demo");
        var app = new AppInfo(demo ? "OpenCalendarCompanion.Demo" : "OpenCalendarCompanion", "Open Calendar Companion", "Open calendar",
            "https://outlook.office.com/calendar/view/day", System.Windows.Forms.Keys.C, Assembly.GetExecutingAssembly());
        if (!CompanionApp.Run(app, (_, tokens) =>
            Task.FromResult<ICompanionPopup>(new CalendarWindow(app, demo ? new DemoCalendarSource() : new OutlookRestSource(tokens))), context =>
            {
                trayContext = context;
                context.ThreadExit += (_, _) => Exit();
            }))
            Exit();
    }
}
