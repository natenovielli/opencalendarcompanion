using System.Globalization;

namespace OpenCalendarCompanion;

internal sealed class DemoCalendarSource : ICalendarSource
{
    public Task<CalendarData> GetAsync(DateTime start, DateTime end, CancellationToken ct = default)
    {
        var events = new List<CalendarEvent>();
        void Add(DateTime day, int hour, int minute, int duration, string subject, string category,
            string? location = null, bool tentative = false, bool allDay = false, bool recurring = false)
        {
            var from = day.AddHours(hour).AddMinutes(minute);
            var to = from.AddMinutes(duration);
            events.Add(new CalendarEvent(
                subject + from.ToString("O"), subject,
                from.ToString("s", CultureInfo.InvariantCulture), to.ToString("s", CultureInfo.InvariantCulture),
                allDay, false, tentative ? "Tentative" : "Busy", tentative ? "TentativelyAccepted" : "Accepted",
                location, "Avery Lee", "avery@example.com", false, recurring, category,
                location == "Microsoft Teams Meeting" ? "https://teams.microsoft.com/l/meetup-join/demo" : null,
                "https://outlook.office.com/calendar/", "Fictional demo appointment"));
        }
        for (var day = start.Date; day < end; day = day.AddDays(1))
        {
            ct.ThrowIfCancellationRequested();
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            Add(day, 9, 0, 60, "Design review", "Green", "Studio 2");
            Add(day, 10, 0, 30, "Team standup", "Blue", "Microsoft Teams Meeting", recurring: true);
            Add(day, 10, 30, 30, "Focus time", "Purple");
            Add(day, 12, 0, 60, "Lunch with Morgan", "Green", "Sunrise Bagels");
            Add(day, 13, 0, 120, "Roadmap workshop", "Purple", "Microsoft Teams Meeting");
            Add(day, 13, 30, 30, "Customer feedback", "Red", tentative: true);
            Add(day, 16, 0, 45, "Catch up with Taylor", "Blue", "Microsoft Teams Meeting");
        }
        Add(DateTime.Today, 0, 0, 1440, "Product planning week", "Green", allDay: true);
        return Task.FromResult(new CalendarData(events, new Dictionary<string, string>
        {
            ["Green"] = "Preset19", ["Blue"] = "Preset7", ["Purple"] = "Preset8", ["Red"] = "Preset15"
        }));
    }
}
