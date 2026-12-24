using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TravelSkyPnrRt.Core.Parsing.TravelSky;

/// <summary>RT 日期处理。</summary>
internal static class RtDates
{
    // 无年份的日期允许比参考日期早这么多天（刚飞过的航段），更早的算作下一年
    private const int PastToleranceDays = 65;
    private static readonly string[] WeekDays = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

    /// <summary>解析航段日期："19SEP"、"WE19SEP"、"MO10MAR25"。无年份时用星期和参考日期推断。</summary>
    public static DateTime? Flight(string value, DateTime reference, out bool weekdayMismatch)
    {
        weekdayMismatch = false;
        DayOfWeek? weekDay = null;
        if (value.Length > 2 && char.IsLetter(value[0]))
        {
            var i = Array.IndexOf(WeekDays, value.Substring(0, 2));
            if (i < 0) return null;
            weekDay = (DayOfWeek)i;
            value = value.Substring(2);
        }

        if (value.Length == 7) return Exact(value.Substring(0, 5), 2000 + int.Parse(value.Substring(5), CultureInfo.InvariantCulture));

        var candidates = Enumerable.Range(reference.Year - 1, 3)
            .Select(y => Exact(value, y))
            .Where(d => d.HasValue)
            .Select(d => d.Value)
            .ToList();
        if (weekDay.HasValue)
        {
            var sameDay = candidates.Where(d => d.DayOfWeek == weekDay.Value).ToList();
            if (sameDay.Count > 0) candidates = sameDay;
            else weekdayMismatch = true;
        }

        var earliest = reference.AddDays(-PastToleranceDays);
        var upcoming = candidates.Where(d => d >= earliest).OrderBy(d => d).ToList();
        if (upcoming.Count > 0) return upcoming[0];
        return candidates.Count > 0 ? candidates.Max() : (DateTime?)null;
    }

    private static DateTime? Exact(string dayMonth, int year) =>
        DateTime.TryParseExact($"{dayMonth}{year}", "ddMMMyyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : (DateTime?)null;
}
