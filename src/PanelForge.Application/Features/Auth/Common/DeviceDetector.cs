namespace PanelForge.Application.Features.Auth.Common;

/// <summary>Thông tin thiết bị suy từ User-Agent: chỉ để hiển thị, client tự khai nên không dùng để xác thực. Null = không nhận ra.</summary>
public sealed record DeviceInfo(string? DeviceType, string? Browser, string? OperatingSystem);

/// <summary>
/// Tiện ích nhận diện tên thiết bị và trình duyệt từ chuỗi User-Agent.
/// </summary>
public static class DeviceDetector
{
    /// <summary>DeviceType: Desktop | Mobile | Tablet.</summary>
    public static DeviceInfo Parse(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return new DeviceInfo(null, null, null);

        // "Chrome (Windows)" / "PanelForge App (iOS)"
        var name = DetectDevice(userAgent);
        var open = name.LastIndexOf('(');
        var browser = name[..open].Trim();
        var os = name[(open + 1)..].TrimEnd(')');
        var ua = userAgent.ToLowerInvariant();

        var type = os switch
        {
            "iPad" => "Tablet",
            "iPhone" or "iOS" => "Mobile",
            "Android" => browser == AppName || ua.Contains("mobile") ? "Mobile" : "Tablet",
            "Windows" or "macOS" or "Linux" => "Desktop",
            _ => null
        };
        return new DeviceInfo(type, browser == UnknownBrowser ? null : browser, os == Unknown ? null : os);
    }

    private const string AppName = "PanelForge App";
    private const string UnknownBrowser = "Web Browser";
    private const string Unknown = "Không xác định";

    public static string DetectDevice(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "Thiết bị không xác định";

        var ua = userAgent.Trim().ToLowerInvariant();

        // App PanelForge gửi "PanelForge-Mobile/1.0 (<Android|iOS|Windows|macOS|Linux>; Flutter)".
        if (ua.StartsWith("panelforge-mobile", StringComparison.Ordinal))
            return $"{AppName} ({DetectAppPlatform(ua)})";

        string os = Unknown;
        if (ua.Contains("windows")) os = "Windows";
        else if (ua.Contains("iphone")) os = "iPhone";
        else if (ua.Contains("ipad")) os = "iPad";
        else if (ua.Contains("android")) os = "Android";
        else if (ua.Contains("macintosh") || ua.Contains("mac os")) os = "macOS";
        else if (ua.Contains("linux")) os = "Linux";

        string browser = UnknownBrowser;
        if (ua.Contains("edg/")) browser = "Edge";
        else if (ua.Contains("chrome/") && !ua.Contains("edg/")) browser = "Chrome";
        else if (ua.Contains("firefox/")) browser = "Firefox";
        else if (ua.Contains("safari/") && !ua.Contains("chrome/")) browser = "Safari";
        else if (ua.Contains("opera/") || ua.Contains("opr/")) browser = "Opera";

        return $"{browser} ({os})";
    }

    private static string DetectAppPlatform(string ua)
    {
        var open = ua.IndexOf('(');
        var platform = open >= 0 ? ua[(open + 1)..].Split(';', ')')[0].Trim() : string.Empty;
        return platform switch
        {
            "android" => "Android",
            "ios" => "iOS",
            "windows" => "Windows",
            "macos" => "macOS",
            "linux" => "Linux",
            _ => Unknown
        };
    }
}
