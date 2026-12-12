using VendingAdSystem.Application.Services;

namespace VendingAdSystem.Helpers;

/// <summary>
/// Online/offline counts for the signed-in operator's devices (or every assigned device for an
/// administrator), shown in the sidebar and the notifications menu. Loaded once per request.
/// </summary>
public sealed class FleetSummary
{
    private const string CacheKey = nameof(FleetSummary);

    public int Total { get; private init; }
    public int Online { get; private init; }
    public int Offline => Total - Online;
    public IReadOnlyList<OfflineDevice> OfflineDevices { get; private init; } = Array.Empty<OfflineDevice>();
    public DateTime UtcNow { get; private init; }

    public static async Task<FleetSummary?> ForRequestAsync(HttpContext context)
    {
        if (context.Items.TryGetValue(CacheKey, out var cached))
            return cached as FleetSummary;

        var services = context.RequestServices;
        var session = services.GetRequiredService<ICurrentSession>();
        var deviceService = services.GetRequiredService<IDeviceService>();
        var presence = services.GetRequiredService<IDevicePresenceService>();
        var utcNow = services.GetRequiredService<ITimeService>().UtcNow;

        var devices = session.IsPortalLoggedIn
            ? await deviceService.GetUserDevicesAsync(session.UserId!.Value)
            : session.IsAdminLoggedIn || context.User.IsInRole("Admin")
                ? (await deviceService.GetAllDevicesAsync()).Where(d => d.IsActive).ToList()
                : null;

        FleetSummary? summary = null;
        if (devices != null)
        {
            var offline = new List<OfflineDevice>();
            foreach (var device in devices)
            {
                if (!await presence.IsOnlineAsync(device.DeviceCode, device.LastSeen, utcNow))
                    offline.Add(new OfflineDevice(device.DeviceCode, device.Location, device.LastSeen));
            }

            summary = new FleetSummary
            {
                Total = devices.Count,
                Online = devices.Count - offline.Count,
                OfflineDevices = offline.OrderByDescending(d => d.LastSeen ?? DateTime.MinValue).ToList(),
                UtcNow = utcNow
            };
        }

        context.Items[CacheKey] = summary;
        return summary;
    }
}

public sealed record OfflineDevice(string DeviceCode, string? Location, DateTime? LastSeen);
