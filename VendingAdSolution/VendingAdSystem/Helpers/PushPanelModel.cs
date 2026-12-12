using VendingAdSystem.Domain.Entities;

namespace VendingAdSystem.Helpers;

/// <summary>
/// Everything the "Push content" panel needs: the operator's devices (with the active schedules that
/// would block a new one in the same window), their videos and playlists, and where to land afterwards.
/// </summary>
public sealed class PushPanelModel
{
    public required IReadOnlyList<PushDevice> Devices { get; init; }
    public required IReadOnlyList<Media> Medias { get; init; }
    public required IReadOnlyList<Playlist> Playlists { get; init; }

    /// <summary>"devices" or "schedules": the page the create endpoint redirects back to.</summary>
    public required string ReturnTo { get; init; }

    /// <summary>The rejected request, when the server sent the operator back to fix it.</summary>
    public string? DraftJson { get; init; }

    public static PushPanelModel Build(
        IEnumerable<Device> devices,
        Func<Device, bool> isOnline,
        IEnumerable<PlaybackSchedule> schedules,
        IEnumerable<Media> medias,
        IEnumerable<Playlist> playlists,
        string returnTo,
        string? draftJson,
        DateTime utcNow)
    {
        var live = schedules
            .Where(s => s.IsActive && DisplayFormat.Status(s, utcNow).Key != "ended")
            .ToList();

        var pushDevices = devices
            .OrderBy(d => d.DeviceCode)
            .Select(d => new PushDevice(
                d.Id,
                d.DeviceCode,
                d.Location,
                LocationGroup(d.Location),
                isOnline(d),
                live.Where(s => s.Devices.Any(sd => sd.DeviceId == d.Id))
                    .Select(s => new PushWindow(
                        s.Name,
                        VietnamTimeFormatter.ToVietnamTime(s.StartDate).ToString("yyyy-MM-dd"),
                        VietnamTimeFormatter.ToVietnamTime(s.EndDate).ToString("yyyy-MM-dd"),
                        DisplayFormat.Time(s.StartTime),
                        DisplayFormat.Time(s.EndTime)))
                    .ToList()))
            .ToList();

        return new PushPanelModel
        {
            Devices = pushDevices,
            Medias = medias.ToList(),
            Playlists = playlists.Where(p => p.IsActive).ToList(),
            ReturnTo = returnTo,
            DraftJson = string.IsNullOrWhiteSpace(draftJson) ? null : draftJson
        };
    }

    /// <summary>The site part of a location such as "Riverside Mall · Level 1 atrium".</summary>
    public static string LocationGroup(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
            return "No location";
        var cut = location.IndexOfAny(new[] { '·', ',', '|' });
        var site = (cut > 0 ? location[..cut] : location).Trim();
        return site.Length == 0 ? "No location" : site;
    }
}

public sealed record PushDevice(int Id, string Code, string? Location, string Group, bool IsOnline, IReadOnlyList<PushWindow> Busy);

/// <summary>An active schedule window on a device: local dates (yyyy-MM-dd) and daily times (HH:mm).</summary>
public sealed record PushWindow(string Name, string StartDate, string EndDate, string StartTime, string EndTime);
