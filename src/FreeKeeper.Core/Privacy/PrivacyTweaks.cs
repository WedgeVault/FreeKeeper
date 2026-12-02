using FreeKeeper.Core.History;
using FreeKeeper.Core.Reg;
using Microsoft.Win32;

namespace FreeKeeper.Core.Privacy;

/// <summary>One registry value a tweak sets. OffValue null = Windows' default is "value not present".</summary>
public sealed record RegSetting(string Key, string Name, int OnValue, int? OffValue = null)
{
    public bool NeedsAdmin => Key.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase);
    public string Display => $@"{Key}\{Name} = {OnValue}";
}

public enum TweakState { Off, On, Partly }

public sealed class PrivacyTweak
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required RegSetting[] Settings { get; init; }
    /// <summary>Part of "Apply recommended".</summary>
    public bool Recommended { get; init; } = true;
    /// <summary>Takes effect after Explorer restarts / you sign out.</summary>
    public bool NeedsRestart { get; init; }
    public string? Note { get; init; }

    public bool NeedsAdmin => Settings.Any(s => s.NeedsAdmin);
}

/// <summary>
/// Reversible Windows privacy switches. Every switch shows the exact registry values it changes, the old values are
/// saved to a .reg backup before each change, and switching off writes Windows' defaults back.
/// </summary>
public static class PrivacyTweaks
{
    const string Cdm = @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    const string Adv = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static readonly PrivacyTweak[] All =
    [
        // ---- Data sent to Microsoft
        new() { Id = "telemetry", Group = "Data sent to Microsoft", Name = "Send only required diagnostic data",
            Description = "Limits the diagnostic data Windows uploads to the minimum. (Windows Home treats this as \"Required\"; only Enterprise can turn it off completely.)",
            Settings = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0),
                        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DisableOneSettingsDownloads", 1)] },
        new() { Id = "tailored", Group = "Data sent to Microsoft", Name = "No tailored experiences",
            Description = "Stops Microsoft using your diagnostic data to pick tips, ads and recommendations for you.",
            Settings = [new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1)] },
        new() { Id = "feedback", Group = "Data sent to Microsoft", Name = "Never ask for feedback",
            Description = "Stops the \"How likely are you to recommend Windows?\" pop-ups.",
            Settings = [new(@"HKCU\Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0),
                        new(@"HKCU\Software\Microsoft\Siuf\Rules", "PeriodInNanoSeconds", 0)] },
        new() { Id = "activity", Group = "Data sent to Microsoft", Name = "Don't keep or upload activity history",
            Description = "Stops Windows recording which apps, files and sites you open for the Timeline / \"pick up where you left off\".",
            Settings = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
                        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0)] },
        new() { Id = "inking", Group = "Data sent to Microsoft", Name = "No inking & typing personalization",
            Description = "Stops Windows collecting what you type and write to build a personal dictionary in the cloud.",
            Settings = [new(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, 0),
                        new(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, 0),
                        new(@"HKCU\Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, 1),
                        new(@"HKCU\Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, 1)] },
        new() { Id = "speech", Group = "Data sent to Microsoft", Name = "No online speech recognition",
            Description = "Voice typing and dictation stop sending your voice to Microsoft's cloud.", Recommended = false,
            Settings = [new(@"HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, 1)] },

        // ---- Ads & suggestions
        new() { Id = "adid", Group = "Ads & suggestions", Name = "Turn off the advertising ID",
            Description = "Apps can no longer use your advertising ID to track you across apps.",
            Settings = [new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1)] },
        new() { Id = "startads", Group = "Ads & suggestions", Name = "No suggested apps in Start", NeedsRestart = true,
            Description = "Removes \"suggestions\" (ads for Store apps) from Start and stops them being installed for you.",
            Settings = [new(Cdm, "SystemPaneSuggestionsEnabled", 0, 1), new(Cdm, "SubscribedContent-338388Enabled", 0, 1),
                        new(Cdm, "SilentInstalledAppsEnabled", 0, 1), new(Cdm, "OemPreInstalledAppsEnabled", 0, 1),
                        new(Cdm, "PreInstalledAppsEnabled", 0, 1)] },
        new() { Id = "startrecs", Group = "Ads & suggestions", Name = "No tips & new apps in Start's Recommended", NeedsRestart = true,
            Description = "Windows 11: Start's Recommended section stops showing tips, shortcuts and promoted apps.",
            Settings = [new(Adv, "Start_IrisRecommendations", 0, 1)] },
        new() { Id = "lockads", Group = "Ads & suggestions", Name = "No fun facts & tips on the lock screen",
            Description = "Stops the lock screen overlay with facts, tips and ads (your picture stays).",
            Settings = [new(Cdm, "RotatingLockScreenOverlayEnabled", 0, 1), new(Cdm, "SubscribedContent-338387Enabled", 0, 1)] },
        new() { Id = "tips", Group = "Ads & suggestions", Name = "No \"tips and suggestions\" notifications",
            Description = "Stops notifications that suggest Microsoft features and services.",
            Settings = [new(Cdm, "SubscribedContent-338389Enabled", 0, 1), new(Cdm, "SoftLandingEnabled", 0, 1)] },
        new() { Id = "settingsads", Group = "Ads & suggestions", Name = "No suggested content in Settings",
            Description = "Removes the promoted content cards in the Settings app.",
            Settings = [new(Cdm, "SubscribedContent-338393Enabled", 0, 1), new(Cdm, "SubscribedContent-353694Enabled", 0, 1),
                        new(Cdm, "SubscribedContent-353696Enabled", 0, 1)] },
        new() { Id = "welcome", Group = "Ads & suggestions", Name = "No \"finish setting up your PC\" screens",
            Description = "Stops the full-screen \"Let's finish setting up\" pages after updates that push Microsoft 365, OneDrive and Edge.",
            Settings = [new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, 1),
                        new(Cdm, "SubscribedContent-310093Enabled", 0, 1)] },
        new() { Id = "explorerads", Group = "Ads & suggestions", Name = "No sync-provider ads in File Explorer", NeedsRestart = true,
            Description = "Stops File Explorer showing banners for OneDrive / Microsoft 365.",
            Settings = [new(Adv, "ShowSyncProviderNotifications", 0, 1)] },
        new() { Id = "langlist", Group = "Ads & suggestions", Name = "Don't share my language list with websites",
            Description = "Websites can't read your installed languages to tailor content.",
            Settings = [new(@"HKCU\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1)] },

        // ---- Search
        new() { Id = "bing", Group = "Search", Name = "No Bing web results in Start search", NeedsRestart = true,
            Description = "Start's search box searches only your PC — no web results, no searches sent to Bing.",
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1),
                        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0)] },
        new() { Id = "highlights", Group = "Search", Name = "No search highlights",
            Description = "Removes the daily illustrations and trending searches from the search box.",
            Settings = [new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, 1)] },
        new() { Id = "cloudsearch", Group = "Search", Name = "Don't search my Microsoft account content",
            Description = "Start search stops looking through your OneDrive, Outlook and Bing history.", Recommended = false,
            Settings = [new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsMSACloudSearchEnabled", 0, 1),
                        new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsAADCloudSearchEnabled", 0, 1)] },

        // ---- AI features
        new() { Id = "copilot", Group = "AI features", Name = "Turn off Copilot in Windows", NeedsRestart = true,
            Description = "Hides the built-in Copilot and its taskbar button. (A separately installed Copilot app can still be uninstalled from Programs.)",
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
                        new(Adv, "ShowCopilotButton", 0, 1)] },
        new() { Id = "recall", Group = "AI features", Name = "Turn off Recall snapshots",
            Description = "Copilot+ PCs: Windows won't save snapshots of your screen to search later.",
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1),
                        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1)] },
        new() { Id = "clickdo", Group = "AI features", Name = "Turn off Click to Do",
            Description = "Copilot+ PCs: stops the on-screen AI actions overlay (Win + click).", Recommended = false,
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Windows\WindowsAI", "DisableClickToDo", 1)] },

        // ---- Taskbar & news
        new() { Id = "widgets", Group = "Taskbar & news", Name = "Turn off Widgets news feed", Recommended = false, NeedsRestart = true,
            Description = "Removes the Widgets board (weather, news, MSN) from the taskbar for everyone on this PC.",
            Settings = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0)] },
        new() { Id = "tracking", Group = "Taskbar & news", Name = "Don't track app launches", Recommended = false,
            Description = "Windows stops counting which apps you open (Start's \"Most used\" list goes away).",
            Settings = [new(Adv, "Start_TrackProgs", 0, 1)] },
    ];

    public static TweakState State(PrivacyTweak t)
    {
        int on = t.Settings.Count(s => Read(s) == s.OnValue);
        return on == 0 ? TweakState.Off : on == t.Settings.Length ? TweakState.On : TweakState.Partly;
    }

    public static int? Read(RegSetting s)
    {
        try
        {
            using var k = RegPath.Open(s.Key);
            return k?.GetValue(s.Name) is int v ? v : null;
        }
        catch { return null; }
    }

    /// <summary>Switches a group of tweaks on or off. Saves one .reg backup of the old values first. Returns the backup file.</summary>
    public static string? Apply(IReadOnlyList<PrivacyTweak> tweaks, bool on)
    {
        if (tweaks.Count == 0) return null;
        var reg = new RegFile();
        reg.Comment($"FreeKeeper: privacy settings before \"{(on ? "turn on" : "turn off")}\" of {string.Join(", ", tweaks.Select(t => t.Name))}");
        foreach (var s in tweaks.SelectMany(t => t.Settings))
        {
            using var k = RegPath.Open(s.Key);
            var old = k == null ? null : RegRaw.Read(k, s.Name);
            reg.AddRaw(s.Key, [(s.Name, old?.Type ?? 4, old?.Data)]); // missing before → "name"=- removes it again
        }
        var backup = reg.SaveBackup(tweaks.Count == 1 ? $"Privacy {tweaks[0].Name}" : "Privacy settings");

        var failed = new List<string>();
        foreach (var t in tweaks)
            foreach (var s in t.Settings)
            {
                try
                {
                    if (!RegPath.TryParse(s.Key, out var hive, out var sub)) continue;
                    using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    int? value = on ? s.OnValue : s.OffValue;
                    if (value is int v)
                    {
                        using var k = root.CreateSubKey(sub, writable: true);
                        k.SetValue(s.Name, v, RegistryValueKind.DWord);
                    }
                    else
                    {
                        using var k = root.OpenSubKey(sub, writable: true);
                        k?.DeleteValue(s.Name, throwOnMissingValue: false);
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    failed.Add(t.Name);
                    break;
                }
            }

        var names = tweaks.Count <= 3 ? string.Join(", ", tweaks.Select(t => t.Name)) : $"{tweaks.Count} privacy settings";
        ActionLog.Add("Privacy", $"{(on ? "Turned on" : "Turned off")}: {names}", backup);
        if (failed.Count > 0)
            throw new UnauthorizedAccessException("Windows wouldn't let FreeKeeper change: " + string.Join(", ", failed.Distinct()) +
                (Util.Shell.IsAdmin ? "" : "\n\nSome of these need FreeKeeper to run as administrator."));
        return backup;
    }
}
