using System.Globalization;

namespace TravelSkyPnrRt.Api.Parsing.TravelSky;

/// <summary>RT 日期处理。</summary>
internal static class RtDates
{
    // 无年份的日期允许比参考日期早这么多天（刚飞过的航段），更早的算作下一年
    private const int PastToleranceDays = 65;
    private static readonly string[] WeekDays = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>解析航段日期："19SEP"、"WE19SEP"、"MO10MAR25"。无年份时用星期和参考日期推断。</summary>
    public static DateOnly? Flight(string value, DateOnly reference, out bool weekdayMismatch)
    {
        weekdayMismatch = false;
        DayOfWeek? weekDay = null;
        if (value.Length > 2 && char.IsAsciiLetter(value[0]))
        {
            var i = Array.IndexOf(WeekDays, value[..2]);
            if (i < 0) return null;
            weekDay = (DayOfWeek)i;
            value = value[2..];
        }

        if (value.Length == 7) return Exact(value[..5], 2000 + int.Parse(value[5..]));

        var candidates = Enumerable.Range(reference.Year - 1, 3)
            .Select(y => Exact(value, y))
            .OfType<DateOnly>()
            .ToList();
        if (weekDay is not null)
        {
            var sameDay = candidates.Where(d => d.DayOfWeek == weekDay).ToList();
            if (sameDay.Count > 0) candidates = sameDay;
            else weekdayMismatch = true;
        }

        var earliest = reference.AddDays(-PastToleranceDays);
        var upcoming = candidates.Where(d => d >= earliest).Order().ToList();
        if (upcoming.Count > 0) return upcoming[0];
        return candidates.Count > 0 ? candidates.Max() : null;
    }

    private static DateOnly? Exact(string dayMonth, int year) =>
        DateOnly.TryParseExact($"{dayMonth}{year}", "ddMMMyyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
}
