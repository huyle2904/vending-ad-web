using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Primitives;
using VendingAdSystem.Application.DTOs;
using VendingAdSystem.Application.Services;
using VendingAdSystem.Domain.Entities;
using VendingAdSystem.Filters;
using VendingAdSystem.Hubs;

namespace VendingAdSystem.Controllers;

[ApiController]
[Route("api/mobile")]
public class MobileApiController : ControllerBase
{
    private readonly IMobilePlaybackService _mobilePlaybackService;
    private readonly IDeviceCredentialService _deviceCredentialService;
    private readonly IDeviceService _deviceService;
    private readonly ITimeService _timeService;
    private readonly IHubContext<DeviceStatusHub> _hubContext;

    public MobileApiController(
        IMobilePlaybackService mobilePlaybackService,
        IDeviceCredentialService deviceCredentialService,
        IDeviceService deviceService,
        ITimeService timeService,
        IHubContext<DeviceStatusHub> hubContext)
    {
        _mobilePlaybackService = mobilePlaybackService;
        _deviceCredentialService = deviceCredentialService;
        _deviceService = deviceService;
        _timeService = timeService;
        _hubContext = hubContext;
    }

    [HttpPost("devices/register")]
    [MobileRateLimit(MobileRateLimitPolicy.Registration)]
    public async Task<IActionResult> RegisterDevice([FromBody] RegisterDeviceRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceName))
            return BadRequest(new { message = "Device name is required." });

        var normalizedDeviceName = request.DeviceName.Trim();
        if (normalizedDeviceName.Length > 100)
            return BadRequest(new { message = "Device name can be at most 100 characters." });

        var utcNow = _timeService.UtcNow;
        var deviceSecret = _deviceCredentialService.GenerateSecret();
        var device = new Device
        {
            DeviceCode = await _deviceService.GenerateDeviceCodeAsync(normalizedDeviceName),
            DeviceName = normalizedDeviceName,
            Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim(),
            ClaimCode = await _deviceService.GenerateClaimCodeAsync(),
            UserId = null,
            IsActive = true,
            LastSeen = utcNow
        };
        _deviceCredentialService.AssignSecret(device, deviceSecret, utcNow);

        await _deviceService.AddAsync(device);
        await _deviceService.SaveChangesAsync();

        return Ok(new RegisterDeviceResponseDto
        {
            Id = device.Id,
            DeviceCode = device.DeviceCode,
            DeviceName = device.DeviceName,
            Location = device.Location,
            ClaimCode = device.ClaimCode,
            DeviceSecret = deviceSecret,
            IsActive = device.IsActive,
            LastSeen = device.LastSeen
        });
    }

    [HttpGet("devices/{deviceCode}")]
    [MobileRateLimit(MobileRateLimitPolicy.DeviceInfo)]
    public async Task<IActionResult> GetDevice(string deviceCode)
    {
        if (string.IsNullOrWhiteSpace(deviceCode))
            return BadRequest(new { message = "Device code is required." });

        if (!await IsDeviceAuthenticatedAsync(deviceCode))
            return Unauthorized(new { message = "Invalid device credentials." });

        var response = await _mobilePlaybackService.GetDeviceAsync(deviceCode);
        if (response == null)
            return NotFound(new { message = "Device not found." });

        return Ok(response);
    }

    [HttpPost("heartbeat")]
    [MobileRateLimit(MobileRateLimitPolicy.Heartbeat)]
    public async Task<IActionResult> Heartbeat([FromBody] MobileHeartbeatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceCode))
            return BadRequest(new { message = "Device code is required." });

        if (!await IsDeviceAuthenticatedAsync(request.DeviceCode))
            return Unauthorized(new { message = "Invalid device credentials." });

        var response = await _mobilePlaybackService.HeartbeatAsync(
            request.DeviceCode,
            currentFileName: request.CurrentFileName);

        if (response == null)
            return NotFound(new { message = "Device not found." });

        // Broadcast real-time status to dashboard via SignalR
        await _hubContext.Clients.Group("dashboard").SendAsync("DeviceStatusUpdated", new
        {
            deviceCode = response.DeviceCode,
            playbackMode = response.PlaybackMode,
            currentFileName = response.CurrentFileName,
            isOnline = true,
            lastSeen = response.LastSeen,
            serverTimeUtc = response.ServerTimeUtc
        });

        return Ok(response);
    }

    [HttpGet("playback-state/{deviceCode}")]
    [MobileRateLimit(MobileRateLimitPolicy.PlaybackState)]
    public async Task<IActionResult> GetPlaybackState(string deviceCode)
    {
        if (string.IsNullOrWhiteSpace(deviceCode))
            return BadRequest(new { message = "Device code is required." });

        if (!await IsDeviceAuthenticatedAsync(deviceCode))
            return Unauthorized(new { message = "Invalid device credentials." });

        var response = await _mobilePlaybackService.GetPlaybackStateAsync(deviceCode);
        if (response == null)
            return NotFound(new { message = "Device not found." });

        return Ok(response);
    }

    [HttpPost("playback-mode")]
    [MobileRateLimit(MobileRateLimitPolicy.PlaybackState)]
    public async Task<IActionResult> SetPlaybackMode([FromBody] MobileSetPlaybackModeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceCode))
            return BadRequest(new { message = "Device code is required." });

        if (string.IsNullOrWhiteSpace(request.Mode) ||
            (request.Mode != "Online" && request.Mode != "Local"))
            return BadRequest(new { message = "Invalid mode. Use 'Online' or 'Local'." });

        if (!await IsDeviceAuthenticatedAsync(request.DeviceCode))
            return Unauthorized(new { message = "Invalid device credentials." });

        var response = await _mobilePlaybackService.SetPlaybackModeAsync(
            request.DeviceCode, request.Mode,
            request.LocalFileName, request.LocalFileStartedUtc);

        if (response == null)
            return NotFound(new { message = "Device not found." });

        // Broadcast mode change to dashboard via SignalR
        await _hubContext.Clients.Group("dashboard").SendAsync("DeviceStatusUpdated", new
        {
            deviceCode = response.DeviceCode,
            playbackMode = response.PlaybackMode,
            currentFileName = request.Mode == "Local" ? request.LocalFileName : (string?)null,
            isOnline = true,
            lastSeen = (DateTime?)null,
            serverTimeUtc = DateTime.UtcNow
        });

        return Ok(response);
    }

    private Task<bool> IsDeviceAuthenticatedAsync(string deviceCode)
    {
        return _deviceCredentialService.ValidateSecretAsync(deviceCode, GetDeviceSecret());
    }

    private string? GetDeviceSecret()
    {
        if (Request.Headers.TryGetValue("X-Device-Secret", out StringValues secretHeader))
            return secretHeader.FirstOrDefault();

        var authorization = Request.Headers.Authorization.FirstOrDefault();
        const string bearerPrefix = "Bearer ";
        if (!string.IsNullOrWhiteSpace(authorization) &&
            authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return authorization[bearerPrefix.Length..];
        }

        return null;
    }
}
