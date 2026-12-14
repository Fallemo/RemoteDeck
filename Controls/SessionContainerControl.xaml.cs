using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using RemoteDeck.Models;

namespace RemoteDeck.Controls;

public partial class SessionContainerControl : UserControl, IDisposable
{
    public ConnectionItem Connection { get; }
    private readonly IRemoteSessionHost _host;
    private bool _fitToWindow = true;
    private bool _viewOnly;
    private bool _edgePanActive;
    private bool _suppressZoomEvent;
    private int _selectedMonitor;
    private readonly List<VncMonitorMirrorWindow> _dualWindows = new();
    private readonly AppSettings _settings;

    public event Action<SessionContainerControl>? DetachRequested;
    public event Action<ConnectionItem>? SaveQuickConnectRequested;
    public event Action? ConnectionSettingsChanged;

    public SessionContainerControl(ConnectionItem connection, string username, string domain, string password, AppSettings? settings = null)
    {
        InitializeComponent();
        Connection = connection;
        _settings = settings ?? new AppSettings();
        _viewOnly = true; // Always start VNC in View-Only mode
        SessionTitleText.Text = connection.Name;

        if (connection.Id.StartsWith("quick-", StringComparison.OrdinalIgnoreCase))
            BtnSaveQuick.Visibility = Visibility.Visible;

        if (connection.Protocol == ProtocolType.VNC)
        {
            var vnc = new VncSessionControl(connection, password)
            {
                AutoReconnect = _settings.AutoReconnect
            };
            _host = vnc;
            BtnViewOnly.Visibility = Visibility.Visible;
            BtnTypeClipboard.Visibility = Visibility.Visible;
            UpdateViewOnlyButton();
        }
        else
        {
            _host = new RdpSessionControl(connection, username, domain, password);
            BtnViewOnly.Visibility = Visibility.Collapsed;
            BtnTypeClipboard.Visibility = Visibility.Collapsed;
            BtnMonAll.Visibility = Visibility.Collapsed;
            BtnMon1.Visibility = Visibility.Collapsed;
            BtnMon2.Visibility = Visibility.Collapsed;
            BtnMon3.Visibility = Visibility.Collapsed;
            BtnEdgePan.Visibility = Visibility.Collapsed;
            BtnDualFs.Visibility = Visibility.Collapsed;
            BtnSplitLeft.Visibility = Visibility.Collapsed;
            BtnSplitRight.Visibility = Visibility.Collapsed;
            ZoomSlider.Visibility = Visibility.Collapsed;
            TxtZoomPct.Visibility = Visibility.Collapsed;

            // Dock toolbar in Row 0 above WindowsFormsHost so it's always visible on RDP!
            Grid.SetRow(FloatingToolbar, 0);
            FloatingToolbar.Opacity = 1.0;
            FloatingToolbar.Margin = new Thickness(0, 4, 0, 4);
            FloatingToolbar.MouseEnter -= FloatingToolbar_MouseEnter;
            FloatingToolbar.MouseLeave -= FloatingToolbar_MouseLeave;
        }

        _host.StatusChanged += status =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                SessionTitleText.Text = $"{connection.Name} · {status}";
                StatusDot.Fill = status.StartsWith("Connected")
                    ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
                    : status.StartsWith("Connecting")
                        ? new SolidColorBrush(Color.FromRgb(250, 204, 21))
                        : new SolidColorBrush(Color.FromRgb(239, 68, 68));
            });
        };

        _host.MonitorCountDetected += count =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (connection.Protocol == ProtocolType.VNC)
                {
                    MonitorSelectorPanel.Visibility = Visibility.Visible;
                    BtnEdgePan.Visibility = count >= 2 ? Visibility.Visible : Visibility.Collapsed;
                    BtnDualFs.Visibility = count >= 2 ? Visibility.Visible : Visibility.Collapsed;
                    BtnSplitLeft.Visibility = count == 2 ? Visibility.Visible : Visibility.Collapsed;
                    BtnSplitRight.Visibility = count == 2 ? Visibility.Visible : Visibility.Collapsed;
                    BtnMon2.Visibility = count >= 2 ? Visibility.Visible : Visibility.Collapsed;
                    BtnMon3.Visibility = count >= 3 ? Visibility.Visible : Visibility.Collapsed;
                    HighlightMonitorButton(_selectedMonitor);
                }
            });
        };

        HostSurface.Content = _host;
        HighlightMonitorButton(0);

        Loaded += (_, _) =>
        {
            if (!_hasConnectedOnce)
            {
                _hasConnectedOnce = true;
                _host.Connect();
            }
        };
    }

    private bool _hasConnectedOnce;

    private void FloatingToolbar_MouseEnter(object sender, MouseEventArgs e)
    {
        FloatingToolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)));
    }

    private void FloatingToolbar_MouseLeave(object sender, MouseEventArgs e)
    {
        FloatingToolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(0.32, TimeSpan.FromMilliseconds(250)));
    }

    private void BtnMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var idx))
        {
            _edgePanActive = false;
            _selectedMonitor = idx;
            _host.SetMonitorIndex(idx);
            HighlightMonitorButton(idx);
        }
    }

    private void BtnSplitLeft_Click(object sender, RoutedEventArgs e)
    {
        if (_host is VncSessionControl vnc)
        {
            vnc.SetSplitRatio(vnc.SplitRatio - 0.02);
            ConnectionSettingsChanged?.Invoke();
        }
    }

    private void BtnSplitRight_Click(object sender, RoutedEventArgs e)
    {
        if (_host is VncSessionControl vnc)
        {
            vnc.SetSplitRatio(vnc.SplitRatio + 0.02);
            ConnectionSettingsChanged?.Invoke();
        }
    }

    private void BtnEdgePan_Click(object sender, RoutedEventArgs e)
    {
        _edgePanActive = !_edgePanActive;
        _host.SetEdgePanMode(_edgePanActive);
        HighlightMonitorButton(_edgePanActive ? -1 : _selectedMonitor);
    }

    private void BtnSingleFullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (_host is RdpSessionControl rdp)
        {
            rdp.SetFullScreen(true);
            return;
        }

        if (_dualWindows.Count > 0)
        {
            CloseDualFullscreen();
            return;
        }

        if (_host is not VncSessionControl vnc || vnc.ActiveBitmap == null)
            return;

        var screens = System.Windows.Forms.Screen.AllScreens
            .OrderBy(s => s.Bounds.Left)
            .ToArray();
        int targetIdx = Math.Clamp(_settings.DualMonitorIndex1, 0, screens.Length - 1);

        // Show full remote desktop (or currently selected single monitor) on 1 physical monitor
        int monToShow = _selectedMonitor > 0 ? _selectedMonitor : 1;
        int totalMon = _selectedMonitor > 0 ? vnc.DetectedMonitorCount : 1;
        var win = new VncMonitorMirrorWindow(vnc, Connection.Name, monToShow, totalMon, screens[targetIdx].Bounds);
        win.ExitDualRequested += CloseDualFullscreen;
        _dualWindows.Add(win);
        win.Show();
    }

    private void BtnDualFullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (_dualWindows.Count > 0)
        {
            CloseDualFullscreen();
            return;
        }

        if (_host is not VncSessionControl vnc || vnc.ActiveBitmap == null)
            return;

        var screens = System.Windows.Forms.Screen.AllScreens
            .OrderBy(s => s.Bounds.Left)
            .ToArray();
        int count = Math.Min(vnc.DetectedMonitorCount, screens.Length);
        if (count < 2)
        {
            // Even on 1 physical monitor, open Monitor 2 in a separate window
            var w = new VncMonitorMirrorWindow(vnc, Connection.Name, 2, vnc.DetectedMonitorCount, screens[0].WorkingArea);
            w.WindowStyle = WindowStyle.SingleBorderWindow;
            w.ResizeMode = ResizeMode.CanResize;
            w.ExitDualRequested += CloseDualFullscreen;
            _dualWindows.Add(w);
            w.Show();
            return;
        }

        // Use user's preferred physical monitor indices from Settings (e.g. 0 & 1, or 1 & 2)
        int[] targetIndices =
        {
            Math.Clamp(_settings.DualMonitorIndex1, 0, screens.Length - 1),
            Math.Clamp(_settings.DualMonitorIndex2, 0, screens.Length - 1)
        };
        if (targetIndices[0] == targetIndices[1])
            targetIndices[1] = (targetIndices[0] + 1) % screens.Length;

        for (int i = 0; i < Math.Min(count, 2); i++)
        {
            var win = new VncMonitorMirrorWindow(vnc, Connection.Name, i + 1, vnc.DetectedMonitorCount, screens[targetIndices[i]].Bounds);
            win.ExitDualRequested += CloseDualFullscreen;
            _dualWindows.Add(win);
            win.Show();
        }
    }

    private void CloseDualFullscreen()
    {
        foreach (var w in _dualWindows.ToList())
        {
            try { w.Close(); } catch { }
        }
        _dualWindows.Clear();
    }

    private void HighlightMonitorButton(int activeIdx)
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(59, 130, 246));
        var normalBg = Brushes.Transparent;

        BtnMonAll.Background = activeIdx == 0 && !_edgePanActive ? activeBg : normalBg;
        BtnEdgePan.Background = _edgePanActive ? activeBg : normalBg;
        BtnMon1.Background = activeIdx == 1 && !_edgePanActive ? activeBg : normalBg;
        BtnMon2.Background = activeIdx == 2 && !_edgePanActive ? activeBg : normalBg;
        BtnMon3.Background = activeIdx == 3 && !_edgePanActive ? activeBg : normalBg;
    }

    private void BtnViewOnly_Click(object sender, RoutedEventArgs e)
    {
        _viewOnly = !_viewOnly;
        _host.SetViewOnly(_viewOnly);
        UpdateViewOnlyButton();
    }

    private void UpdateViewOnlyButton()
    {
        BtnViewOnly.Content = _viewOnly ? "👁 View" : "🖱 Control";
        BtnViewOnly.Background = _viewOnly
            ? new SolidColorBrush(Color.FromArgb(90, 234, 179, 8))
            : new SolidColorBrush(Color.FromArgb(90, 34, 197, 94));
    }

    private void BtnScale_Click(object sender, RoutedEventArgs e)
    {
        _fitToWindow = true;
        _host.SetScaleMode(true);
        _suppressZoomEvent = true;
        ZoomSlider.Value = 1.0;
        _suppressZoomEvent = false;
        TxtZoomPct.Text = "Fit";
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressZoomEvent || !IsLoaded) return;
        _fitToWindow = false;
        _host.SetZoom(e.NewValue);
        TxtZoomPct.Text = $"{(int)(e.NewValue * 100)}%";
    }

    private void BtnCtrlAltDel_Click(object sender, RoutedEventArgs e) => _host.SendCtrlAltDel();

    private void BtnTypeClipboard_Click(object sender, RoutedEventArgs e) => _host.TypeClipboard();

    private void BtnSaveQuick_Click(object sender, RoutedEventArgs e)
    {
        SaveQuickConnectRequested?.Invoke(Connection);
        BtnSaveQuick.Visibility = Visibility.Collapsed;
    }

    private void BtnScreenshot_Click(object sender, RoutedEventArgs e)
    {
        var bmp = _host.CaptureScreenshot();
        if (bmp == null) return;

        try
        {
            Clipboard.SetImage(bmp);
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "RemoteDeck");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"{Connection.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            using var fs = File.Create(file);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            encoder.Save(fs);
        }
        catch { }
    }

    private void BtnDetach_Click(object sender, RoutedEventArgs e) => DetachRequested?.Invoke(this);

    private void BtnReconnect_Click(object sender, RoutedEventArgs e) => _host.Connect();

    public void Dispose()
    {
        CloseDualFullscreen();
        _host.Dispose();
    }
}
