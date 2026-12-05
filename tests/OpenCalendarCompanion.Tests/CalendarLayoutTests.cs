using OpenCalendarCompanion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class CalendarLayoutTests
{
    static readonly DateTime Day = new(2026, 12, 3);

    [Fact]
    public void OverlappingEventsUseSeparateColumnsAndWidenIntoAvailableSpace()
    {
        var placements = CalendarLayout.Arrange(
            [Item("Long", 9, 0, 180), Item("First", 9, 0, 30), Item("Second", 9, 0, 60), Item("Later", 10, 0, 60)], Day);

        Assert.All(placements, placement => Assert.Equal(3, placement.Columns));
        Assert.Equal(3, placements.Where(placement => placement.StartMinute == 540).Select(placement => placement.Column).Distinct().Count());
        var later = Assert.Single(placements, placement => placement.Item.Event.Subject == "Later");
        Assert.Equal(1, later.Column);
        Assert.Equal(2, later.Span);
    }

    [Fact]
    public void AdjacentMeetingsDoNotOverlapAndAllDayEventsAreNotInTheTimeline()
    {
        var allDay = Item("Holiday", 0, 0, 1440);
        var placements = CalendarLayout.Arrange([Item("First", 9, 0, 60), Item("Second", 10, 0, 60), allDay], Day);

        Assert.Equal(2, placements.Count);
        Assert.All(placements, placement => Assert.Equal(1, placement.Columns));
        Assert.True(allDay.IsAllDay);
    }

    [Fact]
    public void CrossMidnightEventsAreClippedAndExcludedAtTheirExclusiveEnd()
    {
        var item = Item("Overnight", 23, 0, 120);

        var first = Assert.Single(CalendarLayout.Arrange([item], Day));
        var second = Assert.Single(CalendarLayout.Arrange([item], Day.AddDays(1)));

        Assert.Equal(1380, first.StartMinute);
        Assert.Equal(1440, first.EndMinute);
        Assert.Equal(0, second.StartMinute);
        Assert.Equal(60, second.EndMinute);
        Assert.False(Item("Late", 23, 0, 60).OccursOn(Day.AddDays(1)));
    }

    [Fact]
    public void TimelineUsesWallClockMinutesOnDaylightSavingTransitionDays()
    {
        var day = new DateTime(2026, 3, 8);
        var item = Item("Morning", 3, 30, 60);
        item = item with { Start = day.AddHours(3.5), End = day.AddHours(4.5) };

        var placement = Assert.Single(CalendarLayout.Arrange([item], day));

        Assert.Equal(210, placement.StartMinute);
        Assert.Equal(270, placement.EndMinute);
    }

    [Fact]
    public void SearchIncludesOrganizerLocationAndPreviewWithoutCaseSensitivity()
    {
        var item = Item("Review", 9, 0, 60);
        item = item with { Event = item.Event with { Location = "Studio", Organizer = "Avery", Preview = "Roadmap" } };

        Assert.True(item.Matches("review"));
        Assert.True(item.Matches("STUDIO"));
        Assert.True(item.Matches("avery"));
        Assert.True(item.Matches("roadmap"));
        Assert.False(item.Matches("Missing"));
    }

    [Fact]
    public void UpcomingSkipsCancelledDeclinedFreeAndFinishedMeetings()
    {
        var cancelled = Item("Cancelled", 9, 0, 60);
        var declined = Item("Declined", 9, 0, 60);
        var free = Item("Free", 9, 0, 60);
        var current = Item("Current", 9, 30, 60);
        CalendarItem[] events =
        [
            cancelled with { Event = cancelled.Event with { IsCancelled = true } },
            declined with { Event = declined.Event with { Response = "Declined" } },
            free with { Event = free.Event with { ShowAs = "Free" } },
            Item("Finished", 8, 0, 60),
            Item("Next", 11, 0, 60),
            current
        ];

        Assert.Equal(current, CalendarLayout.Upcoming(events, Day.AddHours(10)));
    }

    static CalendarItem Item(string subject, int hour, int minute, int duration)
    {
        var start = Day.AddHours(hour).AddMinutes(minute);
        var end = start.AddMinutes(duration);
        return CalendarItem.From(new CalendarEvent(subject, subject, start.ToString("s"), end.ToString("s"),
            false, false, "Busy", "Accepted", null, null, null, false, false, null, null, null, null));
    }
}
