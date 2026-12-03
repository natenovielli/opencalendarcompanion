using Xunit;

namespace OpenCalendarCompanion.Tests;

public class MeetingLinkTests
{
    [Theory]
    [InlineData("https://zoom.us/j/123")]
    [InlineData("https://company.zoom.us/j/123")]
    [InlineData("https://webex.com/meet/room")]
    [InlineData("https://company.webex.com/meet/room")]
    [InlineData("https://gotomeeting.com/join/123")]
    [InlineData("https://app.gotomeeting.com/join/123")]
    [InlineData("https://chime.aws/123")]
    public void RecognizesSupportedMeetingHosts(string url)
    {
        Assert.Equal(url, OutlookRestSource.FindJoinUrl($"Join: {url}."));
    }

    [Theory]
    [InlineData("https://attackerzoom.us/j/123")]
    [InlineData("https://attackerwebex.com/meet/room")]
    [InlineData("https://attackergotomeeting.com/join/123")]
    [InlineData("https://attackerchime.aws/123")]
    [InlineData("https://zoom.us.attacker.com/j/123")]
    public void RejectsLookalikeHosts(string url)
    {
        Assert.Null(OutlookRestSource.FindJoinUrl(url));
    }

    [Theory]
    [InlineData("https://outlook.office.com/owa/?ItemID=A%2FB%2BC%3D&exvsurl=1&path=/calendar/item")]
    [InlineData("https://outlook.office365.com/owa/?path=%2Fcalendar%2Fitem&itemid=A%2FB%2BC%3D")]
    public void OutlookAppLinkUsesTheEncodedItemIdFromTheWebLink(string url)
    {
        Assert.Equal("https://outlook.office.com/calendar/applink/item/A%2FB%2BC%3D",
            OutlookRestSource.GetOutlookAppLink(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://outlook.office.com/calendar/item/A%2FB%2BC%3D")]
    [InlineData("https://outlook.office.com/owa/?itemid=&path=/calendar/item")]
    [InlineData("https://outlook.office.com/owa/?itemid=abc&itemid=def&path=/calendar/item")]
    public void OutlookAppLinkRequiresOneNonemptyItemId(string? url)
    {
        Assert.Null(OutlookRestSource.GetOutlookAppLink(url));
    }

    [Theory]
    [InlineData("A/B+C=", "msteams://teams.microsoft.com/l/meeting/details?eventId=A-B_C=")]
    [InlineData(null, null)]
    public void TeamsLinkUsesTheEventIdWithTeamsAlphabet(string? id, string? expected)
    {
        Assert.Equal(expected, OutlookRestSource.GetTeamsLink(id));
    }
}
