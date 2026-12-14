using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RemoteDeck.Models;

public enum ProtocolType
{
    RDP,
    VNC
}

public enum OnlineStatus
{
    Unknown,
    Checking,
    Online,
    Offline
}

public partial class ConnectionItem : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _host = string.Empty;

    [ObservableProperty]
    private int _port = 3389;

    [ObservableProperty]
    private ProtocolType _protocol = ProtocolType.RDP;

    [ObservableProperty]
    private string _groupPath = string.Empty;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _domain = string.Empty;

    /// <summary>
    /// DPAPI-encrypted password (Base64). Empty means inherit from parent group.
    /// </summary>
    public string EncryptedPassword { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _viewOnly;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _macAddress = string.Empty;

    /// <summary>
    /// 0 = auto-detect monitors by aspect ratio; 1/2/3 = force monitor count for VNC cropping.
    /// </summary>
    public int MonitorCountOverride { get; set; }

    /// <summary>
    /// Horizontal split ratio for 2-monitor VNC desktops with mixed resolutions (0.25..0.75, default 0.5).
    /// </summary>
    public double MonitorSplitRatio { get; set; } = 0.5;

    public DateTime? LastConnected { get; set; }

    [JsonIgnore]
    [ObservableProperty]
    private OnlineStatus _status = OnlineStatus.Unknown;

    [JsonIgnore]
    public string ProtocolBadge => Protocol == ProtocolType.RDP ? "RDP" : "VNC";

    [JsonIgnore]
    public string DisplayEndpoint => Port is 3389 or 5900 ? Host : $"{Host}:{Port}";
}

public partial class GroupConfig : ObservableObject
{
    public string Path { get; set; } = string.Empty;
    public string DefaultUsername { get; set; } = string.Empty;
    public string DefaultDomain { get; set; } = string.Empty;
    public string EncryptedDefaultPassword { get; set; } = string.Empty;
}

public class AppSettings
{
    public int DualMonitorIndex1 { get; set; } = 0;
    public int DualMonitorIndex2 { get; set; } = 1;
    public bool AutoReconnect { get; set; } = true;
    public bool AutoPingEnabled { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public List<string> ExpandedGroups { get; set; } = new();
}

public class AppDataStore
{
    public List<ConnectionItem> Connections { get; set; } = new();
    public List<GroupConfig> Groups { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
}
