namespace FreeKeeper.Core.Services;

public enum AdviceLevel { None, Essential, Keep, Optional, Safe }

public sealed record ServiceAdvice(AdviceLevel Level, string Text)
{
    public static readonly ServiceAdvice None = new(AdviceLevel.None, "");

    public string LevelText => Level switch
    {
        AdviceLevel.Essential => "Essential",
        AdviceLevel.Keep => "Keep",
        AdviceLevel.Optional => "Optional",
        AdviceLevel.Safe => "Safe to disable",
        _ => "",
    };
}

/// <summary>Plain-English "can I turn this off?" hints for well-known Windows services. Conservative on purpose.</summary>
public static class ServiceAdvisor
{
    static readonly Dictionary<string, ServiceAdvice> Table = Build();

    public static ServiceAdvice For(string name)
    {
        if (Table.TryGetValue(name, out var a)) return a;
        // Per-user instances: "CDPUserSvc_4f2a1" → "CDPUserSvc"
        var us = name.LastIndexOf('_');
        return us > 0 && Table.TryGetValue(name[..us], out a) ? a : ServiceAdvice.None;
    }

    /// <summary>FreeKeeper refuses to stop or disable these: Windows breaks (or won't boot) without them.</summary>
    public static bool IsEssential(string name) => For(name).Level == AdviceLevel.Essential;

    static Dictionary<string, ServiceAdvice> Build()
    {
        var d = new Dictionary<string, ServiceAdvice>(StringComparer.OrdinalIgnoreCase);
        void E(string text, params string[] names) { foreach (var n in names) d[n] = new(AdviceLevel.Essential, text); }
        void K(string text, params string[] names) { foreach (var n in names) d[n] = new(AdviceLevel.Keep, text); }
        void O(string text, params string[] names) { foreach (var n in names) d[n] = new(AdviceLevel.Optional, text); }
        void S(string text, params string[] names) { foreach (var n in names) d[n] = new(AdviceLevel.Safe, text); }

        E("Core of Windows — it won't work properly without this.",
            "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "PlugPlay", "Power", "ProfSvc", "Winmgmt",
            "BrokerInfrastructure", "CoreMessagingRegistrar", "StateRepository", "SystemEventsBroker", "TimeBrokerSvc",
            "UserManager", "gpsvc", "EventSystem", "KeyIso", "Appinfo", "AppXSvc", "ClipSVC", "TrustedInstaller",
            "DeviceInstall", "DispBrokerDesktopSvc", "CryptSvc", "Schedule", "EventLog", "Wcmsvc", "nsi", "Dhcp",
            "Dnscache", "BFE", "mpssvc", "WinDefend", "SecurityHealthService", "wscsvc", "TokenBroker", "camsvc",
            "msiserver", "sppsvc", "VaultSvc", "WdNisSvc", "Sense", "mpsdrv", "CoreUIRegistrar", "AppReadiness",
            "DsmSvc", "LanmanWorkstation", "netprofm", "NlaSvc", "WinHttpAutoProxySvc", "SgrmBroker", "webthreatdefsvc",
            "webthreatdefusersvc", "AudioEndpointBuilder", "Audiosrv", "TextInputManagementService", "UdkUserSvc",
            "cbdhsvc", "Themes", "FontCache", "ShellHWDetection", "SENS", "UsoSvc", "wuauserv", "BITS", "DoSvc",
            "WaaSMedicSvc", "InstallService", "LicenseManager", "StorSvc", "OneSyncSvc", "UnistoreSvc", "UserDataSvc",
            "PimIndexMaintenanceSvc", "seclogon", "DeviceAssociationService", "hidserv", "WpnService", "WpnUserService",
            "Netman", "NcbService", "EFS", "KtmRm", "PolicyAgent", "IKEEXT", "lmhosts", "iphlpsvc", "AppIDSvc",
            "W32Time", "Winmgmt", "WlanSvc", "WwanSvc", "DusmSvc", "NgcSvc", "NgcCtnrSvc", "WbioSrvc");

        // Downgrade the ones that are important but not "Windows breaks" to Keep, with a reason.
        K("Windows Update. Turning it off leaves the PC without security fixes.", "wuauserv", "UsoSvc", "BITS", "DoSvc", "WaaSMedicSvc");
        K("Sound. Without it you'll have no audio.", "Audiosrv", "AudioEndpointBuilder");
        K("Wi-Fi. Needed unless the PC is only ever on a cable.", "WlanSvc");
        K("Mobile broadband (SIM card). Only matters on PCs with a cellular modem.", "WwanSvc");
        K("Keyboard, touch keyboard and emoji panel input. Many apps can't take typing without it.", "TextInputManagementService");
        K("Clipboard history and sync.", "cbdhsvc");
        K("Visual styles. Without it Windows looks like Windows 2000.", "Themes");
        K("Font cache. Apps start slower without it.", "FontCache");
        K("AutoPlay for USB drives and discs.", "ShellHWDetection");
        K("Store and app installs.", "InstallService", "LicenseManager");
        K("Windows Hello (face, fingerprint, PIN).", "NgcSvc", "NgcCtnrSvc", "WbioSrvc");
        K("Shows data usage per network and metered connections.", "DusmSvc");
        K("Keeps the clock right.", "W32Time");
        K("Networking plumbing (IPv6 transition, NetBIOS, connections). Leave it on unless you know you don't need it.",
            "iphlpsvc", "lmhosts", "Netman", "NcbService");
        K("VPN and IPsec connections.", "PolicyAgent", "IKEEXT");
        K("Encrypted files (EFS) and transactional file operations.", "EFS", "KtmRm");
        K("\"Run as a different user\".", "seclogon");
        K("Media and hotkey buttons on keyboards and remotes.", "hidserv");
        K("Pairing with wireless devices.", "DeviceAssociationService");
        K("Mail, Calendar and People data and sync.", "OneSyncSvc", "UnistoreSvc", "UserDataSvc", "PimIndexMaintenanceSvc");
        K("Storage settings and moving apps between drives.", "StorSvc");
        K("AppLocker app rules.", "AppIDSvc");
        K("Notifications.", "WpnService", "WpnUserService");
        K("Bluetooth. Needed for Bluetooth headsets, mice and controllers.", "bthserv", "BthAvctpSvc", "BTAGService", "BluetoothUserService");
        K("File and printer sharing on the local network.", "LanmanServer");
        K("Network discovery (seeing other PCs and devices).", "FDResPub", "fdPHost", "SSDPSRV", "upnphost");

        O("Search indexing for Start and Explorer. Off = searches are slower but the disk is quieter.", "WSearch");
        O("SysMain (Superfetch) preloads apps you use. Usually leave it on; some people turn it off on old hard drives.", "SysMain");
        O("Printing. Safe to disable if you never print or use \"Print to PDF\".", "Spooler", "PrintNotify", "PrintWorkflowUserSvc");
        O("Error reporting to Microsoft. Off = crash reports aren't sent.", "WerSvc");
        O("Location for apps (maps, weather). Off = apps can't find where you are.", "lfsvc");
        O("Scanners and cameras (WIA). Off if you have no scanner.", "stisvc");
        O("Compatibility assistant pop-ups for old programs.", "PcaSvc");
        O("Fixes broken shortcuts when files move on NTFS drives.", "TrkWks");
        O("Connected devices platform (phone link, nearby sharing).", "CDPSvc", "CDPUserSvc");
        O("Problem detection and troubleshooters.", "DPS", "WdiServiceHost", "WdiSystemHost");
        O("Touch keyboard and handwriting on older builds.", "TabletInputService");
        O("Internet Connection Sharing. Needed for the mobile hotspot.", "SharedAccess");
        O("Mobile hotspot.", "icssvc");
        O("Xbox controllers and accessories.", "XboxGipSvc");
        O("Remote Desktop (connecting *to* this PC).", "TermService", "UmRdpService", "SessionEnv");
        O("Hyper-V and WSL helpers. Needed if you use virtual machines or WSL.", "vmcompute", "HvHost", "vmms", "LxssManager");
        O("Phone calls through a linked phone.", "PhoneSvc");
        O("Smart cards. Off unless you sign in with a smart card.", "SCardSvr", "ScDeviceEnum", "SCPolicySvc");
        O("Offline files for network shares.", "CscService");
        O("Downloaded maps for the Maps app.", "MapsBroker");

        S("Sends usage data (telemetry) to Microsoft. Nothing on the PC needs it.", "DiagTrack");
        S("Helps telemetry routing (WAP push). Nothing on the PC needs it.", "dmwappushservice");
        S("Store demo mode for shop display PCs.", "RetailDemo");
        S("Fax. Safe unless you send faxes from the PC.", "Fax");
        S("Lets other PCs edit this PC's registry over the network. Best left disabled.", "RemoteRegistry");
        S("Windows Media Player network sharing.", "WMPNetworkSvc");
        S("Xbox Live sign-in, saves and networking. Safe if you don't play Xbox/Game Pass games.", "XblAuthManager", "XblGameSave", "XboxNetApiSvc");
        S("Windows Insider program. Safe unless you're on Insider builds.", "wisvc");
        S("Parental controls.", "WpcMonSvc");
        S("NFC payments.", "SEMgrSvc");
        S("Mixed Reality (VR) portal.", "MixedRealityOpenXRSvc", "spectrum", "SharedRealitySvc");
        S("Collects performance logs for diagnostics.", "diagsvc", "diagnosticshub.standardcollector.service");
        S("Contact/data sync for the old Messaging app.", "MessagingService");
        S("Downloads demo content for the old Retail mode and tips.", "wlidsvc_demo");

        return d;
    }
}
