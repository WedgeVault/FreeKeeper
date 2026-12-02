using FreeKeeper.Core.Privacy;

namespace FreeKeeper.Core.Swatter;

/// <summary>
/// One piece of "slop": something pushed onto the PC that keeps starting, nagging, updating or phoning home.
/// Swatting it does every listed action; unswatting puts each one back (removed Store apps come back from the Store).
/// </summary>
public sealed class SlopItem
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string? Warning { get; init; }
    /// <summary>Part of "Swat the usual suspects".</summary>
    public bool Recommended { get; init; }

    /// <summary>Process names (no .exe) ended when swatted.</summary>
    public string[] Kill { get; init; } = [];
    /// <summary>Exe names blocked from launching. Starting one shows "Allow it this time?".</summary>
    public string[] Block { get; init; } = [];
    /// <summary>Service names (wildcards allowed) set to Disabled and stopped.</summary>
    public string[] Services { get; init; } = [];
    /// <summary>Scheduled task paths (wildcards allowed) disabled.</summary>
    public string[] Tasks { get; init; } = [];
    /// <summary>Startup entry names (Run keys / Startup folder, wildcards allowed) switched off, like Task Manager does.</summary>
    public string[] Startup { get; init; } = [];
    /// <summary>Policy / setting values written (old values are saved and put back on unswat).</summary>
    public RegSetting[] Settings { get; init; } = [];
    /// <summary>Store app package names (wildcards allowed) removed for this user.</summary>
    public string[] StoreApps { get; init; } = [];
    /// <summary>Files/folders that show it's installed (env vars and * allowed).</summary>
    public string[] Detect { get; init; } = [];

    /// <summary>A plain list of what swatting does, shown under each item.</summary>
    public IEnumerable<string> Actions()
    {
        if (Kill.Length > 0) yield return "End: " + string.Join(", ", Kill.Select(k => k + ".exe"));
        if (Block.Length > 0) yield return "Block from starting (asks \"Allow it this time?\"): " + string.Join(", ", Block);
        if (Services.Length > 0) yield return "Disable services: " + string.Join(", ", Services);
        if (Tasks.Length > 0) yield return "Disable scheduled tasks: " + string.Join(", ", Tasks);
        if (Startup.Length > 0) yield return "Stop starting with Windows: " + string.Join(", ", Startup);
        foreach (var s in Settings) yield return "Set " + s.Display;
        if (StoreApps.Length > 0) yield return "Remove app: " + string.Join(", ", StoreApps);
    }
}

public static class SlopCatalog
{
    const string EdgePol = @"HKLM\SOFTWARE\Policies\Microsoft\Edge";
    const string ChromePol = @"HKLM\SOFTWARE\Policies\Google\Chrome";
    const string Adv = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string PF86 = "%ProgramFiles(x86)%", PF = "%ProgramFiles%", LA = "%LOCALAPPDATA%", RA = "%APPDATA%";

    public static readonly SlopItem[] All =
    [
        // ===== Microsoft Edge & Copilot =====
        new() { Id = "edge", Group = "Microsoft Edge & Copilot", Name = "Microsoft Edge (the browser)", Recommended = true,
            Description = "Stops Edge launching itself, pre-loading at sign-in (\"startup boost\") and staying in the background. When Windows or a link tries to open Edge you get a small \"Allow it this time?\" prompt instead.",
            Warning = "Apps built on Edge WebView2 (new Outlook, Teams, Widgets, many installers) are not affected — only the Edge browser itself.",
            Kill = ["msedge"], Block = ["msedge.exe"], Startup = ["MicrosoftEdgeAutoLaunch_*"],
            Settings = [new(EdgePol, "StartupBoostEnabled", 0), new(EdgePol, "BackgroundModeEnabled", 0)],
            Detect = [$@"{PF86}\Microsoft\Edge\Application\msedge.exe", $@"{PF}\Microsoft\Edge\Application\msedge.exe"] },
        new() { Id = "edgenags", Group = "Microsoft Edge & Copilot", Name = "Edge's sidebar, shopping pop-ups and nags", Recommended = true,
            Description = "For when you do use Edge: no Copilot sidebar, shopping coupons, MSN news feed on new tabs, Rewards, \"make Edge your default\" prompts or first-run tours.",
            Settings = [new(EdgePol, "HubsSidebarEnabled", 0), new(EdgePol, "EdgeShoppingAssistantEnabled", 0), new(EdgePol, "ShowRecommendationsEnabled", 0),
                        new(EdgePol, "PromotionalTabsEnabled", 0), new(EdgePol, "ShowMicrosoftRewards", 0), new(EdgePol, "HideFirstRunExperience", 1),
                        new(EdgePol, "DefaultBrowserSettingEnabled", 0), new(EdgePol, "NewTabPageContentEnabled", 0), new(EdgePol, "NewTabPageQuickLinksEnabled", 0),
                        new(EdgePol, "PersonalizationReportingEnabled", 0), new(EdgePol, "SpotlightExperiencesAndRecommendationsEnabled", 0)],
            Detect = [$@"{PF86}\Microsoft\Edge\Application", $@"{PF}\Microsoft\Edge\Application"] },
        new() { Id = "edgeupdate", Group = "Microsoft Edge & Copilot", Name = "Edge's updater (services and hourly tasks)",
            Description = "Edge's updater runs as two services and several scheduled tasks, and quietly reinstalls Edge shortcuts.",
            Warning = "The same updater also updates WebView2, which other apps use. Swat this only if you keep WebView2 updated another way (FreeKeeper's Updates page can).",
            Kill = ["MicrosoftEdgeUpdate"], Services = ["edgeupdate", "edgeupdatem", "MicrosoftEdgeElevationService"],
            Tasks = [@"\MicrosoftEdgeUpdateTaskMachineCore*", @"\MicrosoftEdgeUpdateTaskMachineUA*"],
            Detect = [$@"{PF86}\Microsoft\EdgeUpdate"] },
        new() { Id = "copilot", Group = "Microsoft Edge & Copilot", Name = "Copilot", Recommended = true,
            Description = "Turns off Copilot in Windows, hides its taskbar button and removes the Copilot app.",
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
                        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
                        new(Adv, "ShowCopilotButton", 0, 1)],
            StoreApps = ["Microsoft.Copilot", "Microsoft.Windows.Ai.Copilot.Provider"] },
        new() { Id = "officehub", Group = "Microsoft Edge & Copilot", Name = "Microsoft 365 Copilot app (the Office \"hub\")", Recommended = true,
            Description = "The preinstalled launcher that advertises Microsoft 365 subscriptions. Installed Office apps aren't touched.",
            StoreApps = ["Microsoft.MicrosoftOfficeHub"] },

        // ===== Windows extras =====
        new() { Id = "widgets", Group = "Windows extras", Name = "Widgets (news, weather, MSN feed)", Recommended = true,
            Description = "Removes the Widgets board from the taskbar and stops its background processes.",
            Kill = ["Widgets", "WidgetService"], Settings = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0)],
            Detect = [@"%ProgramFiles%\WindowsApps\MicrosoftWindows.Client.WebExperience_*"] },
        new() { Id = "teams", Group = "Windows extras", Name = "Microsoft Teams starting by itself", Recommended = true,
            Description = "Teams (free / personal) stops starting with Windows. You can still open it when you need it.",
            Kill = ["ms-teams"], Startup = ["com.squirrel.Teams.Teams", "Teams*"],
            Settings = [new(@"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\MSTeams_8wekyb3d8bbwe\TeamsTfwStartupTask", "State", 1, 2)],
            Detect = [$@"{LA}\Packages\MSTeams_8wekyb3d8bbwe", $@"{LA}\Microsoft\Teams"] },
        new() { Id = "onedrive", Group = "Windows extras", Name = "OneDrive",
            Description = "OneDrive stops starting, syncing, updating and nagging. Opening it shows \"Allow it this time?\".",
            Warning = "Files that only live in OneDrive (cloud icons) stop being available offline. Don't swat this if you back up with OneDrive.",
            Kill = ["OneDrive", "FileCoAuth"], Block = ["OneDrive.exe"], Startup = ["OneDrive"],
            Tasks = [@"\OneDrive Reporting Task-*", @"\OneDrive Standalone Update Task-*", @"\OneDrive Startup Task-*", @"\OneDrive Per-Machine Standalone Update Task"],
            Detect = [$@"{LA}\Microsoft\OneDrive\OneDrive.exe", $@"{PF}\Microsoft OneDrive\OneDrive.exe"] },
        new() { Id = "gamebar", Group = "Windows extras", Name = "Xbox Game Bar background recording",
            Description = "Stops Game Bar recording gameplay in the background and popping up over games.",
            Warning = "Win + G and Xbox screen capture stop working. Leave this if you record clips with Game Bar.",
            Kill = ["GameBar", "GameBarFTServer"],
            Settings = [new(@"HKCU\System\GameConfigStore", "GameDVR_Enabled", 0, 1), new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, 1),
                        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0)],
            Detect = [@"%ProgramFiles%\WindowsApps\Microsoft.XboxGamingOverlay_*"] },
        new() { Id = "phonelink", Group = "Windows extras", Name = "Phone Link running in the background",
            Description = "Removes Phone Link, which keeps a background process running even if you never linked a phone.",
            Kill = ["PhoneExperienceHost"], StoreApps = ["Microsoft.YourPhone"] },

        // ===== Preinstalled apps =====
        App("clipchamp", "Clipchamp video editor", "Clipchamp.Clipchamp", true),
        App("news", "Microsoft News / Start", "Microsoft.BingNews", true),
        App("bingsearch", "Bing Search app", "Microsoft.BingSearch", true),
        App("weather", "MSN Weather", "Microsoft.BingWeather", false),
        App("solitaire", "Solitaire & Casual Games (with ads)", "Microsoft.MicrosoftSolitaireCollection", true),
        App("tips", "Tips", "Microsoft.Getstarted", true),
        App("feedback", "Feedback Hub", "Microsoft.WindowsFeedbackHub", true),
        App("linkedin", "LinkedIn", "7EE7776C.LinkedInforWindows", true),
        App("devhome", "Dev Home", "Microsoft.Windows.DevHome", true),
        App("family", "Microsoft Family Safety", "MicrosoftCorporationII.MicrosoftFamily", true),
        App("outlooknew", "Outlook (new) preinstall", "Microsoft.OutlookForWindows", false, "Remove only if you don't use the new Outlook for your email."),
        App("todo", "Microsoft To Do", "Microsoft.Todos", false),
        App("powerautomate", "Power Automate", "Microsoft.PowerAutomateDesktop", false),
        App("gethelp", "Get Help", "Microsoft.GetHelp", false),
        App("quickassist", "Quick Assist", "MicrosoftCorporationII.QuickAssist", false,
            "Scammers often ask people to open Quick Assist. Remove it unless someone you trust uses it to help you."),
        new() { Id = "promo", Group = "Preinstalled apps", Name = "Promoted third-party apps (TikTok, Disney+, Instagram, Prime Video, McAfee…)", Recommended = true,
            Description = "Shortcuts and stub apps that come with Windows or your PC maker to advertise other companies' services.",
            StoreApps = ["BytedancePte.Ltd.TikTok", "Disney.37853FC22B2CE", "Facebook.Instagram*", "Facebook.Facebook*", "AmazonVideo.PrimeVideo",
                         "5A894077.McAfeeSecurity", "SpotifyAB.SpotifyMusic", "king.com.*", "Netflix*", "22364Disney.ESPNBetaPWA", "*.BookingcomPartnerApp"] },

        // ===== Google =====
        new() { Id = "googleupdate", Group = "Google", Name = "Google's updater (services and tasks)",
            Description = "Google installs an updater that runs as services and scheduled tasks several times a day, even when Chrome is closed.",
            Warning = "Chrome and other Google apps stop updating themselves — check FreeKeeper's Updates page now and then instead.",
            Kill = ["GoogleUpdate"], Block = ["GoogleUpdate.exe"],
            Services = ["gupdate", "gupdatem", "GoogleUpdaterService*", "GoogleUpdaterInternalService*", "GoogleChromeElevationService"],
            Tasks = [@"\GoogleUpdateTaskMachineCore*", @"\GoogleUpdateTaskMachineUA*", @"\GoogleSystem\GoogleUpdater\*", @"\GoogleUpdaterTaskSystem*", @"\GoogleUpdaterTaskUser*"],
            Detect = [$@"{PF86}\Google\Update", $@"{PF86}\Google\GoogleUpdater", $@"{LA}\Google\Update"] },
        new() { Id = "chromebg", Group = "Google", Name = "Chrome in the background + the Chrome Cleanup scanner", Recommended = true,
            Description = "Chrome stops running after you close it, and its \"software reporter\" stops scanning your PC (it can use a whole CPU core for minutes).",
            Kill = ["software_reporter_tool"], Block = ["software_reporter_tool.exe"],
            Settings = [new(ChromePol, "BackgroundModeEnabled", 0), new(ChromePol, "ChromeCleanupEnabled", 0), new(ChromePol, "ChromeCleanupReportingEnabled", 0)],
            Detect = [$@"{PF}\Google\Chrome\Application\chrome.exe", $@"{PF86}\Google\Chrome\Application\chrome.exe", $@"{LA}\Google\Chrome\Application\chrome.exe"] },

        // ===== Adobe =====
        new() { Id = "adobegenuine", Group = "Adobe", Name = "Adobe Genuine Service (licence checker)", Recommended = true,
            Description = "Background services and tasks that scan your PC for unlicensed Adobe software. Your Adobe apps keep working.",
            Kill = ["AGSService", "AGMService", "AdobeGCClient"], Block = ["AdobeGCClient.exe"],
            Services = ["AGSService", "AGMService"], Tasks = [@"\AdobeGCInvoker-1.0*"], Startup = ["AdobeGCInvoker-1.0"],
            Detect = [$@"{PF86}\Common Files\Adobe\AdobeGCClient", $@"{PF86}\Common Files\Adobe\Adobe Desktop Common\AdobeGenuineClient"] },
        new() { Id = "adobecc", Group = "Adobe", Name = "Creative Cloud in the background", Recommended = true,
            Description = "Stops Creative Cloud and its helpers (CCXProcess, CoreSync, notification client…) starting with Windows. Opening Creative Cloud yourself still works.",
            Kill = ["Creative Cloud", "Creative Cloud UI Helper", "Creative Cloud Helper", "CCXProcess", "CCLibrary", "CoreSync", "AdobeNotificationClient", "AdobeIPCBroker", "Adobe Desktop Service"],
            Block = ["CCXProcess.exe"], Startup = ["Adobe Creative Cloud", "CCXProcess", "Adobe CCXProcess", "AdobeAAMUpdater-1.0"],
            Services = ["AdobeUpdateService"],
            Detect = [$@"{PF}\Adobe\Adobe Creative Cloud", $@"{PF86}\Adobe\Adobe Creative Cloud", $@"{PF}\Common Files\Adobe\Adobe Desktop Common"] },
        new() { Id = "adobeupdate", Group = "Adobe", Name = "Acrobat / Reader updater",
            Description = "The Acrobat update service and its scheduled task.",
            Warning = "Acrobat Reader is a common target for attacks; if you swat this, update it by hand (Help → Check for updates) or from FreeKeeper's Updates page.",
            Kill = ["armsvc", "AdobeARM"], Services = ["AdobeARMservice"], Tasks = [@"\Adobe Acrobat Update Task*"],
            Detect = [$@"{PF86}\Common Files\Adobe\ARM", $@"{PF}\Common Files\Adobe\ARM"] },

        // ===== Telemetry tasks =====
        new() { Id = "officetelemetry", Group = "Telemetry from other software", Name = "Microsoft Office telemetry agent", Recommended = true,
            Description = "Office's telemetry tasks and client telemetry upload. Office itself is unaffected.",
            Tasks = [@"\Microsoft\Office\OfficeTelemetryAgentLogOn*", @"\Microsoft\Office\OfficeTelemetryAgentFallBack*"],
            Settings = [new(@"HKCU\Software\Policies\Microsoft\Office\Common\ClientTelemetry", "DisableTelemetry", 1),
                        new(@"HKCU\Software\Policies\Microsoft\Office\16.0\Common\ClientTelemetry", "SendTelemetry", 3)],
            Detect = [$@"{PF}\Microsoft Office", $@"{PF86}\Microsoft Office"] },
        new() { Id = "nvidia", Group = "Telemetry from other software", Name = "NVIDIA telemetry and profile updater tasks", Recommended = true,
            Description = "Scheduled tasks NVIDIA's drivers add for usage reports. Your graphics driver and game settings are unaffected.",
            Services = ["NvTelemetryContainer"], Tasks = [@"\NvTmRep*", @"\NvTmMon*", @"\NvProfileUpdaterDaily*", @"\NvProfileUpdaterOnLogon*", @"\NVIDIA GeForce Experience SelfUpdate*"],
            Detect = [$@"{PF}\NVIDIA Corporation"] },

        // ===== Startup hitchhikers (only stop autostart) =====
        Hitch("java", "Java Update Scheduler", ["SunJavaUpdateSched"], ["jusched"], true),
        Hitch("itunes", "iTunes Helper", ["iTunesHelper"], ["iTunesHelper"], true),
        Hitch("operaassist", "Opera Browser Assistant", ["Opera Browser Assistant"], ["browser_assistant"], true),
        Hitch("discord", "Discord", ["Discord"], [], false),
        Hitch("spotify", "Spotify", ["Spotify"], [], false),
        Hitch("steam", "Steam", ["Steam"], [], false),
        Hitch("epic", "Epic Games Launcher", ["EpicGamesLauncher"], [], false),
        Hitch("skype", "Skype", ["Skype*"], [], false),
    ];

    static SlopItem App(string id, string name, string package, bool recommended, string? warning = null) => new()
    {
        Id = "app." + id, Group = "Preinstalled apps", Name = name, Recommended = recommended, Warning = warning,
        Description = "Removes this preinstalled app for your account. You can reinstall it from the Microsoft Store any time.",
        StoreApps = [package],
    };

    static SlopItem Hitch(string id, string name, string[] startup, string[] kill, bool recommended) => new()
    {
        Id = "start." + id, Group = "Startup hitchhikers", Name = $"{name} starting with Windows", Recommended = recommended,
        Description = kill.Length > 0 ? $"A background helper nobody needs running all day. Stops it starting and ends it now."
                                      : $"{name} stops opening by itself when you sign in. Open it whenever you want it.",
        Startup = startup, Kill = kill,
    };
}
