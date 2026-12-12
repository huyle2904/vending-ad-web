using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VendingAdSystem.Application.DTOs;
using VendingAdSystem.Application.Services;
using VendingAdSystem.Controllers;
using VendingAdSystem.Domain.Entities;
using VendingAdSystem.Infrastructure.Persistence;
using VendingAdSystem.Infrastructure.Repositories.Implementations;
using VendingAdSystem.Middleware;
using Xunit;

namespace VendingAd.Tests;

public class SecurityIntegrationTests
{
    [Fact]
    public async Task RequestWithoutCorrelationId_ReturnsGeneratedHeader()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();

        var response = await client.GetAsync("/account/login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.CorrelationIdHeader, out var values));
        Assert.Matches("^[a-f0-9]{32}$", Assert.Single(values));
    }

    [Fact]
    public async Task RequestWithCorrelationId_PreservesIncomingHeader()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/account/login");
        request.Headers.Add(CorrelationIdMiddleware.CorrelationIdHeader, "test-correlation-id");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.CorrelationIdHeader, out var values));
        Assert.Equal("test-correlation-id", Assert.Single(values));
    }

    [Fact]
    public async Task ContentSecurityPolicy_AllowsBrowserGeneratedVideoThumbnails()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();

        var response = await client.GetAsync("/account/login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var values));
        Assert.Contains("media-src 'self' blob:", Assert.Single(values));
    }

    [Fact]
    public async Task MetricsEndpoint_ExposesHttpAndCustomPrometheusMetrics()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedDeviceAsync("DEVICE-METRICS", "correct-secret");
        var client = factory.CreateClient();

        var loginPageResponse = await client.GetAsync("/account/login");
        Assert.Equal(HttpStatusCode.OK, loginPageResponse.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var playbackService = scope.ServiceProvider.GetRequiredService<IMobilePlaybackService>();
            var first = await playbackService.GetPlaybackStateAsync("DEVICE-METRICS");
            var second = await playbackService.GetPlaybackStateAsync("DEVICE-METRICS");

            Assert.NotNull(first);
            Assert.NotNull(second);
        }

        var metricsResponse = await client.GetAsync("/metrics");
        var metricsContent = await metricsResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
        Assert.Equal("text/plain", metricsResponse.Content.Headers.ContentType?.MediaType);
        Assert.Contains("http_request_duration_seconds", metricsContent);
        Assert.Contains("vendingad_active_devices", metricsContent);
        Assert.Contains("vendingad_cache_operations_total", metricsContent);
        Assert.Contains("area=\"playback_state\",result=\"hit\"", metricsContent);
        Assert.Contains("area=\"playback_state\",result=\"miss\"", metricsContent);
        Assert.Contains("vendingad_database_query_duration_seconds", metricsContent);
    }

    [Fact]
    public async Task AnonymousAdminRequest_RedirectsToLogin()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/account/login", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task UserRole_CannotViewAdminDashboard()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.UseTestUser(role: "User", userId: 10);

        var response = await client.GetAsync("/admin");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task MobileDeviceRequest_MissingDeviceSecret_ReturnsUnauthorized()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedDeviceAsync("DEVICE-001", "correct-secret");
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/mobile/devices/DEVICE-001");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MobileDeviceRequest_WrongDeviceSecret_ReturnsUnauthorized()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedDeviceAsync("DEVICE-001", "correct-secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Secret", "wrong-secret");

        var response = await client.GetAsync("/api/mobile/devices/DEVICE-001");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MobileDeviceRegister_WhenAnonymous_ReturnsClaimCodeAndUsableDeviceSecret()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/mobile/devices/register", new RegisterDeviceRequestDto
        {
            DeviceName = "TV Box Lobby",
            Location = "Vincom Grand Park"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var registered = await response.Content.ReadFromJsonAsync<RegisterDeviceResponseDto>();
        Assert.NotNull(registered);
        Assert.Equal("TV Box Lobby", registered!.DeviceName);
        Assert.Equal("Vincom Grand Park", registered.Location);
        Assert.Matches("^\\d{6}$", registered.ClaimCode);
        Assert.False(string.IsNullOrWhiteSpace(registered.DeviceCode));
        Assert.False(string.IsNullOrWhiteSpace(registered.DeviceSecret));

        var deviceRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/mobile/devices/{registered.DeviceCode}");
        deviceRequest.Headers.Add("X-Device-Secret", registered.DeviceSecret);
        var deviceResponse = await client.SendAsync(deviceRequest);

        Assert.Equal(HttpStatusCode.OK, deviceResponse.StatusCode);
        var device = await deviceResponse.Content.ReadFromJsonAsync<MobileDeviceResponse>();
        Assert.NotNull(device);
        Assert.Equal(registered.DeviceCode, device!.DeviceCode);
        Assert.Equal("TV Box Lobby", device.DeviceName);
        Assert.True(device.ClaimRequired);
        Assert.Equal(registered.ClaimCode, device.ClaimCode);
    }

    [Fact]
    public async Task MobileDeviceRegister_WhenRequestLimitExceeded_ReturnsTooManyRequests()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/mobile/devices/register", new RegisterDeviceRequestDto
        {
            DeviceName = "First TV",
            Location = "Lobby"
        });
        var second = await client.PostAsJsonAsync("/api/mobile/devices/register", new RegisterDeviceRequestDto
        {
            DeviceName = "Second TV",
            Location = "Lobby"
        });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.True(second.Headers.RetryAfter?.Delta?.TotalSeconds >= 1);
    }

    [Fact]
    public async Task AppUpdateUpload_UserRole_ReturnsForbidden()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.UseTestUser(role: "User", userId: 1);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("1.0.1"), "version");
        form.Add(new ByteArrayContent([0x50, 0x4B, 0x03, 0x04]), "file", "app.apk");

        var response = await client.PostAsync("/api/app/upload", form);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AppUpdateUpload_AdminWithoutAntiforgeryToken_ReturnsBadRequest()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.UseTestUser(role: "Admin", userId: 1);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("1.0.1"), "version");
        form.Add(new ByteArrayContent([0x50, 0x4B, 0x03, 0x04]), "file", "app.apk");

        var response = await client.PostAsync("/api/app/upload", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AppUpdateUpload_AdminWithValidApk_PublishesChecksum()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.UseTestUser(role: "Admin", userId: 1);

        var formPage = await client.GetAsync("/admin/app-update");
        var formHtml = await formPage.Content.ReadAsStringAsync();
        var tokenMatch = Regex.Match(
            formHtml,
            "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");

        Assert.Equal(HttpStatusCode.OK, formPage.StatusCode);
        Assert.True(tokenMatch.Success);

        var apk = CreateMinimalApk();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("1.0.1"), "version");
        form.Add(new StringContent(tokenMatch.Groups[1].Value), "__RequestVerificationToken");
        var file = new ByteArrayContent(apk);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/vnd.android.package-archive");
        form.Add(file, "file", "app.apk");

        var uploadResponse = await client.PostAsync("/api/app/upload", form);
        var versionResponse = await client.GetAsync("/api/app/version");
        var version = await versionResponse.Content.ReadFromJsonAsync<AppUpdateInfo>();

        Assert.Equal(HttpStatusCode.OK, uploadResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, versionResponse.StatusCode);
        Assert.NotNull(version);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(apk)).ToLowerInvariant(), version!.Sha256);
        Assert.Equal(apk.Length, version.FileSize);
    }

    [Theory]
    [InlineData("devices", "/portal/devices")]
    [InlineData(null, "/portal/schedules")]
    [InlineData("https://example.test/elsewhere", "/portal/schedules")]
    public async Task PortalCreateSchedule_PlayPlaylistNowOnSelectedDevices_RedirectsToTheRequestedPage(string? returnTo, string expectedLocation)
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        await factory.SeedUserAsync(1);
        int playlistId;
        int[] deviceIds;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var devices = new[]
            {
                new Device { DeviceCode = "VM-A", DeviceName = "VM-A", UserId = 1, IsActive = true, LastSeen = DateTime.UtcNow },
                new Device { DeviceCode = "VM-B", DeviceName = "VM-B", UserId = 1, IsActive = true, LastSeen = DateTime.UtcNow },
                new Device { DeviceCode = "VM-OFF", DeviceName = "VM-OFF", UserId = 1, IsActive = true, LastSeen = DateTime.UtcNow.AddDays(-2) },
                new Device { DeviceCode = "VM-SKIP", DeviceName = "VM-SKIP", UserId = 1, IsActive = true, LastSeen = DateTime.UtcNow }
            };
            db.Devices.AddRange(devices);
            var media = new Media { FileName = "promo.mp4", FileUrl = "/uploads/promo.mp4", FileSize = 1024, DurationSeconds = 10, UserId = 1 };
            db.Medias.Add(media);
            var playlist = new Playlist { Name = "Lunch loop", UserId = 1, IsActive = true };
            playlist.Items.Add(new PlaylistItem { Media = media, OrderIndex = 0 });
            db.Playlists.Add(playlist);
            await db.SaveChangesAsync();
            playlistId = playlist.Id;
            deviceIds = devices.Take(3).Select(d => d.Id).ToArray();
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.UseTestUser(role: "User", userId: 1);
        var page = await client.GetAsync("/portal/devices");
        var token = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(token.Success);

        var today = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token.Groups[1].Value),
            new("actionType", "immediate"),
            new("Name", "Play now: Lunch loop"),
            new("StartDate", today),
            new("EndDate", today),
            new("StartTime", "00:00"),
            new("EndTime", "23:59"),
            new("PlaylistId", playlistId.ToString())
        };
        fields.AddRange(deviceIds.Select(id => new KeyValuePair<string, string>("DeviceIds", id.ToString())));
        if (returnTo != null)
            fields.Add(new("returnTo", returnTo));

        var response = await client.PostAsync("/portal/schedules/create", new FormUrlEncodedContent(fields));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expectedLocation, response.Headers.Location?.OriginalString);
        await using var verify = factory.Services.CreateAsyncScope();
        var schedule = await verify.ServiceProvider.GetRequiredService<AppDbContext>().PlaybackSchedules
            .Include(s => s.Devices)
            .Include(s => s.Items)
            .SingleAsync();
        Assert.True(schedule.IsImmediate);
        Assert.Equal(deviceIds.OrderBy(id => id), schedule.Devices.Select(d => d.DeviceId).OrderBy(id => id));
        Assert.Single(schedule.Items);
    }

    [Fact]
    public async Task MobileDeviceInfo_WhenRequestLimitExceeded_ReturnsTooManyRequests()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedDeviceAsync("DEVICE-001", "correct-secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Secret", "correct-secret");

        var first = await client.GetAsync("/api/mobile/devices/DEVICE-001");
        var second = await client.GetAsync("/api/mobile/devices/DEVICE-001");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.True(second.Headers.RetryAfter?.Delta?.TotalSeconds >= 1);
    }

    [Fact]
    public async Task PortalPlaylist_WhenRequestLimitExceeded_ReturnsTooManyRequests()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedDeviceAsync("DEVICE-001", "correct-secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Secret", "correct-secret");

        var first = await client.GetAsync("/api/portal/playlist/DEVICE-001");
        var second = await client.GetAsync("/api/portal/playlist/DEVICE-001");

        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.True(second.Headers.RetryAfter?.Delta?.TotalSeconds >= 1);
    }

    [Fact]
    public async Task PortalUpload_IgnoresForgedUserIdFormField()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        await factory.SeedUserAsync(1);
        await factory.SeedUserAsync(999);
        var client = factory.CreateClient();
        client.UseTestUser(role: "User", userId: 1);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("999"), "userId");
        var file = new ByteArrayContent(CreateMinimalMp4Header());
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
        form.Add(file, "file", "clip.mp4");

        var response = await client.PostAsync("/api/portal/upload", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var media = await db.Medias.OrderByDescending(m => m.Id).FirstAsync();
        var auditLog = await db.AuditLogs.OrderByDescending(log => log.Id).FirstAsync();
        Assert.Equal(1, media.UserId);
        Assert.StartsWith("/uploads/", media.FileUrl);
        Assert.Equal(AuditActions.UploadVideo, auditLog.Action);
        Assert.Equal(AuditTargets.Media, auditLog.TargetType);
        Assert.Equal(media.Id, auditLog.TargetId);
        Assert.Equal(AuditActorTypes.User, auditLog.ActorType);
        Assert.Equal(1, auditLog.ActorId);
    }

    [Fact]
    public async Task AuthApiLoginUser_WhenCredentialsAreValid_WritesAuditLog()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedUserAsync(7, password: "Secret123!");
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login/user", new LoginRequest
        {
            Username = "user-7",
            Password = "Secret123!"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auditLog = await db.AuditLogs.OrderByDescending(log => log.Id).FirstAsync();
        Assert.Equal(AuditActions.Login, auditLog.Action);
        Assert.Equal(AuditTargets.User, auditLog.TargetType);
        Assert.Equal(7, auditLog.TargetId);
        Assert.Equal(AuditActorTypes.User, auditLog.ActorType);
        Assert.Equal(7, auditLog.ActorId);
    }

    [Fact]
    public async Task AuthApiLoginUser_WhenCredentialsAreInvalid_WritesFailedAuditLog()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        await factory.SeedUserAsync(8, password: "Secret123!");
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login/user", new LoginRequest
        {
            Username = "user-8",
            Password = "wrong-password"
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auditLog = await db.AuditLogs.OrderByDescending(log => log.Id).FirstAsync();
        Assert.Equal(AuditActions.LoginFailed, auditLog.Action);
        Assert.Equal(AuditTargets.Account, auditLog.TargetType);
        Assert.Equal(AuditActorTypes.Anonymous, auditLog.ActorType);
        Assert.Null(auditLog.ActorId);
    }

    [Fact]
    public async Task ApiUnhandledException_ReturnsStandardizedJsonError()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/__test/exceptions/throw");
        request.Headers.Add(CorrelationIdMiddleware.CorrelationIdHeader, "test-exception-api");

        var response = await client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(content);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.CorrelationIdHeader, out var values));
        Assert.Equal("test-exception-api", Assert.Single(values));
        Assert.False(document.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Something went wrong. Please try again.", document.RootElement.GetProperty("message").GetString());
        Assert.Equal("test-exception-api", document.RootElement.GetProperty("correlationId").GetString());
        Assert.DoesNotContain("API test boom", content);
        Assert.DoesNotContain("InvalidOperationException", content);
    }

    [Fact]
    public async Task PageUnhandledException_ReturnsSafeHtmlErrorPage()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var request = new HttpRequestMessage(HttpMethod.Get, "/__test/exceptions/page");
        request.Headers.Add(CorrelationIdMiddleware.CorrelationIdHeader, "test-exception-page");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        var response = await client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.CorrelationIdHeader, out var values));
        Assert.Equal("test-exception-page", Assert.Single(values));
        Assert.Contains("Something went wrong", content);
        Assert.Contains("test-exception-page", content);
        Assert.DoesNotContain("Page test boom", content);
        Assert.DoesNotContain("InvalidOperationException", content);
    }

    [Fact]
    public async Task PortalUpload_WhenFfprobeEnabled_StoresVideoDuration()
    {
        var ffprobePath = CreateFakeFfprobe();
        try
        {
            await using var factory = new VendingAdWebApplicationFactory(
                useTestAuth: true,
                ffprobeEnabled: true,
                requireFfprobe: true,
                ffprobePath: ffprobePath);
            await factory.SeedUserAsync(1);
            var client = factory.CreateClient();
            client.UseTestUser(role: "User", userId: 1);

            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(CreateMinimalMp4Header());
            file.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
            form.Add(file, "file", "clip.mp4");

            var response = await client.PostAsync("/api/portal/upload", form);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var media = await db.Medias.OrderByDescending(m => m.Id).FirstAsync();
            Assert.Equal(13, media.DurationSeconds);
        }
        finally
        {
            if (File.Exists(ffprobePath))
                File.Delete(ffprobePath);
        }
    }

    [Fact]
    public async Task PortalUpload_WithValidThumbnail_StoresThumbnailUrl()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        await factory.SeedUserAsync(1);
        var client = factory.CreateClient();
        client.UseTestUser(role: "User", userId: 1);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(CreateMinimalMp4Header());
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
        form.Add(file, "file", "clip.mp4");

        var thumbnail = new ByteArrayContent(CreateMinimalJpeg());
        thumbnail.Headers.ContentType = MediaTypeHeaderValue.Parse("image/jpeg");
        form.Add(thumbnail, "thumbnail", "clip.thumb.jpg");

        var response = await client.PostAsync("/api/portal/upload", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var media = await db.Medias.OrderByDescending(m => m.Id).FirstAsync();
        Assert.StartsWith("/uploads/", media.ThumbnailUrl);
        Assert.True(File.Exists(GetStoredFilePath(factory.UploadsPath, media.ThumbnailUrl!)));
    }

    [Fact]
    public async Task PortalUpload_WithInvalidThumbnail_IgnoresThumbnailAndStoresVideo()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        await factory.SeedUserAsync(1);
        var client = factory.CreateClient();
        client.UseTestUser(role: "User", userId: 1);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(CreateMinimalMp4Header());
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
        form.Add(file, "file", "clip.mp4");

        var thumbnail = new ByteArrayContent(new byte[] { 0x00, 0x01, 0x02 });
        thumbnail.Headers.ContentType = MediaTypeHeaderValue.Parse("image/jpeg");
        form.Add(thumbnail, "thumbnail", "clip.thumb.jpg");

        var response = await client.PostAsync("/api/portal/upload", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var media = await db.Medias.OrderByDescending(m => m.Id).FirstAsync();
        Assert.StartsWith("/uploads/", media.FileUrl);
        Assert.Null(media.ThumbnailUrl);
    }

    [Fact]
    public async Task MediaUploadDeleteVideos_RemovesStoredFileFromStorage()
    {
        await using var factory = new VendingAdWebApplicationFactory(useTestAuth: true);
        await factory.SeedUserAsync(1);
        var client = factory.CreateClient();
        client.UseTestUser(role: "User", userId: 1);

        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent(CreateMinimalMp4Header());
            file.Headers.ContentType = MediaTypeHeaderValue.Parse("video/mp4");
            form.Add(file, "file", "cleanup.mp4");

            var thumbnail = new ByteArrayContent(CreateMinimalJpeg());
            thumbnail.Headers.ContentType = MediaTypeHeaderValue.Parse("image/jpeg");
            form.Add(thumbnail, "thumbnail", "cleanup.thumb.jpg");

            var response = await client.PostAsync("/api/portal/upload", form);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        int mediaId;
        string fileUrl;
        string thumbnailUrl;
        await using (var uploadScope = factory.Services.CreateAsyncScope())
        {
            var db = uploadScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var media = await db.Medias.AsNoTracking().OrderByDescending(m => m.Id).FirstAsync();
            mediaId = media.Id;
            fileUrl = media.FileUrl;
            thumbnailUrl = media.ThumbnailUrl!;
        }

        var storedFilePath = GetStoredFilePath(factory.UploadsPath, fileUrl);
        var storedThumbnailPath = GetStoredFilePath(factory.UploadsPath, thumbnailUrl);
        Assert.True(File.Exists(storedFilePath));
        Assert.True(File.Exists(storedThumbnailPath));

        await using (var deleteScope = factory.Services.CreateAsyncScope())
        {
            var uploadService = deleteScope.ServiceProvider.GetRequiredService<IMediaUploadService>();
            var result = await uploadService.DeleteVideosAsync(new[] { mediaId }, 1);

            Assert.True(result.Success);
        }

        Assert.False(File.Exists(storedFilePath));
        Assert.False(File.Exists(storedThumbnailPath));

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await verifyDb.Medias.AnyAsync(m => m.Id == mediaId));
    }

    private static byte[] CreateMinimalMp4Header()
    {
        return new byte[]
        {
            0x00, 0x00, 0x00, 0x18,
            (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'i', (byte)'s', (byte)'o', (byte)'m',
            0x00, 0x00, 0x02, 0x00
        };
    }

    private static byte[] CreateMinimalJpeg()
    {
        return new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xE0,
            0x00, 0x10,
            (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00,
            0x01, 0x01, 0x00,
            0x00, 0x01,
            0x00, 0x01,
            0x00, 0x00,
            0xFF, 0xD9
        };
    }

    private static byte[] CreateMinimalApk()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("AndroidManifest.xml");
            archive.CreateEntry("classes.dex");
        }

        return output.ToArray();
    }

    private static string GetStoredFilePath(string uploadsPath, string fileUrl)
    {
        var path = Uri.TryCreate(fileUrl, UriKind.Absolute, out var absoluteUri)
            ? absoluteUri.AbsolutePath
            : fileUrl;

        return Path.Combine(uploadsPath, Path.GetFileName(path));
    }

    private sealed class VendingAdWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly string _databaseName = $"vendingad-tests-{Guid.NewGuid():N}";
        private readonly bool _useTestAuth;
        private readonly string _uploadsPath = Path.Combine(Path.GetTempPath(), $"vendingad-uploads-{Guid.NewGuid():N}");

        private readonly bool _ffprobeEnabled;
        private readonly bool _requireFfprobe;
        private readonly string? _ffprobePath;

        public string UploadsPath => _uploadsPath;

        public VendingAdWebApplicationFactory(
            bool useTestAuth,
            bool ffprobeEnabled = false,
            bool requireFfprobe = false,
            string? ffprobePath = null)
        {
            _useTestAuth = useTestAuth;
            _ffprobeEnabled = ffprobeEnabled;
            _requireFfprobe = requireFfprobe;
            _ffprobePath = ffprobePath;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\mssqllocaldb;Database=unused-for-tests;Trusted_Connection=True;TrustServerCertificate=True",
                    ["AllowedHosts"] = "*",
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Redis:Enabled"] = "false",
                    ["RabbitMQ:Enabled"] = "false",
                    ["UploadsPath"] = _uploadsPath,
                    ["MobileRateLimiting:WindowSeconds"] = "60",
                    ["MobileRateLimiting:RegistrationPermitLimit"] = "1",
                    ["MobileRateLimiting:DeviceInfoPermitLimit"] = "1",
                    ["MobileRateLimiting:HeartbeatPermitLimit"] = "1",
                    ["MobileRateLimiting:PlaybackStatePermitLimit"] = "1",
                    ["MobileRateLimiting:PlaylistPermitLimit"] = "1",
                    ["VideoValidation:FfprobeEnabled"] = _ffprobeEnabled.ToString(),
                    ["VideoValidation:RequireFfprobe"] = _requireFfprobe.ToString(),
                    ["VideoValidation:FfprobePath"] = _ffprobePath ?? "ffprobe",
                    ["VideoValidation:ProbeTimeoutSeconds"] = "5",
                    ["VideoValidation:AllowedVideoCodecs:0"] = "h264",
                    ["Logging:LogLevel:Default"] = "Warning",
                    ["Logging:LogLevel:Microsoft.Hosting.Lifetime"] = "Warning",
                    ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Warning"
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_databaseName);
                });
                services.AddControllersWithViews()
                    .AddApplicationPart(typeof(TestExceptionApiController).Assembly);

                if (_useTestAuth)
                {
                    services.AddAuthentication(TestAuthenticationHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                            TestAuthenticationHandler.SchemeName,
                            _ => { });
                }
            });
        }

        public async Task SeedUserAsync(int userId, string? password = null)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Users.AnyAsync(u => u.Id == userId))
                return;

            var passwordHash = password == null
                ? "unused"
                : new PasswordHashingService().HashPassword(password);

            db.Users.Add(new User
            {
                Id = userId,
                Username = $"user-{userId}",
                Email = $"user-{userId}@example.test",
                FullName = $"User {userId}",
                PasswordHash = passwordHash,
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        public async Task SeedDeviceAsync(string deviceCode, string secret)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var credentialService = new DeviceCredentialService(
                new Repository<Device>(db),
                new PasswordHashingService(),
                NullAuditService.Instance);
            var device = await db.Devices.FirstOrDefaultAsync(d => d.DeviceCode == deviceCode);
            if (device == null)
            {
                device = new Device
                {
                    DeviceCode = deviceCode,
                    DeviceName = deviceCode,
                    IsActive = true
                };
                db.Devices.Add(device);
            }

            credentialService.AssignSecret(device, secret, DateTime.UtcNow);

            await db.SaveChangesAsync();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();

            if (Directory.Exists(_uploadsPath))
                Directory.Delete(_uploadsPath, recursive: true);
        }
    }

    private sealed class TestAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "Test";

        public TestAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Role", out var roleValues))
                return Task.FromResult(AuthenticateResult.NoResult());

            var role = roleValues.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(role))
                return Task.FromResult(AuthenticateResult.NoResult());

            var id = Request.Headers.TryGetValue("X-Test-User-Id", out var idValues)
                ? idValues.FirstOrDefault() ?? "1"
                : "1";

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, id),
                new(ClaimTypes.Name, $"test-{role.ToLowerInvariant()}-{id}"),
                new(ClaimTypes.Email, $"test-{role.ToLowerInvariant()}-{id}@example.test"),
                new(ClaimTypes.Role, role)
            };

            if (role.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                claims.Add(new Claim("AdminId", id));

            if (role.Equals("User", StringComparison.OrdinalIgnoreCase))
                claims.Add(new Claim("UserId", id));

            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static string CreateFakeFfprobe()
    {
        if (OperatingSystem.IsWindows())
        {
            var cmdPath = Path.Combine(Path.GetTempPath(), $"fake-ffprobe-{Guid.NewGuid():N}.cmd");
            File.WriteAllText(cmdPath, """
                @echo off
                powershell -NoProfile -Command "Write-Output '{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"h264\",\"duration\":\"12.4\"}],\"format\":{\"duration\":\"12.4\"}}'"
                """.Replace("\n", "\r\n"));
            return cmdPath;
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), $"fake-ffprobe-{Guid.NewGuid():N}.sh");
        File.WriteAllText(scriptPath, """
            #!/usr/bin/env sh
            cat <<'JSON'
            {"streams":[{"codec_type":"video","codec_name":"h264","duration":"12.4"}],"format":{"duration":"12.4"}}
            JSON
            """);

        File.SetUnixFileMode(scriptPath,
            UnixFileMode.UserRead |
            UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);

        return scriptPath;
    }
}

[ApiController]
[Route("api/__test/exceptions")]
public sealed class TestExceptionApiController : ControllerBase
{
    [HttpGet("throw")]
    public IActionResult Throw()
    {
        throw new InvalidOperationException("API test boom");
    }
}

[Route("__test/exceptions")]
public sealed class TestExceptionPageController : Controller
{
    [HttpGet("page")]
    public IActionResult Throw()
    {
        throw new InvalidOperationException("Page test boom");
    }
}

internal static class TestHttpClientExtensions
{
    public static void UseTestUser(this HttpClient client, string role, int userId)
    {
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Remove("X-Test-User-Id");
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
    }
}
