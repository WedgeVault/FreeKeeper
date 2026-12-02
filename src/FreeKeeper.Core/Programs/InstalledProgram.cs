using FreeKeeper.Core.History;
using Microsoft.Win32;

namespace FreeKeeper.Core.Programs;

public sealed class InstalledProgram
{
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public string? ModifyPath { get; init; }
    public string? InstallLocation { get; init; }
    public string? DisplayIcon { get; init; }
    public bool NoModify { get; init; }
    public bool IsMsi { get; init; }
    public string? ProductCode { get; init; }

    // Store apps
    public bool IsStore { get; init; }
    public string? PackageFullName { get; init; }

    // Registry origin
    public RegistryHive Hive { get; init; }
    public RegistryView View { get; init; }
    public string? SubKey { get; init; }

    public string RegPath => SubKey == null ? "" : RegBackup.ToRegPath(Hive, View, SubKey);

    public string Source => IsStore ? "Store app"
        : Hive == RegistryHive.CurrentUser ? "Current user"
        : View == RegistryView.Registry32 ? "32-bit" : "64-bit";

    public bool CanModify => !IsStore && !NoModify && (ModifyPath != null || IsMsi);
    public bool HasQuietUninstall => !IsStore && (QuietUninstallString != null || IsMsi);

    /// <summary>Path to show an icon from: DisplayIcon, else the uninstaller exe.</summary>
    public string? IconSource => DisplayIcon ?? Util.CommandLine.ResolveExecutable(UninstallString);
}
