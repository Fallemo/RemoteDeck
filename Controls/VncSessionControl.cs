using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteDeck.Models;
using RemoteDeck.Services;

namespace RemoteDeck.Controls;

public interface IRemoteSessionHost : IDisposable
{
    void Connect();
    void Disconnect();
    void SendCtrlAltDel();
    void TypeClipboard();
    void SetScaleMode(bool fitToWindow);
    void SetZoom(double zoomFactor);
    void SetEdgePanMode(bool enabled);
    void SetMonitorIndex(int monitorIndex); // 0 = All, 1 = Mon 1, 2 = Mon 2, 3 = Mon 3
    void SetSplitRatio(double ratio);
    void SetViewOnly(bool viewOnly);
    BitmapSource? CaptureScreenshot();
    int DetectedMonitorCount { get; }
    event Action<string>? StatusChanged;
    event Action<int>? MonitorCountDetected;
}

public class VncSessionControl : Border, IRemoteSessionHost
{
    private readonly ConnectionItem _connection;
    private readonly string _password;
    private VncClient? _client;
    private WriteableBitmap? _bitmap;
    private readonly ContentControl _viewport;
    private readonly ImageBrush _screenBrush;
    private readonly ScrollViewer _scrollViewer;
    private readonly TextBlock _statusOverlay;

    private bool _fitToWindow = true;
    private double _zoomFactor = 1.0;
    private bool _edgePanMode;
    private double _panOffsetX; // 0.0 .. (1.0 - sliceWidth)
    private double _lastMouseX = -1;
    private readonly System.Windows.Threading.DispatcherTimer _panTimer;
    private bool _viewOnly;
    private int _selectedMonitor; // 0 = All, 1..N = specific monitor
    private int _detectedMonitors = 1;
    private byte _buttonMask;
    private long _lastMoveTicks;
    private int _redrawPending;
    private int _dirtyX1 = int.MaxValue, _dirtyY1 = int.MaxValue, _dirtyX2, _dirtyY2;
    private bool _userDisconnected;
    private CancellationTokenSource? _reconnectCts;

    public bool AutoReconnect { get; set; } = true;

    public VncClient? ActiveClient => _client;
    public WriteableBitmap? ActiveBitmap => _bitmap;
    public bool IsViewOnly => _viewOnly;
    public double SplitRatio => _splitRatio;
    private double _splitRatio = 0.5;
    public event Action<bool>? ViewOnlyChanged;
    public event Action<double>? SplitRatioChanged;

    public int DetectedMonitorCount => _detectedMonitors;
    public event Action<string>? StatusChanged;
    public event Action<int>? MonitorCountDetected;

    public VncSessionControl(ConnectionItem connection, string password)
    {
        _connection = connection;
        _password = password;
        _viewOnly = true; // Always start VNC in View-Only mode for safety; user clicks Control when ready
        _splitRatio = connection.MonitorSplitRatio is >= 0.25 and <= 0.75 ? connection.MonitorSplitRatio : 0.5;

        Background = new SolidColorBrush(Color.FromRgb(16, 18, 22));
        Focusable = true;

        _screenBrush = new ImageBrush
        {
            Stretch = Stretch.Uniform,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(0, 0, 1, 1)
        };
        RenderOptions.SetBitmapScalingMode(_screenBrush, BitmapScalingMode.Linear);

        _viewport = new ContentControl
        {
            Background = _screenBrush,
            Focusable = true,
            IsTabStop = true,
            FocusVisualStyle = null,
            Content = new Border { Background = _screenBrush }
        };

        _viewport.MouseMove += OnViewportMouseMove;
        _viewport.MouseDown += OnViewportMouseDown;
        _viewport.MouseUp += OnViewportMouseUp;
        _viewport.MouseWheel += OnViewportMouseWheel;
        _viewport.PreviewKeyDown += OnViewportKeyDown;
        _viewport.PreviewKeyUp += OnViewportKeyUp;
        _viewport.PreviewTextInput += OnViewportTextInput;
        _viewport.MouseEnter += (_, _) => Keyboard.Focus(_viewport);

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = _viewport,
            Background = Brushes.Transparent
        };

        _statusOverlay = new TextBlock
        {
            Text = $"Connecting to {_connection.Host}:{_connection.Port}...",
            Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 205)),
            FontSize = 14,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };

        var grid = new Grid();
        grid.Children.Add(_scrollViewer);
        grid.Children.Add(_statusOverlay);
        Child = grid;

        _panTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _panTimer.Tick += OnPanTimerTick;
    }

    private void OnPanTimerTick(object? sender, EventArgs e)
    {
        if (!_edgePanMode || _detectedMonitors <= 1 || _viewport.ActualWidth <= 0 || _lastMouseX < 0)
            return;

        double edgeZone = 70.0;
        double slice = 1.0 / _detectedMonitors;
        double maxOffset = 1.0 - slice;
        double speed = 0.014;

        if (_lastMouseX < edgeZone && _panOffsetX > 0)
        {
            double factor = 1.0 - (_lastMouseX / edgeZone);
            _panOffsetX = Math.Max(0, _panOffsetX - speed * (0.4 + factor));
            _screenBrush.Viewbox = new Rect(_panOffsetX, 0, slice, 1);
        }
        else if (_lastMouseX > _viewport.ActualWidth - edgeZone && _panOffsetX < maxOffset)
        {
            double factor = 1.0 - ((_viewport.ActualWidth - _lastMouseX) / edgeZone);
            _panOffsetX = Math.Min(maxOffset, _panOffsetX + speed * (0.4 + factor));
            _screenBrush.Viewbox = new Rect(_panOffsetX, 0, slice, 1);
        }
    }

    public async void Connect()
    {
        _reconnectCts?.Cancel();
        _userDisconnected = false;
        _client?.Dispose();
        _client = null;

        _statusOverlay.Visibility = Visibility.Visible;
        _statusOverlay.Text = $"Connecting to {_connection.Host}:{_connection.Port}...";
        StatusChanged?.Invoke("Connecting...");

        _client = new VncClient();
        _client.FramebufferResized += OnFramebufferResized;
        _client.FramebufferUpdated += OnFramebufferUpdated;
        _client.ServerClipboardReceived += text =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try { Clipboard.SetText(text); } catch { }
            });
        };
        _client.Disconnected += reason =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _statusOverlay.Text = AutoReconnect && !_userDisconnected
                    ? $"Disconnected ({reason}). Auto-reconnecting..."
                    : $"Disconnected: {reason}";
                _statusOverlay.Visibility = Visibility.Visible;
                StatusChanged?.Invoke(AutoReconnect && !_userDisconnected ? "Reconnecting..." : "Disconnected");

                if (AutoReconnect && !_userDisconnected)
                    _ = ScheduleReconnectAsync();
            });
        };

        try
        {
            await _client.ConnectAsync(_connection.Host, _connection.Port, _password);
            Dispatcher.Invoke(() =>
            {
                _statusOverlay.Visibility = Visibility.Collapsed;
                StatusChanged?.Invoke($"Connected ({_client.FramebufferWidth}×{_client.FramebufferHeight})");
                Keyboard.Focus(_viewport);
            });
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() =>
            {
                _statusOverlay.Text = $"Connection failed: {ex.Message}";
                _statusOverlay.Visibility = Visibility.Visible;
                StatusChanged?.Invoke("Failed");

                if (AutoReconnect && !_userDisconnected && ex is not UnauthorizedAccessException)
                    _ = ScheduleReconnectAsync();
            });
        }
    }

    private async Task ScheduleReconnectAsync()
    {
        _reconnectCts?.Cancel();
        _reconnectCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(4000, _reconnectCts.Token);
            if (!_userDisconnected)
                Dispatcher.Invoke(Connect);
        }
        catch (OperationCanceledException) { }
    }

    private void OnFramebufferResized(int w, int h)
    {
        Dispatcher.Invoke(() =>
        {
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _screenBrush.ImageSource = _bitmap;

            // Detect multi-monitor setup by aspect ratio (TightVNC spans all monitors)
            if (_connection.MonitorCountOverride > 0)
            {
                _detectedMonitors = _connection.MonitorCountOverride;
            }
            else
            {
                double ratio = (double)w / Math.Max(1, h);
                // Single 16:9 = 1.78, Single 21:9 ultrawide = 2.37, Dual 16:9 = 3.56, Triple 16:9 = 5.33
                _detectedMonitors = ratio > 4.2 ? 3 : (ratio > 2.55 ? 2 : 1);
            }

            MonitorCountDetected?.Invoke(_detectedMonitors);
            ApplyViewportTransform();
        });
    }

    private void OnFramebufferUpdated(int x, int y, int w, int h)
    {
        if (_client == null) return;

        // Coalesce dirty rectangles so the UI thread renders smoothly at 60fps without backlog
        lock (_client.FramebufferLock)
        {
            if (x < _dirtyX1) _dirtyX1 = x;
            if (y < _dirtyY1) _dirtyY1 = y;
            if (x + w > _dirtyX2) _dirtyX2 = x + w;
            if (y + h > _dirtyY2) _dirtyY2 = y + h;
        }

        if (Interlocked.Exchange(ref _redrawPending, 1) == 1)
            return;

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _redrawPending, 0);
            if (_bitmap == null || _client == null) return;

            int rx, ry, rw, rh;
            lock (_client.FramebufferLock)
            {
                rx = Math.Clamp(_dirtyX1, 0, _bitmap.PixelWidth);
                ry = Math.Clamp(_dirtyY1, 0, _bitmap.PixelHeight);
                int rx2 = Math.Clamp(_dirtyX2, 0, _bitmap.PixelWidth);
                int ry2 = Math.Clamp(_dirtyY2, 0, _bitmap.PixelHeight);
                rw = rx2 - rx;
                rh = ry2 - ry;
                _dirtyX1 = int.MaxValue; _dirtyY1 = int.MaxValue;
                _dirtyX2 = 0; _dirtyY2 = 0;

                if (rw <= 0 || rh <= 0 || _client.Framebuffer.Length < _bitmap.PixelWidth * _bitmap.PixelHeight * 4)
                    return;

                _bitmap.WritePixels(
                    new Int32Rect(rx, ry, rw, rh),
                    _client.Framebuffer,
                    _bitmap.PixelWidth * 4,
                    ry * _bitmap.PixelWidth * 4 + rx * 4);
            }
        });
    }

    public void SetMonitorIndex(int monitorIndex)
    {
        _edgePanMode = false;
        _panTimer.Stop();
        _selectedMonitor = Math.Clamp(monitorIndex, 0, _detectedMonitors);
        ApplyViewportTransform();
    }

    public void SetSplitRatio(double ratio)
    {
        _splitRatio = Math.Clamp(ratio, 0.25, 0.75);
        _connection.MonitorSplitRatio = _splitRatio;
        ApplyViewportTransform();
        SplitRatioChanged?.Invoke(_splitRatio);
    }

    public Rect GetMonitorViewbox(int monitorIndex, int totalMonitors)
    {
        if (totalMonitors <= 1 || monitorIndex <= 0)
            return new Rect(0, 0, 1, 1);

        if (totalMonitors == 2)
        {
            return monitorIndex == 1
                ? new Rect(0, 0, _splitRatio, 1)
                : new Rect(_splitRatio, 0, 1.0 - _splitRatio, 1);
        }

        double slice = 1.0 / totalMonitors;
        return new Rect((monitorIndex - 1) * slice, 0, slice, 1);
    }

    public void SetEdgePanMode(bool enabled)
    {
        _edgePanMode = enabled && _detectedMonitors > 1;
        if (_edgePanMode)
        {
            _selectedMonitor = 0;
            _panOffsetX = 0;
            _panTimer.Start();
        }
        else
        {
            _panTimer.Stop();
        }
        ApplyViewportTransform();
    }

    public void SetScaleMode(bool fitToWindow)
    {
        _fitToWindow = fitToWindow;
        if (fitToWindow) _zoomFactor = 1.0;
        ApplyViewportTransform();
    }

    public void SetZoom(double zoomFactor)
    {
        _fitToWindow = false;
        _zoomFactor = Math.Clamp(zoomFactor, 0.35, 3.0);
        ApplyViewportTransform();
    }

    public void SetViewOnly(bool viewOnly)
    {
        _viewOnly = viewOnly;
        ViewOnlyChanged?.Invoke(viewOnly);
    }

    private void ApplyViewportTransform()
    {
        if (_bitmap == null) return;

        if (_edgePanMode && _detectedMonitors > 1)
        {
            double slice = 1.0 / _detectedMonitors;
            _panOffsetX = Math.Clamp(_panOffsetX, 0, 1.0 - slice);
            _screenBrush.Viewbox = new Rect(_panOffsetX, 0, slice, 1);
        }
        else if (_selectedMonitor == 0 || _detectedMonitors <= 1)
        {
            _screenBrush.Viewbox = new Rect(0, 0, 1, 1);
        }
        else
        {
            _screenBrush.Viewbox = GetMonitorViewbox(_selectedMonitor, _detectedMonitors);
        }

        if (_fitToWindow)
        {
            _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _viewport.Width = double.NaN;
            _viewport.Height = double.NaN;
            _screenBrush.Stretch = Stretch.Uniform;
        }
        else
        {
            _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            double sliceW = (_edgePanMode || _selectedMonitor > 0) && _detectedMonitors > 1
                ? _bitmap.PixelWidth / (double)_detectedMonitors
                : _bitmap.PixelWidth;
            _viewport.Width = sliceW * _zoomFactor;
            _viewport.Height = _bitmap.PixelHeight * _zoomFactor;
            _screenBrush.Stretch = Stretch.Fill;
        }
    }

    private (int x, int y) TranslateMouse(Point pos)
    {
        if (_bitmap == null || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0)
            return (0, 0);

        var vb = _screenBrush.Viewbox;
        double cropW = _bitmap.PixelWidth * vb.Width;
        double cropH = _bitmap.PixelHeight * vb.Height;

        double renderW = _viewport.ActualWidth;
        double renderH = _viewport.ActualHeight;
        double offsetX = 0, offsetY = 0;

        if (_fitToWindow)
        {
            double scale = Math.Min(_viewport.ActualWidth / cropW, _viewport.ActualHeight / cropH);
            renderW = cropW * scale;
            renderH = cropH * scale;
            offsetX = (_viewport.ActualWidth - renderW) / 2.0;
            offsetY = (_viewport.ActualHeight - renderH) / 2.0;
        }

        double normX = Math.Clamp((pos.X - offsetX) / Math.Max(1, renderW), 0, 1);
        double normY = Math.Clamp((pos.Y - offsetY) / Math.Max(1, renderH), 0, 1);

        int remoteX = (int)((vb.X + normX * vb.Width) * _bitmap.PixelWidth);
        int remoteY = (int)((vb.Y + normY * vb.Height) * _bitmap.PixelHeight);
        return (remoteX, remoteY);
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(_viewport);
        _lastMouseX = pos.X;
        if (_viewOnly || _client == null || !_client.IsConnected) return;

        // Throttle pointer move packets to ~60Hz so we don't flood TightVNC
        long now = Environment.TickCount64;
        if (now - _lastMoveTicks < 14) return;
        _lastMoveTicks = now;

        _buttonMask = GetCurrentMouseButtonMask();
        var (x, y) = TranslateMouse(pos);
        _ = _client.SendPointerEventAsync(_buttonMask, x, y);
    }

    public static byte GetCurrentMouseButtonMask()
    {
        byte mask = 0;
        if (Mouse.LeftButton == MouseButtonState.Pressed) mask |= 1;
        if (Mouse.MiddleButton == MouseButtonState.Pressed) mask |= 2;
        if (Mouse.RightButton == MouseButtonState.Pressed) mask |= 4;
        return mask;
    }

    private void OnViewportMouseDown(object sender, MouseButtonEventArgs e)
    {
        Keyboard.Focus(_viewport);
        if (_viewOnly || _client == null || !_client.IsConnected) return;
        _buttonMask |= ButtonToMask(e.ChangedButton);
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        _ = _client.SendPointerEventAsync(_buttonMask, x, y);
    }

    private void OnViewportMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewOnly || _client == null || !_client.IsConnected) return;
        _buttonMask &= (byte)~ButtonToMask(e.ChangedButton);
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        _ = _client.SendPointerEventAsync(_buttonMask, x, y);
    }

    private void OnViewportMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewOnly || _client == null || !_client.IsConnected) return;
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        byte wheelMask = (byte)(e.Delta > 0 ? 8 : 16);
        _ = _client.SendPointerEventAsync((byte)(_buttonMask | wheelMask), x, y);
        _ = _client.SendPointerEventAsync(_buttonMask, x, y);
    }

    private static byte ButtonToMask(MouseButton btn) => btn switch
    {
        MouseButton.Left => 1,
        MouseButton.Middle => 2,
        MouseButton.Right => 4,
        _ => 0
    };

    private async void OnViewportTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_viewOnly || _client == null || !_client.IsConnected || string.IsNullOrEmpty(e.Text))
            return;

        // Ignore control chars handled by PreviewKeyDown (Enter, Backspace, Tab, Esc)
        foreach (char ch in e.Text)
        {
            if (ch < 0x20 || ch == 0x7F) continue;
            uint sym = ch <= 0xFF ? (uint)ch : (0x01000000u | ch);
            await _client.SendKeyEventAsync(sym, true);
            await _client.SendKeyEventAsync(sym, false);
        }
        e.Handled = true;
    }

    private static bool IsPrintableKey(Key key)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            return false;

        return (key >= Key.A && key <= Key.Z)
            || (key >= Key.D0 && key <= Key.D9)
            || (key >= Key.NumPad0 && key <= Key.NumPad9)
            || key is Key.Space or Key.OemMinus or Key.OemPlus or Key.OemOpenBrackets
                or Key.OemCloseBrackets or Key.OemPipe or Key.OemSemicolon or Key.OemQuotes
                or Key.OemComma or Key.OemPeriod or Key.OemQuestion or Key.OemTilde
                or Key.Multiply or Key.Add or Key.Subtract or Key.Decimal or Key.Divide;
    }

    private void OnViewportKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewOnly || _client == null || !_client.IsConnected) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Let PreviewTextInput handle printable characters (respects Shift, CapsLock, layout & symbols)
        if (IsPrintableKey(key)) return;

        var sym = KeySymMapper.ToKeySym(key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (sym != 0)
        {
            _ = _client.SendKeyEventAsync(sym, true);
            e.Handled = true;
        }
    }

    private void OnViewportKeyUp(object sender, KeyEventArgs e)
    {
        if (_viewOnly || _client == null || !_client.IsConnected) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (IsPrintableKey(key)) return;

        var sym = KeySymMapper.ToKeySym(key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (sym != 0)
        {
            _ = _client.SendKeyEventAsync(sym, false);
            e.Handled = true;
        }
    }

    public void SendCtrlAltDel() => _ = _client?.SendCtrlAltDelAsync();

    public void TypeClipboard()
    {
        if (_client == null || !_client.IsConnected) return;
        try
        {
            var text = Clipboard.GetText();
            if (!string.IsNullOrEmpty(text))
                _ = _client.TypeTextAsync(text);
        }
        catch { }
    }

    public BitmapSource? CaptureScreenshot() => _bitmap?.Clone();

    public void Disconnect()
    {
        _userDisconnected = true;
        _reconnectCts?.Cancel();
        _panTimer.Stop();
        _client?.Dispose();
        _client = null;
    }

    public void Dispose() => Disconnect();
}
