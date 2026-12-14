using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using RemoteDeck.Services;

namespace RemoteDeck.Controls;

/// <summary>
/// Fullscreen mirror window for a specific remote monitor (1, 2, or 3) sharing an existing
/// VncClient + WriteableBitmap with zero extra network traffic.
/// </summary>
public class VncMonitorMirrorWindow : Window
{
    private readonly VncSessionControl _source;
    private readonly int _monitorIndex; // 1..N
    private readonly int _totalMonitors;
    private readonly ContentControl _viewport;
    private readonly ImageBrush _brush;
    private long _lastMoveTicks;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_SHOWWINDOW = 0x0040;

    public event Action? ExitDualRequested;

    public VncMonitorMirrorWindow(
        VncSessionControl source,
        string title,
        int monitorIndex,
        int totalMonitors,
        System.Drawing.Rectangle targetScreenBounds)
    {
        _source = source;
        _monitorIndex = monitorIndex;
        _totalMonitors = Math.Max(1, totalMonitors);

        Title = $"{title} - Monitor {monitorIndex}";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(12, 14, 18));
        Topmost = false;

        // Snap pixel-perfect to the target physical monitor via Win32 SetWindowPos (immune to mixed DPI scaling!)
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, IntPtr.Zero,
                targetScreenBounds.Left, targetScreenBounds.Top,
                targetScreenBounds.Width, targetScreenBounds.Height,
                SWP_NOZORDER | SWP_SHOWWINDOW);
        };
        Loaded += (_, _) => Keyboard.Focus(_viewport);

        _brush = new ImageBrush(_source.ActiveBitmap)
        {
            Stretch = Stretch.Uniform,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = _source.GetMonitorViewbox(_monitorIndex, _totalMonitors)
        };
        RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.Linear);

        _source.SplitRatioChanged += _ => Dispatcher.BeginInvoke(() =>
        {
            _brush.Viewbox = _source.GetMonitorViewbox(_monitorIndex, _totalMonitors);
        });

        _viewport = new ContentControl
        {
            Focusable = true,
            IsTabStop = true,
            FocusVisualStyle = null,
            Content = new Border { Background = _brush }
        };

        _viewport.MouseEnter += (_, _) => Keyboard.Focus(_viewport);
        _viewport.MouseMove += OnMouseMove;
        _viewport.MouseDown += OnMouseDown;
        _viewport.MouseUp += OnMouseUp;
        _viewport.MouseWheel += OnMouseWheel;
        _viewport.PreviewKeyDown += OnKeyDown;
        _viewport.PreviewKeyUp += OnKeyUp;
        _viewport.PreviewTextInput += OnTextInput;

        // Small auto-hide top pill to exit Dual Fullscreen
        var pill = new Border
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(215, 22, 26, 34)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Opacity = 0.25
        };
        pill.MouseEnter += (_, _) => pill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
        pill.MouseLeave += (_, _) => pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, TimeSpan.FromMilliseconds(220)));

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = $"{title} · Mon {monitorIndex}  ",
            Foreground = Brushes.White,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        });

        var viewBtn = new Button
        {
            Content = _source.IsViewOnly ? "👁 View" : "🖱 Control",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 11,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(_source.IsViewOnly
                ? Color.FromArgb(140, 234, 179, 8)
                : Color.FromArgb(140, 34, 197, 94)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        viewBtn.Click += (_, _) => _source.SetViewOnly(!_source.IsViewOnly);
        _source.ViewOnlyChanged += isVo => Dispatcher.BeginInvoke(() =>
        {
            viewBtn.Content = isVo ? "👁 View" : "🖱 Control";
            viewBtn.Background = new SolidColorBrush(isVo
                ? Color.FromArgb(140, 234, 179, 8)
                : Color.FromArgb(140, 34, 197, 94));
        });
        row.Children.Add(viewBtn);

        var cadBtn = new Button
        {
            Content = "CAD",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 11,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Send Ctrl+Alt+Del"
        };
        cadBtn.Click += (_, _) => _source.SendCtrlAltDel();
        row.Children.Add(cadBtn);

        var typeBtn = new Button
        {
            Content = "📋 Type",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 11,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Type Clipboard as Keystrokes"
        };
        typeBtn.Click += (_, _) => _source.TypeClipboard();
        row.Children.Add(typeBtn);

        if (_totalMonitors == 2)
        {
            var splitLeft = new Button
            {
                Content = "◀|",
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 2, 0),
                FontSize = 10.5,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Move monitor split line left (for mixed-resolution monitors)"
            };
            splitLeft.Click += (_, _) => _source.SetSplitRatio(_source.SplitRatio - 0.02);

            var splitRight = new Button
            {
                Content = "|▶",
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 5, 0),
                FontSize = 10.5,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Move monitor split line right (for mixed-resolution monitors)"
            };
            splitRight.Click += (_, _) => _source.SetSplitRatio(_source.SplitRatio + 0.02);

            row.Children.Add(splitLeft);
            row.Children.Add(splitRight);
        }

        var exitBtn = new Button
        {
            Content = "✕ Exit Dual FS",
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        exitBtn.Click += (_, _) => ExitDualRequested?.Invoke();
        row.Children.Add(exitBtn);
        pill.Child = row;

        var grid = new Grid();
        grid.Children.Add(_viewport);
        grid.Children.Add(pill);
        Content = grid;
    }

    private (int x, int y) TranslateMouse(Point pos)
    {
        var bmp = _source.ActiveBitmap;
        if (bmp == null || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0)
            return (0, 0);

        var vb = _brush.Viewbox;
        double cropW = bmp.PixelWidth * vb.Width;
        double cropH = bmp.PixelHeight * vb.Height;
        double scale = Math.Min(_viewport.ActualWidth / cropW, _viewport.ActualHeight / cropH);
        double renderW = cropW * scale;
        double renderH = cropH * scale;
        double offsetX = (_viewport.ActualWidth - renderW) / 2.0;
        double offsetY = (_viewport.ActualHeight - renderH) / 2.0;

        double normX = Math.Clamp((pos.X - offsetX) / Math.Max(1, renderW), 0, 1);
        double normY = Math.Clamp((pos.Y - offsetY) / Math.Max(1, renderH), 0, 1);

        int remoteX = (int)((vb.X + normX * vb.Width) * bmp.PixelWidth);
        int remoteY = (int)((vb.Y + normY * vb.Height) * bmp.PixelHeight);
        return (remoteX, remoteY);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        long now = Environment.TickCount64;
        if (now - _lastMoveTicks < 14) return;
        _lastMoveTicks = now;

        // Read actual live mouse button state so dragging a window across monitors NEVER drops!
        byte mask = VncSessionControl.GetCurrentMouseButtonMask();
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        _ = client.SendPointerEventAsync(mask, x, y);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        Keyboard.Focus(_viewport);
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        byte mask = (byte)(VncSessionControl.GetCurrentMouseButtonMask() | ButtonToMask(e.ChangedButton));
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        _ = client.SendPointerEventAsync(mask, x, y);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        byte mask = (byte)(VncSessionControl.GetCurrentMouseButtonMask() & ~ButtonToMask(e.ChangedButton));
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        _ = client.SendPointerEventAsync(mask, x, y);
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        var (x, y) = TranslateMouse(e.GetPosition(_viewport));
        byte cur = VncSessionControl.GetCurrentMouseButtonMask();
        byte wheelMask = (byte)(e.Delta > 0 ? 8 : 16);
        _ = client.SendPointerEventAsync((byte)(cur | wheelMask), x, y);
        _ = client.SendPointerEventAsync(cur, x, y);
    }

    private static byte ButtonToMask(MouseButton btn) => btn switch
    {
        MouseButton.Left => 1,
        MouseButton.Middle => 2,
        MouseButton.Right => 4,
        _ => 0
    };

    private async void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client || string.IsNullOrEmpty(e.Text))
            return;
        foreach (char ch in e.Text)
        {
            if (ch < 0x20 || ch == 0x7F) continue;
            uint sym = ch <= 0xFF ? (uint)ch : (0x01000000u | ch);
            await client.SendKeyEventAsync(sym, true);
            await client.SendKeyEventAsync(sym, false);
        }
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) &&
            ((key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) || key == Key.Space))
            return;
        var sym = KeySymMapper.ToKeySym(key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (sym != 0) { _ = client.SendKeyEventAsync(sym, true); e.Handled = true; }
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (_source.IsViewOnly || _source.ActiveClient is not { IsConnected: true } client) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) &&
            ((key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) || key == Key.Space))
            return;
        var sym = KeySymMapper.ToKeySym(key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (sym != 0) { _ = client.SendKeyEventAsync(sym, false); e.Handled = true; }
    }
}
