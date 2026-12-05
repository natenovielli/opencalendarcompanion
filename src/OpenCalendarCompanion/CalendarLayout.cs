using System.Globalization;

namespace OpenCalendarCompanion;

internal sealed record CalendarItem(CalendarEvent Event, DateTime Start, DateTime End)
{
    public static CalendarItem From(CalendarEvent item) => new(item,
        DateTime.Parse(item.Start, CultureInfo.InvariantCulture),
        DateTime.Parse(item.End, CultureInfo.InvariantCulture));

    public bool IsAllDay => Event.IsAllDay || End - Start >= TimeSpan.FromDays(1);
    // Hiding all-day events uses Outlook's all-day flag; long timed events stay visible.
    public bool IsVisible(bool showAllDay) => showAllDay || !Event.IsAllDay;
    public bool OccursOn(DateTime day) => Start < day.Date.AddDays(1) && End > day.Date;
    public bool Matches(string query) => new[] { Event.Subject, Event.Location, Event.Organizer, Event.Preview }
        .Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
}

internal sealed record EventPlacement(CalendarItem Item, double StartMinute, double EndMinute, int Column, int Columns, int Span);

internal static class CalendarLayout
{
    public const double HourHeight = 72;

    public static DateTime WeekStart(DateTime day, bool mondayFirst) =>
        day.Date.AddDays(-(((int)day.DayOfWeek + (mondayFirst ? 6 : 0)) % 7));

    public static (int Year, int Number) IsoWeek(DateTime day) => (ISOWeek.GetYear(day), ISOWeek.GetWeekOfYear(day));

    public static IReadOnlyList<EventPlacement> Arrange(IEnumerable<CalendarItem> events, DateTime day)
    {
        double Minute(DateTime time) => time <= day.Date ? 0 :
            time >= day.Date.AddDays(1) ? 1440 : time.TimeOfDay.TotalMinutes;
        var items = events.Where(item => !item.IsAllDay && item.OccursOn(day))
            .Select(item => new EventPlacement(item, Minute(item.Start),
                Math.Max(Minute(item.End), Minute(item.Start) + 22 / HourHeight * 60), 0, 0, 1))
            .OrderBy(item => item.StartMinute).ThenByDescending(item => item.EndMinute).ToList();
        var result = new List<EventPlacement>();
        var cluster = new List<EventPlacement>();
        double clusterEnd = -1;

        void Flush()
        {
            var ends = new List<double>();
            for (var i = 0; i < cluster.Count; i++)
            {
                var column = ends.FindIndex(end => end <= cluster[i].StartMinute);
                if (column < 0) { column = ends.Count; ends.Add(0); }
                ends[column] = cluster[i].EndMinute;
                cluster[i] = cluster[i] with { Column = column };
            }
            foreach (var item in cluster)
            {
                var span = 1;
                for (var column = item.Column + 1; column < ends.Count; column++)
                {
                    if (cluster.Any(other => other.Column == column &&
                        other.StartMinute < item.EndMinute && other.EndMinute > item.StartMinute)) break;
                    span++;
                }
                result.Add(item with { Columns = ends.Count, Span = span });
            }
            cluster.Clear();
        }

        foreach (var item in items)
        {
            if (item.StartMinute >= clusterEnd && cluster.Count > 0) Flush();
            cluster.Add(item);
            clusterEnd = Math.Max(clusterEnd, item.EndMinute);
        }
        if (cluster.Count > 0) Flush();
        return result;
    }

    public static CalendarItem? Upcoming(IEnumerable<CalendarItem> events, DateTime now) =>
        events.Where(item => !item.IsAllDay && item.Start.Date == now.Date && item.End > now &&
            !item.Event.IsCancelled && item.Event.Response != "Declined" && item.Event.ShowAs != "Free")
            .OrderBy(item => item.Start).FirstOrDefault();
}
