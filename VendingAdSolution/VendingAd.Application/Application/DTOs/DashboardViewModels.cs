namespace VendingAdSystem.Application.DTOs;

public class DashboardViewModel
{
    public string BreadcrumbSection { get; set; } = "Dashboard";
    public string BreadcrumbPage { get; set; } = "Overview";
    public string Title { get; set; } = "Overview";
    public string Subtitle { get; set; } = "Devices, schedules and playback across your fleet";
    public string DateFilterLabel { get; set; } = string.Empty;
    public List<KpiViewModel> Kpis { get; set; } = new();
    public PlaylistViewModel? NowPlaying { get; set; }
    public PlaylistViewModel? Upcoming { get; set; }
    public List<DeviceViewModel> Devices { get; set; } = new();
}

public class KpiViewModel
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = "0";
    public string Description { get; set; } = string.Empty;
    public string Icon { get; set; } = "bi-circle";
    public string Tone { get; set; } = "primary";
}

public class PlaylistViewModel
{
    public string SectionTitle { get; set; } = string.Empty;
    public string SectionSubtitle { get; set; } = string.Empty;
    public string DotTone { get; set; } = "success";
    public string Name { get; set; } = string.Empty;
    public string DateText { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
    public string DeviceCode { get; set; } = string.Empty;
    public int VideoCount { get; set; }
    public string CtaText { get; set; } = "View all";
    public string CtaUrl { get; set; } = "/portal/schedules";
    public string? ThumbnailUrl { get; set; }
    public bool IsEmpty { get; set; }
    public string EmptyMessage { get; set; } = string.Empty;
}

public class DeviceViewModel
{
    public int Id { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
    public string CurrentPlaylist { get; set; } = string.Empty;
    public string UpcomingPlaylist { get; set; } = string.Empty;
    public int ContentCount { get; set; }
    public string LastActiveText { get; set; } = string.Empty;
}
