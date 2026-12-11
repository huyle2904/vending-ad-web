using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using VendingAdSystem.Application.DTOs;
using VendingAdSystem.Domain.Entities;
using VendingAdSystem.Infrastructure.Repositories.Interfaces;

namespace VendingAdSystem.Application.Services;

public interface IMediaUploadService
{
    Task<UploadVideoResult> UploadAsync(UploadVideoRequest request, string scheme, HostString host);
    Task<UploadVideoResult> UploadToPlaylistAsync(int playlistId, int userId, IFormFile? file, string scheme, HostString host);
    Task<bool> DeleteVideoAsync(int videoId, int userId);
    Task<PlaylistActionResult> DeleteVideosAsync(IEnumerable<int> videoIds, int userId);
}

public class MediaUploadService : IMediaUploadService
{
    private const long MaxUploadBytes = 50 * 1024 * 1024;
    private const long MaxThumbnailBytes = 512 * 1024;
    private static readonly Dictionary<string, string[]> AllowedVideoContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = new[] { "video/mp4", "application/mp4" },
        [".mov"] = new[] { "video/quicktime" },
        [".webm"] = new[] { "video/webm" }
    };

    private readonly IConfiguration _configuration;
    private readonly IFileStorageService _fileStorageService;
    private readonly IMediaService _mediaService;
    private readonly ITimeService _timeService;
    private readonly IPlaylistManagementService _playlistManagementService;
    private readonly IRepository<PlaylistItem> _playlistItems;
    private readonly IRepository<PlaybackScheduleItem> _scheduleItems;
    private readonly IAuditService _auditService;
    private readonly ILogger<MediaUploadService> _logger;

    public MediaUploadService(IConfiguration configuration, IFileStorageService fileStorageService, IMediaService mediaService, ITimeService timeService, IPlaylistManagementService playlistManagementService, IRepository<PlaylistItem> playlistItems, IRepository<PlaybackScheduleItem> scheduleItems, IAuditService auditService, ILogger<MediaUploadService> logger)
    {
        _configuration = configuration;
        _fileStorageService = fileStorageService;
        _mediaService = mediaService;
        _timeService = timeService;
        _playlistManagementService = playlistManagementService;
        _playlistItems = playlistItems;
        _scheduleItems = scheduleItems;
        _auditService = auditService;
        _logger = logger;
    }

    public async Task<UploadVideoResult> UploadAsync(UploadVideoRequest request, string scheme, HostString host)
    {
        var validation = await ValidateVideoFileAsync(request.File);
        if (!validation.Success)
            return new UploadVideoResult { Success = false, Message = validation.Message };

        var storedMedia = await CreateStoredMediaAsync(request.File!, request.UserId, validation.Extension, request.Thumbnail);
        if (!storedMedia.Success)
            return new UploadVideoResult { Success = false, Message = storedMedia.Message };

        var media = storedMedia.Media!;
        try
        {
            await _mediaService.AddAsync(media);
            await _mediaService.SaveChangesAsync();
            await _auditService.LogAsync(new AuditLogEntry
            {
                Action = AuditActions.UploadVideo,
                TargetType = AuditTargets.Media,
                TargetId = media.Id,
                Details = new
                {
                    media.FileName,
                    media.UserId,
                    media.FileSize,
                    media.DurationSeconds
                }
            });

            return new UploadVideoResult
            {
                Success = true,
                Message = "Video uploaded.",
                FileName = media.FileName,
                FileUrl = media.FileUrl,
                ThumbnailUrl = media.ThumbnailUrl
            };
        }
        catch
        {
            await CleanupStoredMediaAsync(media);
            throw;
        }
    }

    public async Task<bool> DeleteVideoAsync(int videoId, int userId)
    {
        var result = await DeleteVideosAsync(new[] { videoId }, userId);
        return result.Success;
    }

    public async Task<PlaylistActionResult> DeleteVideosAsync(IEnumerable<int> videoIds, int userId)
    {
        var ids = videoIds.Distinct().ToList();
        if (!ids.Any())
            return new PlaylistActionResult { Success = false, Message = "No video selected." };

        var usedInSchedules = await _scheduleItems.Query()
            .Include(i => i.Media)
            .Where(i => ids.Contains(i.MediaId))
            .Select(i => i.Media.FileName)
            .Distinct()
            .ToListAsync();

        if (usedInSchedules.Any())
            return new PlaylistActionResult { Success = false, Message = $"Remove the video from these schedules first: {string.Join(", ", usedInSchedules)}." };

        var usedInPlaylists = await _playlistItems.Query()
            .Include(i => i.Media)
            .Include(i => i.Playlist)
            .Where(i => ids.Contains(i.MediaId))
            .Select(i => $"{i.Media.FileName} ({i.Playlist.Name})")
            .Distinct()
            .ToListAsync();

        if (usedInPlaylists.Any())
            return new PlaylistActionResult { Success = false, Message = $"Remove the video from these playlists first: {string.Join(", ", usedInPlaylists)}." };

        var videos = await _mediaService.GetUserMediaByIdsAsync(ids, userId);

        if (videos.Count != ids.Count)
            return new PlaylistActionResult { Success = false, Message = "That video no longer exists." };

        foreach (var video in videos)
        {
            await _fileStorageService.DeleteAsync(video.FileUrl);
            if (!string.IsNullOrWhiteSpace(video.ThumbnailUrl))
                await _fileStorageService.DeleteAsync(video.ThumbnailUrl);
            _mediaService.Remove(video);
        }

        await _mediaService.SaveChangesAsync();
        await _auditService.LogAsync(new AuditLogEntry
        {
            Action = AuditActions.DeleteVideo,
            TargetType = videos.Count == 1 ? AuditTargets.Media : AuditTargets.MediaBatch,
            TargetId = videos.Count == 1 ? videos[0].Id : null,
            Details = new
            {
                UserId = userId,
                DeletedVideos = videos.Select(video => new
                {
                    video.Id,
                    video.FileName
                }).ToList()
            }
        });
        return new PlaylistActionResult { Success = true, Message = ids.Count == 1 ? "Video deleted." : $"{ids.Count} videos deleted." };
    }

    public async Task<UploadVideoResult> UploadToPlaylistAsync(int playlistId, int userId, IFormFile? file, string scheme, HostString host)
    {
        var validation = await ValidateVideoFileAsync(file);
        if (!validation.Success)
            return new UploadVideoResult { Success = false, Message = validation.Message };

        var uploadFile = file!;
        var playlist = await _playlistManagementService.GetPlaylistForUserAsync(playlistId, userId);
        if (playlist == null)
            return new UploadVideoResult { Success = false, Message = "That playlist no longer exists." };

        var storedMedia = await CreateStoredMediaAsync(uploadFile, userId, validation.Extension);
        if (!storedMedia.Success)
            return new UploadVideoResult { Success = false, Message = storedMedia.Message };

        var media = storedMedia.Media!;
        try
        {
            await _mediaService.AddAsync(media);
            await _mediaService.SaveChangesAsync();

            await _playlistManagementService.AddMediaToPlaylistAsync(playlist.Id, media.Id, userId);
            await _auditService.LogAsync(new AuditLogEntry
            {
                Action = AuditActions.UploadVideo,
                TargetType = AuditTargets.Media,
                TargetId = media.Id,
                Details = new
                {
                    media.FileName,
                    media.UserId,
                    media.FileSize,
                    media.DurationSeconds,
                    PlaylistId = playlist.Id,
                    PlaylistName = playlist.Name
                }
            });

            return new UploadVideoResult
            {
                Success = true,
                Message = "Added to the playlist.",
                FileName = media.FileName,
                FileUrl = media.FileUrl,
                ThumbnailUrl = media.ThumbnailUrl,
                PlaylistId = playlist.Id,
                PlaylistName = playlist.Name,
                DeviceCount = 0
            };
        }
        catch
        {
            await CleanupStoredMediaAsync(media);
            throw;
        }
    }

    private async Task<StoredMediaResult> CreateStoredMediaAsync(IFormFile uploadFile, int userId, string extension, IFormFile? thumbnail = null)
    {
        var uniqueToken = $"{Guid.NewGuid():N}";
        var uniqueName = $"{uniqueToken}{extension}";
        var thumbnailName = $"{uniqueToken}.thumb.jpg";
        var tempFilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");

        try
        {
            await using (var stream = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await uploadFile.CopyToAsync(stream);
            }

            var probeResult = await ValidateWithFfprobeAsync(tempFilePath);
            if (!probeResult.Success)
                return StoredMediaResult.Invalid(probeResult.Message);

            var storedFile = await _fileStorageService.SaveAsync(tempFilePath, uniqueName);
            var thumbnailUrl = await TrySaveThumbnailAsync(thumbnail, thumbnailName);

            return StoredMediaResult.Valid(new Media
            {
                FileName = Path.GetFileName(uploadFile.FileName),
                FileUrl = storedFile.FileUrl,
                FileSize = uploadFile.Length,
                ThumbnailUrl = thumbnailUrl,
                DurationSeconds = probeResult.DurationSeconds,
                UserId = userId,
                UploadedAt = _timeService.UtcNow
            });
        }
        finally
        {
            TryDeleteTempFile(tempFilePath);
        }
    }

    private async Task<string?> TrySaveThumbnailAsync(IFormFile? thumbnail, string thumbnailName)
    {
        if (thumbnail == null || thumbnail.Length == 0)
            return null;

        try
        {
            var validation = await ValidateThumbnailFileAsync(thumbnail);
            if (!validation.Success)
            {
                _logger.LogWarning("Ignored uploaded video thumbnail because it failed validation: {Message}", validation.Message);
                return null;
            }

            var tempThumbnailPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.jpg");
            try
            {
                await using (var stream = new FileStream(tempThumbnailPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await thumbnail.CopyToAsync(stream);
                }

                var storedThumbnail = await _fileStorageService.SaveAsync(tempThumbnailPath, thumbnailName);
                return storedThumbnail.FileUrl;
            }
            finally
            {
                TryDeleteTempFile(tempThumbnailPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to store uploaded video thumbnail. Video upload will continue without a thumbnail.");
            return null;
        }
    }

    private static async Task<VideoFileValidationResult> ValidateVideoFileAsync(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return VideoFileValidationResult.Invalid("No file provided");

        if (file.Length > MaxUploadBytes)
            return VideoFileValidationResult.Invalid("File size must be less than 50MB");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedVideoContentTypes.ContainsKey(extension))
            return VideoFileValidationResult.Invalid("Only .mp4, .mov, and .webm video files are allowed");

        if (!IsAllowedContentType(extension, file.ContentType))
            return VideoFileValidationResult.Invalid("Video content type is not allowed");

        if (!await HasAllowedVideoSignatureAsync(file, extension))
            return VideoFileValidationResult.Invalid("File content does not match an allowed video format");

        return VideoFileValidationResult.Valid(extension);
    }

    private static bool IsAllowedContentType(string extension, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType) ||
            contentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return AllowedVideoContentTypes[extension].Contains(contentType.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<ThumbnailFileValidationResult> ValidateThumbnailFileAsync(IFormFile thumbnail)
    {
        if (thumbnail.Length > MaxThumbnailBytes)
            return ThumbnailFileValidationResult.Invalid("Thumbnail file size must be 512KB or smaller");

        if (!IsAllowedThumbnailContentType(thumbnail.ContentType))
            return ThumbnailFileValidationResult.Invalid("Thumbnail content type must be image/jpeg");

        if (!await HasJpegSignatureAsync(thumbnail))
            return ThumbnailFileValidationResult.Invalid("Thumbnail content does not match JPEG format");

        return ThumbnailFileValidationResult.Valid();
    }

    private static bool IsAllowedThumbnailContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType) ||
            contentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
            contentType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> HasJpegSignatureAsync(IFormFile thumbnail)
    {
        await using var stream = thumbnail.OpenReadStream();
        var header = new byte[2];
        var bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length));

        return bytesRead >= 2 && header[0] == 0xFF && header[1] == 0xD8;
    }

    private static async Task<bool> HasAllowedVideoSignatureAsync(IFormFile file, string extension)
    {
        await using var stream = file.OpenReadStream();
        var header = new byte[16];
        var bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length));

        return extension switch
        {
            ".mp4" or ".mov" => bytesRead >= 8
                && header[4] == (byte)'f'
                && header[5] == (byte)'t'
                && header[6] == (byte)'y'
                && header[7] == (byte)'p',
            ".webm" => bytesRead >= 4
                && header[0] == 0x1A
                && header[1] == 0x45
                && header[2] == 0xDF
                && header[3] == 0xA3,
            _ => false
        };
    }

    private async Task<VideoProbeResult> ValidateWithFfprobeAsync(string filePath)
    {
        if (!_configuration.GetValue("VideoValidation:FfprobeEnabled", true))
            return VideoProbeResult.Valid(null);

        var ffprobePath = _configuration["VideoValidation:FfprobePath"];
        if (string.IsNullOrWhiteSpace(ffprobePath))
            ffprobePath = "ffprobe";

        var requireFfprobe = _configuration.GetValue("VideoValidation:RequireFfprobe", false);
        var timeoutSeconds = Math.Max(1, _configuration.GetValue("VideoValidation:ProbeTimeoutSeconds", 10));

        try
        {
            using var process = new Process
            {
                StartInfo = CreateFfprobeStartInfo(ffprobePath, filePath)
            };

            if (!process.Start())
                return requireFfprobe
                    ? VideoProbeResult.Invalid("The video couldn't be checked (ffprobe failed to run).")
                    : VideoProbeResult.Valid(null);

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillProcess(process);
                return VideoProbeResult.Invalid("Checking the video took too long. Try a smaller file.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode != 0)
            {
                _logger.LogWarning("ffprobe rejected uploaded video. ExitCode={ExitCode}, Error={Error}", process.ExitCode, stderr);
                return VideoProbeResult.Invalid("This file isn't a playable video.");
            }

            return ParseFfprobeOutput(stdout);
        }
        catch (Win32Exception ex)
        {
            _logger.LogWarning(ex, "ffprobe executable was not found or could not be started.");
            return requireFfprobe
                ? VideoProbeResult.Invalid("Video checks are unavailable on the server (ffprobe is missing).")
                : VideoProbeResult.Valid(null);
        }
    }

    private static ProcessStartInfo CreateFfprobeStartInfo(string ffprobePath, string filePath)
    {
        var runViaCmd = OperatingSystem.IsWindows()
            && (ffprobePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || ffprobePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));

        var startInfo = new ProcessStartInfo
        {
            FileName = runViaCmd
                ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe"
                : ffprobePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (runViaCmd)
        {
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(ffprobePath);
        }

        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-show_entries");
        startInfo.ArgumentList.Add("stream=codec_type,codec_name,duration:format=duration");
        startInfo.ArgumentList.Add("-of");
        startInfo.ArgumentList.Add("json");
        startInfo.ArgumentList.Add(filePath);

        return startInfo;
    }

    private VideoProbeResult ParseFfprobeOutput(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            JsonElement? videoStream = null;

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (GetString(stream, "codec_type").Equals("video", StringComparison.OrdinalIgnoreCase))
                    {
                        videoStream = stream;
                        break;
                    }
                }
            }

            if (videoStream == null)
                return VideoProbeResult.Invalid("This file has no video track.");

            var codecName = GetString(videoStream.Value, "codec_name");
            if (!IsAllowedVideoCodec(codecName))
                return VideoProbeResult.Invalid($"The {codecName} codec isn't supported. Export as H.264 MP4.");

            var duration = TryGetDuration(videoStream.Value);
            if (duration == null && root.TryGetProperty("format", out var format))
                duration = TryGetDuration(format);

            if (duration == null || duration.Value <= TimeSpan.Zero)
                return VideoProbeResult.Invalid("The video's length couldn't be read.");

            return VideoProbeResult.Valid((int)Math.Ceiling(duration.Value.TotalSeconds));
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "ffprobe returned invalid JSON.");
            return VideoProbeResult.Invalid("The video's details couldn't be read.");
        }
    }

    private bool IsAllowedVideoCodec(string codecName)
    {
        if (string.IsNullOrWhiteSpace(codecName))
            return false;

        var configuredCodecs = _configuration.GetSection("VideoValidation:AllowedVideoCodecs")
            .GetChildren()
            .Select(child => child.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .ToList();

        var allowedCodecs = configuredCodecs.Any()
            ? configuredCodecs
            : new List<string> { "h264", "hevc", "vp8", "vp9", "av1" };

        return allowedCodecs.Contains(codecName.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private static TimeSpan? TryGetDuration(JsonElement element)
    {
        var value = GetString(element, "duration");
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            return null;

        return TimeSpan.FromSeconds(seconds);
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort cleanup after probe timeout.
        }
    }

    private static void TryDeleteTempFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch
        {
            // Best-effort cleanup for staged upload files.
        }
    }

    private async Task CleanupStoredMediaAsync(Media media)
    {
        try
        {
            await _fileStorageService.DeleteAsync(media.FileUrl);
            if (!string.IsNullOrWhiteSpace(media.ThumbnailUrl))
                await _fileStorageService.DeleteAsync(media.ThumbnailUrl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clean up stored file '{FileUrl}' after upload failure.", media.FileUrl);
        }

        if (media.Id <= 0)
            return;

        try
        {
            _mediaService.Remove(media);
            await _mediaService.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to roll back media record {MediaId} after upload failure.", media.Id);
        }
    }

    private sealed record VideoFileValidationResult(bool Success, string Message, string Extension)
    {
        public static VideoFileValidationResult Valid(string extension) => new(true, string.Empty, extension);
        public static VideoFileValidationResult Invalid(string message) => new(false, message, string.Empty);
    }

    private sealed record ThumbnailFileValidationResult(bool Success, string Message)
    {
        public static ThumbnailFileValidationResult Valid() => new(true, string.Empty);
        public static ThumbnailFileValidationResult Invalid(string message) => new(false, message);
    }

    private sealed record StoredMediaResult(bool Success, string Message, Media? Media)
    {
        public static StoredMediaResult Valid(Media media) => new(true, string.Empty, media);
        public static StoredMediaResult Invalid(string message) => new(false, message, null);
    }

    private sealed record VideoProbeResult(bool Success, string Message, int? DurationSeconds)
    {
        public static VideoProbeResult Valid(int? durationSeconds) => new(true, string.Empty, durationSeconds);
        public static VideoProbeResult Invalid(string message) => new(false, message, null);
    }
}
