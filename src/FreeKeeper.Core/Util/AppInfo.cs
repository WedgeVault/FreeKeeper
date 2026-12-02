namespace FreeKeeper.Core.Util;

/// <summary>Name, publisher and links, in one place.</summary>
public static class AppInfo
{
    public const string Name = "FreeKeeper";
    public const string Publisher = "WedgeVault";
    public const string Website = "https://wedgevault.com";
    public const string SourceUrl = "https://github.com/WedgeVault/FreeKeeper";

    /// <summary>"1.0.0" — from the version in Directory.Build.props.</summary>
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    /// <summary>Sent as the User-Agent when FreeKeeper downloads rule lists.</summary>
    public static string UserAgent => $"{Name}/{Version}";
}
