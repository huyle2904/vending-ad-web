using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using VendingAdSystem.Application.DTOs;
using VendingAdSystem.Application.Services;
using VendingAdSystem.Domain.Entities;

namespace VendingAdSystem.Controllers;

[Authorize]
[AutoValidateAntiforgeryToken]
public class PortalController : Controller
{
    private readonly ICurrentSession _currentSession;
    private readonly IDeviceService _deviceService;
    private readonly IMediaService _mediaService;
    private readonly IMediaUploadService _mediaUploadService;
    private readonly IPlaylistService _playlistService;
    private readonly ITimeService _timeService;
    private readonly IPlaylistManagementService _playlistManagementService;
    private readonly IPlaybackScheduleService _playbackScheduleService;
    private readonly IPlaybackScheduleResolver _scheduleResolver;
    private readonly IDevicePresenceService _devicePresenceService;
    private readonly IYouTubeService _youTubeService;
    private readonly ICacheService _cacheService;
    private readonly IMobilePlaybackCacheService _mobilePlaybackCacheService;

    public PortalController(
        ICurrentSession currentSession,
        IDeviceService deviceService,
        IMediaService mediaService,
        IMediaUploadService mediaUploadService,
        IPlaylistService playlistService,
        ITimeService timeService,
        IPlaylistManagementService playlistManagementService,
        IPlaybackScheduleService playbackScheduleService,
        IPlaybackScheduleResolver scheduleResolver,
        IDevicePresenceService devicePresenceService,
        IYouTubeService youTubeService,
        ICacheService cacheService,
        IMobilePlaybackCacheService mobilePlaybackCacheService)
    {
        _currentSession = currentSession;
        _deviceService = deviceService;
        _mediaService = mediaService;
        _mediaUploadService = mediaUploadService;
        _playlistService = playlistService;
        _timeService = timeService;
        _playlistManagementService = playlistManagementService;
        _playbackScheduleService = playbackScheduleService;
        _scheduleResolver = scheduleResolver;
        _devicePresenceService = devicePresenceService;
        _youTubeService = youTubeService;
        _cacheService = cacheService;
        _mobilePlaybackCacheService = mobilePlaybackCacheService;
    }

    private static string DateRangeText(PlaybackSchedule schedule)
    {
        return VendingAdSystem.Helpers.DisplayFormat.DateRange(schedule.StartDate, schedule.EndDate);
    }

    private static string TimeRangeText(PlaybackSchedule schedule)
    {
        return VendingAdSystem.Helpers.DisplayFormat.TimeRange(schedule.StartTime, schedule.EndTime);
    }

    private static string? ScheduleThumbnailUrl(PlaybackSchedule schedule)
    {
        return schedule.Items
            .OrderBy(item => item.OrderIndex)
            .Select(item => item.Media?.ThumbnailUrl)
            .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));
    }

    private static string LastSeenText(Device device)
    {
        return device.LastSeen.HasValue
            ? VendingAdSystem.Helpers.DisplayFormat.DateAndTime(device.LastSeen.Value)
            : "Never";
    }

    private bool IsPortalLoggedIn()
    {
        return _currentSession.IsPortalLoggedIn;
    }

    [HttpGet("/portal")]
    public IActionResult Index()
    {
        return RedirectToAction("Dashboard");
    }

    [HttpGet("/")]
    [HttpGet("/dashboard")]
    [AllowAnonymous]
    public IActionResult DashboardHome()
    {
        if (_currentSession.IsAdminLoggedIn || User.IsInRole("Admin"))
            return RedirectToAction("Index", "Admin");

        if (_currentSession.IsPortalLoggedIn || User.IsInRole("User"))
            return RedirectToAction("Dashboard", "Portal");

        return RedirectToAction("Login", "Account");
    }

    [HttpGet("/upload")]
    public IActionResult Upload()
    {
        if (_currentSession.IsAdminLoggedIn || User.IsInRole("Admin"))
            return RedirectToAction("Videos", "Admin");

        if (!_currentSession.IsPortalLoggedIn && !User.IsInRole("User"))
            return RedirectToAction("Login", "Account");

        return RedirectToAction("Videos");
    }

    [HttpGet("/portal/dashboard")]
    public async Task<IActionResult> Dashboard()
    {
        if (!IsPortalLoggedIn())
            return RedirectToAction("Login", "Account");

        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return RedirectToAction("Login", "Account");

        var devices = await _deviceService.GetUserDevicesAsync(userId.Value);

        var schedules = await _playbackScheduleService.GetForUserAsync(userId.Value);
        var now = _timeService.UtcNow;
        var vietnamNow = _timeService.ToVietnamTime(now);
        var currentByDevice = new Dictionary<int, PlaybackSchedule>();
        var upcomingByDevice = new Dictionary<int, PlaybackSchedule>();

        foreach (var device in devices)
        {
            var current = _scheduleResolver.ResolveCurrentForDevice(schedules, device.Id, now);

            var upcoming = _scheduleResolver.ResolveUpcomingForDevice(schedules, device.Id, now, current?.Id);

            if (current != null)
                currentByDevice[device.Id] = current;
            if (upcoming != null)
                upcomingByDevice[device.Id] = upcoming;
        }

        var currentSchedules = currentByDevice.Values
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .OrderBy(s => s.StartTime)
            .ToList();
        var upcomingSchedules = upcomingByDevice.Values
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .OrderBy(s => _scheduleResolver.GetNextScheduleStartUtc(s, now))
            .ToList();
        var onlineByDeviceCode = await GetOnlineDeviceMapAsync(devices, now);
        var onlineDevices = onlineByDeviceCode.Count(x => x.Value);
        var playlists = await _playlistManagementService.GetPlaylistsForUserAsync(userId.Value);
        var medias = await _mediaService.GetUserMediaAsync(userId.Value);
        var nowPlaying = currentSchedules.FirstOrDefault();
        var upcomingScheduleCard = upcomingSchedules.FirstOrDefault();

        var vm = new DashboardViewModel
        {
            DateFilterLabel = VendingAdSystem.Helpers.DisplayFormat.LongDate(vietnamNow),
            Kpis = new List<KpiViewModel>
            {
                new() { Key = "total", Label = "Devices", Value = devices.Count.ToString(), Description = "", Icon = "bi-pc-display", Tone = "primary" },
                new() { Key = "online", Label = "Online", Value = onlineDevices.ToString(), Description = "", Icon = "bi-wifi", Tone = "success" },
                new() { Key = "offline", Label = "Offline", Value = (devices.Count - onlineDevices).ToString(), Description = "", Icon = "bi-power", Tone = "danger" },
                new() { Key = "playing", Label = "Playing now", Value = currentSchedules.Count.ToString(), Description = "", Icon = "bi-play-circle", Tone = "warning" },
                new() { Key = "upcoming", Label = "Up next", Value = upcomingSchedules.Count.ToString(), Description = "", Icon = "bi-list-task", Tone = "info" },
                new() { Key = "videos", Label = "Videos", Value = medias.Count.ToString(), Description = "", Icon = "bi-collection-play", Tone = "primary" }
            },
            NowPlaying = nowPlaying == null ? new PlaylistViewModel { IsEmpty = true } : new PlaylistViewModel
            {
                Name = nowPlaying.Name,
                DateText = DateRangeText(nowPlaying),
                TimeText = TimeRangeText(nowPlaying),
                DeviceCode = nowPlaying.Devices.OrderBy(d => d.Device.DeviceCode).Select(d => d.Device.DeviceCode).FirstOrDefault() ?? "N/A",
                VideoCount = nowPlaying.Items.Count,
                ThumbnailUrl = ScheduleThumbnailUrl(nowPlaying),
                CtaUrl = "/portal/schedules"
            },
            Upcoming = upcomingScheduleCard == null ? new PlaylistViewModel { IsEmpty = true } : new PlaylistViewModel
            {
                Name = upcomingScheduleCard.Name,
                DateText = DateRangeText(upcomingScheduleCard),
                TimeText = TimeRangeText(upcomingScheduleCard),
                DeviceCode = upcomingScheduleCard.Devices.OrderBy(d => d.Device.DeviceCode).Select(d => d.Device.DeviceCode).FirstOrDefault() ?? "N/A",
                VideoCount = upcomingScheduleCard.Items.Count,
                ThumbnailUrl = ScheduleThumbnailUrl(upcomingScheduleCard),
                CtaUrl = "/portal/schedules"
            },
            Devices = devices
                .Select(device =>
            {
                var current = currentByDevice.ContainsKey(device.Id) ? currentByDevice[device.Id] : null;
                var next = upcomingByDevice.ContainsKey(device.Id) ? upcomingByDevice[device.Id] : null;
                var isOnline = onlineByDeviceCode.GetValueOrDefault(device.DeviceCode);
                return new DeviceViewModel
                {
                    Id = device.Id,
                    DeviceCode = device.DeviceCode,
                    Location = string.IsNullOrWhiteSpace(device.Location) ? string.Empty : device.Location,
                    IsOnline = isOnline,
                    CurrentPlaylist = current?.Name ?? string.Empty,
                    UpcomingPlaylist = next?.Name ?? string.Empty,
                    ContentCount = current?.Items.Count ?? 0,
                    LastActiveText = LastSeenText(device),
                    IsLocal = string.Equals(device.PlaybackMode, "Local", StringComparison.OrdinalIgnoreCase),
                    LocalFileName = device.LocalFileName,
                    LastSeenUtc = device.LastSeen,
                    CurrentTimeText = current == null ? string.Empty : TimeRangeText(current),
                    CurrentThumbnailUrl = current == null ? null : ScheduleThumbnailUrl(current),
                    UpcomingStartText = next == null ? string.Empty : VendingAdSystem.Helpers.DisplayFormat.NextStart(next, now)
                };
            })
            .OrderBy(d => d.DeviceCode)
            .ToList(),
            PlayingNow = currentSchedules.Select(s => new ScheduleRowViewModel
            {
                Id = s.Id,
                Name = s.Name,
                TimeText = TimeRangeText(s),
                WhenText = $"Until {VendingAdSystem.Helpers.DisplayFormat.Time(s.EndTime)}",
                DeviceCount = s.Devices.Count,
                VideoCount = s.Items.Count,
                ThumbnailUrl = ScheduleThumbnailUrl(s)
            }).ToList(),
            UpNext = upcomingSchedules.Take(5).Select(s => new ScheduleRowViewModel
            {
                Id = s.Id,
                Name = s.Name,
                TimeText = TimeRangeText(s),
                WhenText = VendingAdSystem.Helpers.DisplayFormat.NextStart(s, now),
                DeviceCount = s.Devices.Count,
                VideoCount = s.Items.Count,
                ThumbnailUrl = ScheduleThumbnailUrl(s)
            }).ToList(),
            Activity = RecentActivity(devices, schedules, medias, playlists),
            UtcNow = now
        };

        return View(vm);
    }

    // The latest changes to this operator's fleet and content, newest first.
    private static List<ActivityViewModel> RecentActivity(List<Device> devices, List<PlaybackSchedule> schedules, List<Media> medias, List<Playlist> playlists)
    {
        var events = new List<ActivityViewModel>();
        events.AddRange(medias.Select(m => new ActivityViewModel { UtcTime = m.UploadedAt, Icon = m.MediaType == MediaType.YouTube ? "bi-youtube" : "bi-upload", Text = (m.MediaType == MediaType.YouTube ? "Linked " : "Uploaded ") + m.FileName, Href = m.MediaType == MediaType.YouTube ? "/portal/youtube" : "/portal/videos" }));
        const string playNowPrefix = "Play now: ";
        events.AddRange(schedules.Select(s => new ActivityViewModel
        {
            UtcTime = s.CreatedAt,
            Icon = s.IsImmediate ? "bi-play-fill" : "bi-calendar3",
            Text = (s.IsImmediate ? "Played " : "Scheduled ")
                + (s.IsImmediate && s.Name.StartsWith(playNowPrefix, StringComparison.Ordinal) ? s.Name[playNowPrefix.Length..] : s.Name)
                + " on " + VendingAdSystem.Helpers.DisplayFormat.Plural(s.Devices.Count, "device"),
            Href = "/portal/schedules"
        }));
        events.AddRange(playlists.Select(p => new ActivityViewModel { UtcTime = p.CreatedAt, Icon = "bi-list-ul", Text = "Created playlist " + p.Name, Href = "/portal/playlist" }));
        events.AddRange(devices.Where(d => d.ClaimedAt.HasValue).Select(d => new ActivityViewModel { UtcTime = d.ClaimedAt!.Value, Icon = "bi-display", Text = "Paired " + d.DeviceCode, Href = "/portal/devices" }));
        return events.OrderByDescending(e => e.UtcTime).Take(8).ToList();
    }

    [HttpGet("/portal/videos")]
    public async Task<IActionResult> Videos([FromQuery] string? q, [FromQuery] string? sortBy, [FromQuery] string? sortDir)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return RedirectToAction("Login", "Account");

        var sortByKey = string.IsNullOrWhiteSpace(sortBy) ? "uploadedAt" : sortBy.Trim().ToLowerInvariant();
        var isAsc = string.Equals(sortDir, "asc", StringComparison.OrdinalIgnoreCase);

        ViewBag.VideoQuery = q ?? string.Empty;
        ViewBag.VideoSortBy = sortByKey;
        ViewBag.VideoSortDir = isAsc ? "asc" : "desc";

        var videos = await _mediaService.GetUserMediaAsync(userId.Value, q, sortBy, !isAsc);
        return View(videos);
    }

    [HttpGet("/portal/devices")]
    public async Task<IActionResult> Devices([FromQuery] string? q, [FromQuery] string? status, [FromQuery] string? sortBy, [FromQuery] string? sortDir)
    {
        if (!IsPortalLoggedIn())
            return RedirectToAction("Login", "Account");

        var userId = _currentSession.UserId ?? 0;

        var devices = await _deviceService.GetUserDevicesAsync(userId);

        var schedules = await _playbackScheduleService.GetForUserAsync(userId);
        var now = _timeService.UtcNow;
        var vietnamNow = _timeService.ToVietnamTime(now);
        var currentByDevice = new Dictionary<int, PlaybackSchedule>();
        var upcomingByDevice = new Dictionary<int, PlaybackSchedule>();

        foreach (var device in devices)
        {
            var current = _scheduleResolver.ResolveCurrentForDevice(schedules, device.Id, now);

            var upcoming = _scheduleResolver.ResolveUpcomingForDevice(schedules, device.Id, now, current?.Id);

            if (current != null)
                currentByDevice[device.Id] = current;
            if (upcoming != null)
                upcomingByDevice[device.Id] = upcoming;
        }

        var onlineByDeviceCode = await GetOnlineDeviceMapAsync(devices, now);
        var onlineCount = onlineByDeviceCode.Count(x => x.Value);
        var visibleDevices = devices.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var keyword = q.Trim();
            visibleDevices = visibleDevices.Where(d =>
                d.DeviceCode.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(d.Location) && d.Location.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        }

        var statusKey = string.IsNullOrWhiteSpace(status) ? string.Empty : status.Trim().ToLowerInvariant();
        visibleDevices = statusKey switch
        {
            "online" => visibleDevices.Where(d => onlineByDeviceCode.GetValueOrDefault(d.DeviceCode)),
            "offline" => visibleDevices.Where(d => !onlineByDeviceCode.GetValueOrDefault(d.DeviceCode)),
            _ => visibleDevices
        };

        var sortByKey = string.Equals(sortBy, "lastSeen", StringComparison.OrdinalIgnoreCase) ? "lastSeen" : "deviceCode";
        var isAsc = !string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);
        visibleDevices = sortByKey switch
        {
            "lastSeen" => isAsc
                ? visibleDevices.OrderBy(d => d.LastSeen ?? DateTime.MinValue)
                : visibleDevices.OrderByDescending(d => d.LastSeen ?? DateTime.MinValue),
            _ => isAsc
                ? visibleDevices.OrderBy(d => d.DeviceCode)
                : visibleDevices.OrderByDescending(d => d.DeviceCode)
        };

        var playlists = await _playlistManagementService.GetPlaylistsForUserAsync(userId);
        var medias = await _mediaService.GetUserMediaAsync(userId);

        ViewBag.TotalDevices = devices.Count;
        ViewBag.OnlineCount = onlineCount;
        ViewBag.OfflineCount = devices.Count - onlineCount;
        ViewBag.CurrentScheduleByDevice = currentByDevice;
        ViewBag.UpcomingScheduleByDevice = upcomingByDevice;
        ViewBag.Playlists = playlists;
        ViewBag.Medias = medias;
        ViewBag.Schedules = schedules;
        ViewBag.UtcNow = now;
        ViewBag.DeviceQuery = q ?? string.Empty;
        ViewBag.DeviceStatus = statusKey is "online" or "offline" ? statusKey : string.Empty;
        ViewBag.DeviceSortBy = sortByKey;
        ViewBag.DeviceSortDir = isAsc ? "asc" : "desc";
        ViewBag.VietnamNow = vietnamNow;
        ViewBag.OnlineByDeviceCode = onlineByDeviceCode;

        return View("~/Views/PortalDevices/Index.cshtml", visibleDevices.ToList());
    }

    private async Task<Dictionary<string, bool>> GetOnlineDeviceMapAsync(IEnumerable<Device> devices, DateTime utcNow)
    {
        var checks = devices.Select(async device => new
        {
            device.DeviceCode,
            IsOnline = await _devicePresenceService.IsOnlineAsync(device.DeviceCode, device.LastSeen, utcNow)
        });

        var results = await Task.WhenAll(checks);
        return results.ToDictionary(x => x.DeviceCode, x => x.IsOnline);
    }

    [HttpPost("/portal/devices")]
    public async Task<IActionResult> ClaimDevice([FromForm] string claimCode)
    {
        if (!IsPortalLoggedIn())
            return RedirectToAction("Login", "Account");

        if (string.IsNullOrWhiteSpace(claimCode))
        {
            TempData["Error"] = "Enter the 6-digit pairing code shown on the device.";
            return RedirectToAction("Devices");
        }

        var userId = _currentSession.UserId ?? 0;
        var result = await _deviceService.ClaimAsync(claimCode, userId, _timeService.UtcNow);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("Devices");
    }

    [HttpPost("/portal/devices/delete")]
    public async Task<IActionResult> DeleteDevice([FromForm] int deviceId)
    {
        if (!IsPortalLoggedIn())
            return Unauthorized();

        var userId = _currentSession.UserId ?? 0;
        var device = await _deviceService.GetDeviceForUserAsync(deviceId, userId);

        if (device == null)
        {
            TempData["Error"] = "That device no longer exists.";
            return RedirectToAction("Devices");
        }

        var deviceCode = device.DeviceCode;
        var result = await _deviceService.UnassignFromUserAsync(deviceId, userId, _timeService.UtcNow);

        if (result.Success)
        {
            await _cacheService.RemoveAsync(_mobilePlaybackCacheService.PlaybackStateKey(deviceCode));
            await _cacheService.RemoveAsync(_mobilePlaybackCacheService.DeviceActiveScheduleKey(deviceCode));
        }

        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("Devices");
    }

    [HttpGet("/portal/playlist")]
    public async Task<IActionResult> Playlist()
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return RedirectToAction("Login", "Account");

        var playlists = await _playlistManagementService.GetPlaylistsForUserAsync(userId.Value);
        ViewBag.PlaylistDraftName = TempData["PlaylistDraftName"] as string ?? string.Empty;
        ViewBag.Medias = await _mediaService.GetUserMediaAsync(userId.Value);
        return View(playlists);
    }

    [HttpPost("/portal/playlist/create")]
    public async Task<IActionResult> CreatePlaylist([FromForm] string name)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _playlistManagementService.CreateTemplateAsync(name, userId.Value);
        if (!result.Success)
            TempData["PlaylistDraftName"] = name;
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("Playlist");
    }

    [HttpPost("/portal/videos/delete")]
    public async Task<IActionResult> DeleteVideo([FromForm] int videoId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _mediaUploadService.DeleteVideosAsync(new[] { videoId }, userId.Value);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction("Videos");
        }

        TempData["Success"] = result.Message;
        return RedirectToAction("Videos");
    }

    [HttpPost("/portal/videos/batch-delete")]
    public async Task<IActionResult> DeleteVideos([FromForm] List<int> videoIds)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _mediaUploadService.DeleteVideosAsync(videoIds, userId.Value);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("Videos");
    }

    [HttpPost("/portal/playlist/update-order")]
    public async Task<IActionResult> UpdatePlaylistOrder([FromBody] PlaylistOrderRequest request)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var updated = await _playlistManagementService.UpdatePlaylistOrderAsync(request.PlaylistId, request.Updates, userId.Value);
        if (!updated)
            return NotFound(new { success = false });

        return Ok(new { success = true });
    }

    [HttpPost("/portal/playlist/update")]
    public async Task<IActionResult> UpdatePlaylist([FromForm] UpdatePlaylistRequest request)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _playlistManagementService.UpdatePlaylistAsync(request, userId.Value);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction("Playlist");
        }

        TempData["Success"] = result.Message;
        return RedirectToAction("Playlist");
    }

    [HttpPost("/portal/playlist/delete")]
    public async Task<IActionResult> DeletePlaylist([FromForm] int playlistId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var deleted = await _playlistManagementService.DeletePlaylistAsync(playlistId, userId.Value);
        if (!deleted)
        {
            TempData["Error"] = "That playlist no longer exists.";
            return RedirectToAction("Playlist");
        }

        TempData["Success"] = "Playlist deleted.";
        return RedirectToAction("Playlist");
    }

    [HttpGet("/portal/schedules")]
    public async Task<IActionResult> Schedules()
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return RedirectToAction("Login", "Account");

        ViewBag.Devices = await _deviceService.GetUserDevicesAsync(userId.Value);
        ViewBag.Playlists = await _playlistManagementService.GetPlaylistsForUserAsync(userId.Value);
        ViewBag.Medias = await _mediaService.GetUserMediaAsync(userId.Value);
        ViewBag.ScheduleDraftJson = TempData["ScheduleDraftJson"] as string ?? string.Empty;
        var schedules = await _playbackScheduleService.GetForUserAsync(userId.Value);
        var sortedSchedules = schedules
            .OrderByDescending(s => s.IsActive)
            .ThenByDescending(s => s.CreatedAt)
            .ToList();
        return View("~/Views/Portal/Schedules.cshtml", sortedSchedules);
    }

    [HttpPost("/portal/schedules/create")]
    public async Task<IActionResult> CreateSchedule([FromForm] PlaybackScheduleRequest request, [FromForm] string actionType, [FromForm] string? sourceTab, [FromForm] int? selectedSourcePlaylistId, [FromForm] string? returnTo)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = actionType == "immediate"
            ? await _playbackScheduleService.CreateImmediateAsync(userId.Value, request)
            : await _playbackScheduleService.CreateAsync(userId.Value, request);
        if (!result.Success)
        {
            TempData["ScheduleDraftJson"] = JsonSerializer.Serialize(new
            {
                actionType,
                request.Name,
                startDate = request.StartDate.ToString("yyyy-MM-dd"),
                endDate = request.EndDate.ToString("yyyy-MM-dd"),
                startTime = request.StartTime.ToString(@"hh\:mm"),
                endTime = request.EndTime.ToString(@"hh\:mm"),
                deviceIds = request.DeviceIds,
                mediaIds = request.MediaIds,
                sourceTab = string.IsNullOrWhiteSpace(sourceTab) ? "media" : sourceTab,
                selectedSourcePlaylistId,
                request.PlaylistId
            });
        }
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        // The Devices page pushes content too; send the operator back where they started.
        return string.Equals(returnTo, "devices", StringComparison.Ordinal)
            ? RedirectToAction("Devices")
            : RedirectToAction("Schedules");
    }

    [HttpPost("/portal/schedules/toggle")]
    public async Task<IActionResult> ToggleSchedule([FromForm] int scheduleId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();
        await _playbackScheduleService.ToggleAsync(userId.Value, scheduleId);
        return RedirectToAction("Schedules");
    }

    [HttpPost("/portal/schedules/delete")]
    public async Task<IActionResult> DeleteSchedule([FromForm] int scheduleId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();
        await _playbackScheduleService.DeleteAsync(userId.Value, scheduleId);
        return RedirectToAction("Schedules");
    }

    [HttpPost("/portal/schedules/add-item")]
    public async Task<IActionResult> AddScheduleItem([FromForm] int scheduleId, [FromForm] int mediaId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _playbackScheduleService.AddItemAsync(userId.Value, scheduleId, mediaId);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("Schedules");
    }

    [HttpPost("/portal/schedules/remove-item")]
    public async Task<IActionResult> RemoveScheduleItem([FromForm] int scheduleItemId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var removed = await _playbackScheduleService.RemoveItemAsync(userId.Value, scheduleItemId);
        TempData[removed ? "Success" : "Error"] = removed ? "Video removed from the schedule." : "That video is no longer in the schedule.";
        return RedirectToAction("Schedules");
    }

    [HttpPost("/portal/schedules/update-item-order")]
    public async Task<IActionResult> UpdateScheduleItemOrder([FromBody] PlaybackScheduleItemOrderRequest request)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var updated = await _playbackScheduleService.UpdateItemOrderAsync(userId.Value, request.ScheduleId, request.Updates);
        if (!updated)
            return NotFound(new { success = false, message = "That schedule no longer exists." });

        return Ok(new { success = true });
    }

    [HttpPost("/portal/playlist/remove-item")]
    public async Task<IActionResult> RemovePlaylistItem([FromForm] int playlistItemId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var removed = await _playlistManagementService.RemovePlaylistItemAsync(playlistItemId, userId.Value);
        if (!removed)
        {
            TempData["Error"] = "That video is no longer in the playlist.";
            return RedirectToAction("Playlist");
        }

        TempData["Success"] = "Video removed from the playlist.";
        return RedirectToAction("Playlist");
    }

    [HttpPost("/portal/playlist/add-video")]
    public async Task<IActionResult> AddVideoToPlaylist([FromForm] int playlistId, [FromForm] List<int> mediaIds)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _playlistManagementService.AddMediasToPlaylistAsync(playlistId, mediaIds, userId.Value);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction("Playlist");
        }

        TempData["Success"] = result.Message;
        return RedirectToAction("Playlist");
    }

    [HttpGet("/portal/youtube")]
    public async Task<IActionResult> YouTube()
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return RedirectToAction("Login", "Account");

        var youTubeLinks = await _youTubeService.GetUserYouTubeLinksAsync(userId.Value);
        return View("~/Views/Portal/YouTube.cshtml", youTubeLinks);
    }

    [HttpPost("/portal/youtube/add")]
    public async Task<IActionResult> AddYouTubeLink([FromForm] string youtubeUrl)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var result = await _youTubeService.AddYouTubeLinkAsync(youtubeUrl, userId.Value);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction("YouTube");
    }

    [HttpPost("/portal/youtube/delete")]
    public async Task<IActionResult> DeleteYouTubeLink([FromForm] int mediaId)
    {
        var userId = _currentSession.UserId;
        if (userId == null || userId <= 0)
            return Unauthorized();

        var deleted = await _youTubeService.DeleteYouTubeLinkAsync(mediaId, userId.Value);
        TempData[deleted ? "Success" : "Error"] = deleted
            ? "YouTube link removed from your library."
            : "That YouTube link no longer exists.";
        return RedirectToAction("YouTube");
    }
}

public class PlaylistOrderRequest
{
    public int PlaylistId { get; set; }
    public List<VendingAdSystem.Application.DTOs.PlaylistOrderUpdate> Updates { get; set; } = new();
}
