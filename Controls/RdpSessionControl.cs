using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteDeck.Models;

namespace RemoteDeck.Controls;

/// <summary>
/// Hosts Windows' native Microsoft RDP ActiveX control (MsRdpClient9NotSafeForScripting)
/// via late-bound COM so no external tlbimp interop DLL is required.
/// </summary>
public class RdpSessionControl : Border, IRemoteSessionHost
{
    private readonly ConnectionItem _connection;
    private readonly string _username;
    private readonly string _domain;
    private readonly string _password;
    private readonly WindowsFormsHost _wfHost;
    private RdpAxHost? _axHost;
    private readonly TextBlock _statusOverlay;
    private bool _fitToWindow = true;

    public int DetectedMonitorCount => 1;
    public event Action<string>? StatusChanged;
    public event Action<int>? MonitorCountDetected;

    public RdpSessionControl(ConnectionItem connection, string username, string domain, string password)
    {
        _connection = connection;
        _username = username;
        _domain = domain;
        _password = password;

        Background = new SolidColorBrush(Color.FromRgb(16, 18, 22));

        _wfHost = new WindowsFormsHost
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = System.Windows.VerticalAlignment.Stretch
        };

        _statusOverlay = new TextBlock
        {
            Text = $"Initializing RDP for {_connection.Host}...",
            Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 205)),
            FontSize = 14,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };

        var grid = new Grid();
        grid.Children.Add(_wfHost);
        grid.Children.Add(_statusOverlay);
        Child = grid;

        SizeChanged += OnControlSizeChanged;
    }

    public void Connect()
    {
        Disconnect();
        try
        {
            _statusOverlay.Visibility = Visibility.Visible;
            _statusOverlay.Text = $"Connecting RDP to {_connection.Host}:{_connection.Port}...";
            StatusChanged?.Invoke("Connecting...");

            // MsTscAx.MsTscAx.10 (MsRdpClient9NotSafeForScripting) CLSID on Windows 10/11
            _axHost = new RdpAxHost("8B918B82-7985-4C24-89DF-C33AD2BBFBCD");
            ((System.ComponentModel.ISupportInitialize)_axHost).BeginInit();
            _wfHost.Child = _axHost;
            ((System.ComponentModel.ISupportInitialize)_axHost).EndInit();
            _axHost.CreateControl();

            dynamic rdp = _axHost.GetOcxInstance();
            rdp.Server = _connection.Host;
            if (!string.IsNullOrWhiteSpace(_username))
                rdp.UserName = _username;
            if (!string.IsNullOrWhiteSpace(_domain))
                rdp.Domain = _domain;

            rdp.DesktopWidth = Math.Max(1024, (int)ActualWidth);
            rdp.DesktopHeight = Math.Max(768, (int)ActualHeight);
            rdp.ColorDepth = 32;

            dynamic adv = rdp.AdvancedSettings9;
            adv.RDPPort = _connection.Port;
            adv.EnableCredSspSupport = true;
            adv.SmartSizing = _fitToWindow;
            adv.RedirectClipboard = true;
            adv.RedirectDrives = false;
            adv.AuthenticationLevel = 2; // Negotiate / warn on cert mismatch
            adv.DisplayConnectionBar = true;
            adv.PinConnectionBar = true;
            if (!string.IsNullOrEmpty(_password))
                adv.ClearTextPassword = _password;

            rdp.Connect();
            _statusOverlay.Visibility = Visibility.Collapsed;
            StatusChanged?.Invoke("Connected (RDP)");
            MonitorCountDetected?.Invoke(1);
        }
        catch (Exception ex)
        {
            _statusOverlay.Text = $"RDP Error: {ex.Message}";
            _statusOverlay.Visibility = Visibility.Visible;
            StatusChanged?.Invoke("RDP Error");
        }
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_axHost == null || ActualWidth < 200 || ActualHeight < 200) return;
        try
        {
            dynamic rdp = _axHost.GetOcxInstance();
            if ((short)rdp.Connected == 1)
            {
                rdp.UpdateSessionDisplaySettings(
                    (uint)ActualWidth, (uint)ActualHeight,
                    (uint)ActualWidth, (uint)ActualHeight,
                    0, 100, 100);
            }
        }
        catch
        {
            // Ignore if server doesn't support dynamic resolution update
        }
    }

    public void SetScaleMode(bool fitToWindow)
    {
        _fitToWindow = fitToWindow;
        try
        {
            if (_axHost != null)
            {
                dynamic rdp = _axHost.GetOcxInstance();
                rdp.AdvancedSettings9.SmartSizing = fitToWindow;
            }
        }
        catch { }
    }

    public void SetZoom(double zoomFactor) { }
    public void SetEdgePanMode(bool enabled) { }

    public void SetMonitorIndex(int monitorIndex)
    {
        // RDP uses dynamic resolution for the active window
    }

    public void SetSplitRatio(double ratio) { }

    public void SetViewOnly(bool viewOnly)
    {
        // Not applicable to standard RDP
    }

    public void SetFullScreen(bool fullScreen)
    {
        try
        {
            if (_axHost != null)
            {
                dynamic rdp = _axHost.GetOcxInstance();
                rdp.FullScreen = fullScreen;
            }
        }
        catch { }
    }

    public void SendCtrlAltDel()
    {
        try
        {
            if (_axHost != null)
            {
                dynamic rdp = _axHost.GetOcxInstance();
                // Ctrl+Alt+End in RDP triggers remote Ctrl+Alt+Del
                rdp.Focus();
            }
        }
        catch { }
    }

    public void TypeClipboard() { }

    public BitmapSource? CaptureScreenshot() => null;

    public void Disconnect()
    {
        try
        {
            if (_axHost != null)
            {
                dynamic rdp = _axHost.GetOcxInstance();
                if ((short)rdp.Connected != 0)
                    rdp.Disconnect();
                _axHost.Dispose();
                _axHost = null;
                _wfHost.Child = null;
            }
        }
        catch { }
    }

    public void Dispose() => Disconnect();

    private sealed class RdpAxHost : System.Windows.Forms.AxHost
    {
        public RdpAxHost(string clsid) : base(clsid) { }
        public object GetOcxInstance() => GetOcx();
    }
}
