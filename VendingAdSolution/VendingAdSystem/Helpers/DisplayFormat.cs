using System.Globalization;

namespace VendingAdSystem.Helpers;

/// <summary>
/// English display formatting for the portal. Inputs are UTC instants (converted to the
/// portal's Vietnam wall-clock time) or local times of day, matching how schedules are stored.
/// </summary>
public static class DisplayFormat
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    public static string Date(DateTime utc)
        => VietnamTimeFormatter.ToVietnamTime(utc).ToString("MMM d, yyyy", English);

    public static string ShortDate(DateTime utc)
        => VietnamTimeFormatter.ToVietnamTime(utc).ToString("MMM d", English);

    public static string DateAndTime(DateTime utc)
        => VietnamTimeFormatter.ToVietnamTime(utc).ToString("MMM d, yyyy · HH:mm", English);

    public static string LongDate(DateTime localDate)
        => localDate.ToString("dddd, MMMM d", English);

    /// <summary>"Dec 8 – Jan 15, 2027", "Dec 8 – 20, 2026" or "Dec 8, 2026".</summary>
    public static string DateRange(DateTime startUtc, DateTime endUtc)
    {
        var start = VietnamTimeFormatter.ToVietnamTime(startUtc).Date;
        var end = VietnamTimeFormatter.ToVietnamTime(endUtc).Date;

        if (start == end)
            return start.ToString("MMM d, yyyy", English);
        if (start.Year != end.Year)
            return $"{start.ToString("MMM d, yyyy", English)} – {end.ToString("MMM d, yyyy", English)}";
        if (start.Month == end.Month)
            return $"{start.ToString("MMM d", English)} – {end.ToString("d, yyyy", English)}";
        return $"{start.ToString("MMM d", English)} – {end.ToString("MMM d, yyyy", English)}";
    }

    public static string Time(TimeSpan timeOfDay) => timeOfDay.ToString(@"hh\:mm", English);

    /// <summary>When a schedule next starts, as "Today · 21:00", "Tomorrow · 06:00" or "Sat, Dec 13 · 08:00".</summary>
    public static string NextStart(VendingAdSystem.Domain.Entities.PlaybackSchedule schedule, DateTime utcNow)
    {
        var today = VietnamTimeFormatter.ToVietnamTime(utcNow);
        var startDate = VietnamTimeFormatter.ToVietnamTime(schedule.StartDate).Date;
        var day = today.Date < startDate
            ? startDate
            : schedule.StartTime > today.TimeOfDay ? today.Date : today.Date.AddDays(1);

        var label = day == today.Date ? "Today"
            : day == today.Date.AddDays(1) ? "Tomorrow"
            : day.ToString(day.Year == today.Year ? "ddd, MMM d" : "MMM d, yyyy", English);
        return $"{label} · {Time(schedule.StartTime)}";
    }

    public static string TimeRange(TimeSpan start, TimeSpan end) => $"{Time(start)} – {Time(end)}";

    /// <summary>
    /// Where a schedule stands right now, for display: on air, between daily windows, upcoming, paused or ended.
    /// Mirrors the playback resolver's rules (daily window in Vietnam time, immediate schedules run until their end time).
    /// </summary>
    public static ScheduleStatus Status(VendingAdSystem.Domain.Entities.PlaybackSchedule schedule, DateTime utcNow)
    {
        var now = VietnamTimeFormatter.ToVietnamTime(utcNow);
        var firstDay = VietnamTimeFormatter.ToVietnamTime(schedule.StartDate).Date;
        var lastDay = VietnamTimeFormatter.ToVietnamTime(schedule.EndDate).Date;
        var ended = now.Date > lastDay || (now.Date == lastDay && now.TimeOfDay > schedule.EndTime);

        if (ended)
            return new ScheduleStatus("ended", "Ended", $"Ended {lastDay.ToString("MMM d", English)}");
        if (!schedule.IsActive)
            return new ScheduleStatus("paused", "Paused", "Resume to play it again");
        if (now.Date < firstDay)
            return new ScheduleStatus("upcoming", "Upcoming", $"Starts {NextStart(schedule, utcNow)}");

        var startedImmediately = schedule.IsImmediate
            && schedule.ImmediateStartedAt.HasValue
            && schedule.ImmediateStartedAt.Value.Date == utcNow.Date;
        var inWindow = startedImmediately
            ? now.TimeOfDay <= schedule.EndTime
            : now.TimeOfDay >= schedule.StartTime && now.TimeOfDay <= schedule.EndTime;
        if (inWindow)
            return new ScheduleStatus("onair", "On air", $"Until {Time(schedule.EndTime)} today");

        return new ScheduleStatus("waiting", "Scheduled", $"Next {NextStart(schedule, utcNow)}");
    }

    /// <summary>"Just now", "4 min ago", "3 h ago", "Yesterday", "5 days ago", then the date.</summary>
    public static string Relative(DateTime? utc, DateTime utcNow)
    {
        if (!utc.HasValue)
            return "Never";

        var elapsed = utcNow - utc.Value;
        if (elapsed < TimeSpan.FromMinutes(1))
            return "Just now";
        if (elapsed < TimeSpan.FromHours(1))
            return $"{(int)elapsed.TotalMinutes} min ago";
        if (elapsed < TimeSpan.FromDays(1))
            return $"{(int)elapsed.TotalHours} h ago";
        if (elapsed < TimeSpan.FromDays(2))
            return "Yesterday";
        if (elapsed < TimeSpan.FromDays(7))
            return $"{(int)elapsed.TotalDays} days ago";
        return Date(utc.Value);
    }

    /// <summary>How long ago, without "ago": "47 min", "3 h", "2 days". Used as "Offline 2 days".</summary>
    public static string Since(DateTime? utc, DateTime utcNow)
    {
        if (!utc.HasValue)
            return "never seen";

        var elapsed = utcNow - utc.Value;
        if (elapsed < TimeSpan.FromMinutes(1))
            return "under a minute";
        if (elapsed < TimeSpan.FromHours(1))
            return $"{(int)elapsed.TotalMinutes} min";
        if (elapsed < TimeSpan.FromDays(1))
            return $"{(int)elapsed.TotalHours} h";
        var days = (int)elapsed.TotalDays;
        return days == 1 ? "1 day" : $"{days} days";
    }

    /// <summary>What a device is doing, for the status column: offline first, then local file, playing or idle.</summary>
    public static DeviceState DeviceStatus(bool isOnline, bool isLocalFile, bool hasCurrentSchedule) => (isOnline, isLocalFile, hasCurrentSchedule) switch
    {
        (false, _, _) => new DeviceState("offline", "Offline", "status--bad", 0),
        (true, true, _) => new DeviceState("local", "Local file", "status--warn", 2),
        (true, false, true) => new DeviceState("playing", "Playing", "status--ok", 3),
        _ => new DeviceState("idle", "Online · idle", "status--idle", 1)
    };

    public static string FileSize(long bytes)
    {
        if (bytes <= 0)
            return "–";
        if (bytes < 1024)
            return string.Create(English, $"{bytes} B");
        if (bytes < 1024 * 1024)
            return string.Create(English, $"{bytes / 1024d:0} KB");
        if (bytes < 1024L * 1024 * 1024)
            return string.Create(English, $"{bytes / 1024d / 1024d:0.#} MB");
        return string.Create(English, $"{bytes / 1024d / 1024d / 1024d:0.##} GB");
    }

    public static string Duration(int? seconds)
    {
        if (!seconds.HasValue || seconds.Value <= 0)
            return "–";
        var span = TimeSpan.FromSeconds(seconds.Value);
        return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss", English) : span.ToString(@"m\:ss", English);
    }

    public static string Plural(int count, string singular, string? plural = null)
        => $"{count.ToString("N0", English)} {(count == 1 ? singular : plural ?? singular + "s")}";
}

/// <param name="Key">onair, waiting, upcoming, paused or ended.</param>
public sealed record ScheduleStatus(string Key, string Label, string Detail);

/// <param name="Key">offline, local, playing or idle.</param>
/// <param name="Rank">Sort order with problems first.</param>
public sealed record DeviceState(string Key, string Label, string CssClass, int Rank);
