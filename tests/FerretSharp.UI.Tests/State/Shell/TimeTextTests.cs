using System.Globalization;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>R5b (review 3.31.0, B12): one way to write a duration in the footers, the LINQ console and the model page.</summary>
public sealed class TimeTextTests
{
    [Theory]
    [InlineData(12, "12 ms")]
    [InlineData(999, "999 ms")]
    [InlineData(1_400, "1,4 s")]
    [InlineData(59_940, "59,9 s")]
    [InlineData(125_000, "2 min 5 s")]
    public void Duration(int milliseconds, string text)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(text, TimeText.Duration(TimeSpan.FromMilliseconds(milliseconds)));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>Review 3.75.0, A26: dates and times follow the culture – fixed patterns showed the German form in en-US too.</summary>
    [Theory]
    [InlineData("de-DE", "12.10.2026 14:30", "12.10.2026", "14:30", "14:30:05")]
    [InlineData("en-US", "10/12/2026 2:30 PM", "10/12/2026", "2:30 PM", "2:30:05 PM")]
    public void Dates_and_times_follow_the_culture(string name, string dateAndTime, string date, string shortTime, string timeOfDay)
    {
        var local = new DateTime(2026, 10, 12, 14, 30, 5);
        var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
        try
        {
            Assert.Equal(dateAndTime, TimeText.DateAndTime(at).Replace('\u202F', ' '));
            Assert.Equal(date, TimeText.Date(at));
            Assert.Equal(shortTime, TimeText.ShortTime(at).Replace('\u202F', ' '));
            Assert.Equal(timeOfDay, TimeText.TimeOfDay(at).Replace('\u202F', ' '));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>Review 3.86.0, B2: five copies of "the time for today, otherwise date and time".</summary>
    [Fact]
    public void Short_is_the_time_alone_only_for_today()
    {
        var local = new DateTime(2026, 10, 12, 0, 5, 7);
        var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));

        Assert.Equal(TimeText.ShortTime(at), TimeText.Short(at, at.AddHours(23)));
        Assert.Equal(TimeText.TimeOfDay(at), TimeText.Short(at, at.AddHours(23), seconds: true));
        Assert.Equal(TimeText.DateAndTime(at), TimeText.Short(at, at.AddDays(1)));
        Assert.Equal(TimeText.DateAndTime(at), TimeText.Short(at, at.AddMinutes(-10), seconds: true)); // from yesterday, said shortly before midnight
    }

    [Theory]
    [InlineData(7, "0:07")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(-5, "0:00")]
    public void The_run_clock_shows_hours_from_the_first_on(int seconds, string text) => Assert.Equal(text, TimeText.Clock(TimeSpan.FromSeconds(seconds)));
}
