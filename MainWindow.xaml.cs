using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteDeck.Controls;
using RemoteDeck.Dialogs;
using RemoteDeck.Models;
using RemoteDeck.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using TreeViewItem = System.Windows.Controls.TreeViewItem;

namespace RemoteDeck;

public partial class MainWindow : FluentWindow
{
    private readonly StorageService _storage = new();
    private AppDataStore _store = new();
    private readonly List<SessionContainerControl> _openSessions = new();
    private SessionContainerControl? _activeSession;
    private int _splitMode; // 0 = 1x1, 1 = 2x1, 2 = 2x2
    private bool _sidebarVisible = true;
    private CancellationTokenSource? _pingCts;
    private System.Windows.Threading.DispatcherTimer? _autoPingTimer;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _forceExit;
    private Point _dragStartPoint;
    private ConnectionItem? _draggedConnection;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    private const int HOTKEY_ID = 9001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint VK_K = 0x4B;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            _autoPingTimer?.Stop();
            _pingCts?.Cancel();
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                UnregisterHotKey(hwnd, HOTKEY_ID);
            }
            catch { }
            _trayIcon?.Dispose();
            foreach (var s in _openSessions) s.Dispose();
        };
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceExit && _store.Settings.MinimizeToTray && _trayIcon != null)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void SetupTrayAndHotkey()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "RemoteDeck (Ctrl+Shift+K for Quick Connect)",
            Icon = (!string.IsNullOrEmpty(Environment.ProcessPath)
                ? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath)
                : null) ?? System.Drawing.SystemIcons.Application,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray(false);

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open RemoteDeck", null, (_, _) => RestoreFromTray(false));
        menu.Items.Add("⚡ Quick Connect (Ctrl+Shift+K)", null, (_, _) => RestoreFromTray(true));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => { _forceExit = true; Close(); });
        _trayIcon.ContextMenuStrip = menu;

        var hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
        RegisterHotKey(hwnd, HOTKEY_ID, MOD_CONTROL | MOD_SHIFT, VK_K);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            RestoreFromTray(openPalette: true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void BringToFrontFromTray() => RestoreFromTray(false);

    private void RestoreFromTray(bool openPalette)
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Topmost = true;
        Topmost = false;
        Activate();
        if (openPalette)
            OpenCommandPalette();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ApplyTheme(light: true);
        _store = _storage.Load();
        _store.Settings ??= new AppSettings();
        SetupTrayAndHotkey();
        RebuildSidebarTree();
        UpdateStatsBadge();
        RebuildDashboardCards();

        _autoPingTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _autoPingTimer.Tick += async (_, _) =>
        {
            if (_store.Settings.AutoPingEnabled && _store.Connections.Count > 0)
                await RefreshOnlineStatusAsync();
        };
        _autoPingTimer.Start();

        if (_store.Connections.Count > 0)
            _ = RefreshOnlineStatusAsync();
    }

    private void BtnToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        bool nextLight = !ThemeService.IsLight;
        ThemeService.ApplyTheme(nextLight);
        BtnToggleTheme.Content = nextLight ? "🌙" : "☀";
        RebuildSidebarTree();
        RebuildTabStrip();
        RebuildDashboardCards();
    }

    private void UpdateStatsBadge()
    {
        int total = _store.Connections.Count;
        int online = _store.Connections.Count(c => c.Status == OnlineStatus.Online);
        int vnc = _store.Connections.Count(c => c.Protocol == ProtocolType.VNC);
        int rdp = _store.Connections.Count(c => c.Protocol == ProtocolType.RDP);

        TxtStatsBadge.Text = online > 0 ? $"{online}/{total} online" : $"{total} PCs";
        StatTotalCount.Text = total.ToString();
        StatOnlineCount.Text = online.ToString();
        StatVncCount.Text = vnc.ToString();
        StatRdpCount.Text = rdp.ToString();
    }

    private void RebuildDashboardCards()
    {
        DashboardCardsPanel.Children.Clear();
        var picks = _store.Connections
            .OrderByDescending(c => c.IsFavorite)
            .ThenByDescending(c => c.LastConnected ?? DateTime.MinValue)
            .ThenByDescending(c => c.Status == OnlineStatus.Online)
            .Take(12)
            .ToList();

        foreach (var conn in picks)
        {
            var card = new Border
            {
                Width = 236,
                Margin = new Thickness(0, 0, 12, 12),
                Padding = new Thickness(14, 12, 14, 12),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 12,
                ShadowDepth = 2,
                Opacity = ThemeService.IsLight ? 0.06 : 0.25,
                Color = Colors.Black
            };

            var stack = new StackPanel();
            var topRow = new Grid();
            var badgeBg = conn.Protocol == ProtocolType.RDP
                ? Color.FromArgb(30, 99, 102, 241)
                : Color.FromArgb(30, 16, 185, 129);
            var badgeFg = conn.Protocol == ProtocolType.RDP
                ? Color.FromRgb(79, 70, 229)
                : Color.FromRgb(5, 150, 105);

            var badge = new Border
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Background = new SolidColorBrush(badgeBg),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = conn.ProtocolBadge,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(badgeFg)
                }
            };

            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Fill = new SolidColorBrush(conn.Status switch
                {
                    OnlineStatus.Online => Color.FromRgb(16, 185, 129),
                    OnlineStatus.Offline => Color.FromRgb(239, 68, 68),
                    _ => Color.FromRgb(148, 163, 184)
                })
            };

            topRow.Children.Add(badge);
            topRow.Children.Add(dot);

            var title = new TextBlock
            {
                Text = (conn.IsFavorite ? "★ " : "") + conn.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 2),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var sub = new TextBlock
            {
                Text = $"{conn.DisplayEndpoint} · {conn.GroupPath}",
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

            stack.Children.Add(topRow);
            stack.Children.Add(title);
            stack.Children.Add(sub);
            card.Child = stack;

            card.MouseLeftButtonUp += (_, _) => OpenSession(conn);
            DashboardCardsPanel.Children.Add(card);
        }
    }

    private void RebuildSidebarTree()
    {
        ConnectionsTree.Items.Clear();
        var filter = TxtSidebarFilter.Text?.Trim() ?? string.Empty;
        var favOnly = BtnFilterFav.IsChecked == true;

        var filtered = _store.Connections.Where(c =>
        {
            if (favOnly && !c.IsFavorite) return false;
            if (string.IsNullOrEmpty(filter)) return true;
            return c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || c.Host.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || c.GroupPath.Contains(filter, StringComparison.OrdinalIgnoreCase);
        }).OrderBy(c => c.Name).ToList();

        var groupNodes = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);

        TreeViewItem GetOrCreateGroupNode(string groupPath)
        {
            if (groupNodes.TryGetValue(groupPath, out var existing))
                return existing;

            var lastSlash = groupPath.LastIndexOf('\\');
            var name = lastSlash >= 0 ? groupPath[(lastSlash + 1)..] : groupPath;

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = "📁 ", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock
            {
                Text = name,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            });

            bool shouldExpand = !string.IsNullOrEmpty(filter) ||
                (_store.Settings.ExpandedGroups?.Any(g => g.Equals(groupPath, StringComparison.OrdinalIgnoreCase)) == true);

            var item = new TreeViewItem
            {
                Header = header,
                Tag = groupPath,
                IsExpanded = shouldExpand
            };

            item.Expanded += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, item) || !string.IsNullOrEmpty(TxtSidebarFilter.Text)) return;
                _store.Settings.ExpandedGroups ??= new List<string>();
                if (!_store.Settings.ExpandedGroups.Any(g => g.Equals(groupPath, StringComparison.OrdinalIgnoreCase)))
                {
                    _store.Settings.ExpandedGroups.Add(groupPath);
                    _storage.Save(_store);
                }
            };
            item.Collapsed += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, item) || !string.IsNullOrEmpty(TxtSidebarFilter.Text)) return;
                if (_store.Settings.ExpandedGroups?.RemoveAll(g => g.Equals(groupPath, StringComparison.OrdinalIgnoreCase)) > 0)
                    _storage.Save(_store);
            };

            var ctx = new ContextMenu();
            var miCreds = new System.Windows.Controls.MenuItem { Header = "🔑 Set Group Credentials..." };
            miCreds.Click += (_, _) => OpenGroupCredentialsDialog(groupPath);
            var miNewSub = new System.Windows.Controls.MenuItem { Header = "📁+ New Subfolder..." };
            miNewSub.Click += (_, _) => CreateFolderInteractive(groupPath);
            var miRename = new System.Windows.Controls.MenuItem { Header = "✏ Rename Folder..." };
            miRename.Click += (_, _) => RenameFolderInteractive(groupPath);
            var miDelGrp = new System.Windows.Controls.MenuItem { Header = "🗑 Delete Folder" };
            miDelGrp.Click += (_, _) => DeleteFolder(groupPath);
            ctx.Items.Add(miCreds);
            ctx.Items.Add(new Separator());
            ctx.Items.Add(miNewSub);
            ctx.Items.Add(miRename);
            ctx.Items.Add(miDelGrp);
            item.ContextMenu = ctx;

            groupNodes[groupPath] = item;

            if (lastSlash > 0)
            {
                var parent = GetOrCreateGroupNode(groupPath[..lastSlash]);
                parent.Items.Add(item);
            }
            else
            {
                ConnectionsTree.Items.Add(item);
            }

            return item;
        }

        // Show empty folders too when not filtering
        if (string.IsNullOrEmpty(filter) && !favOnly)
        {
            foreach (var grp in _store.Groups.OrderBy(g => g.Path))
            {
                if (!string.IsNullOrWhiteSpace(grp.Path))
                    GetOrCreateGroupNode(grp.Path);
            }
        }

        foreach (var conn in filtered)
        {
            var leaf = CreateConnectionTreeItem(conn);
            if (!string.IsNullOrWhiteSpace(conn.GroupPath))
            {
                var parent = GetOrCreateGroupNode(conn.GroupPath);
                parent.Items.Add(leaf);
            }
            else
            {
                ConnectionsTree.Items.Add(leaf);
            }
        }
    }

    private TreeViewItem CreateConnectionTreeItem(ConnectionItem conn)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };

        var dotColor = conn.Status switch
        {
            OnlineStatus.Online => Color.FromRgb(34, 197, 94),
            OnlineStatus.Offline => Color.FromRgb(239, 68, 68),
            OnlineStatus.Checking => Color.FromRgb(250, 204, 21),
            _ => Color.FromRgb(100, 116, 139)
        };
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = new SolidColorBrush(dotColor),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        conn.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionItem.Status))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    dot.Fill = new SolidColorBrush(conn.Status switch
                    {
                        OnlineStatus.Online => Color.FromRgb(34, 197, 94),
                        OnlineStatus.Offline => Color.FromRgb(239, 68, 68),
                        OnlineStatus.Checking => Color.FromRgb(250, 204, 21),
                        _ => Color.FromRgb(100, 116, 139)
                    });
                    UpdateStatsBadge();
                });
            }
        };

        var badgeBg = conn.Protocol == ProtocolType.RDP
            ? Color.FromArgb(45, 56, 189, 248)
            : Color.FromArgb(45, 52, 211, 153);
        var badgeFg = conn.Protocol == ProtocolType.RDP
            ? Color.FromRgb(56, 189, 248)
            : Color.FromRgb(52, 211, 153);

        var badge = new Border
        {
            Background = new SolidColorBrush(badgeBg),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock
            {
                Text = conn.ProtocolBadge,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(badgeFg)
            }
        };

        var nameText = new TextBlock
        {
            Text = (conn.IsFavorite ? "★ " : "") + conn.Name,
            FontSize = 12,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = string.IsNullOrWhiteSpace(conn.Notes)
                ? $"{conn.Name}\n{conn.DisplayEndpoint}"
                : $"{conn.Name}\n{conn.DisplayEndpoint}\n📝 {conn.Notes}"
        };

        panel.Children.Add(dot);
        panel.Children.Add(badge);
        panel.Children.Add(nameText);

        var item = new TreeViewItem { Header = panel, Tag = conn };

        var ctx = new ContextMenu();
        var miConnect = new System.Windows.Controls.MenuItem { Header = "⚡ Connect" };
        miConnect.Click += (_, _) => OpenSession(conn);
        var miEdit = new System.Windows.Controls.MenuItem { Header = "✏ Edit..." };
        miEdit.Click += (_, _) => EditConnection(conn);
        var miDuplicate = new System.Windows.Controls.MenuItem { Header = "📋 Duplicate..." };
        miDuplicate.Click += (_, _) => DuplicateConnection(conn);
        var miFav = new System.Windows.Controls.MenuItem { Header = conn.IsFavorite ? "☆ Remove Favorite" : "★ Add to Favorites" };
        miFav.Click += (_, _) =>
        {
            conn.IsFavorite = !conn.IsFavorite;
            _storage.Save(_store);
            RebuildSidebarTree();
        };
        var miWake = new System.Windows.Controls.MenuItem { Header = "⚡ Wake PC (WoL)" };
        miWake.Click += async (_, _) => await WakeConnectionAsync(conn);
        var miDel = new System.Windows.Controls.MenuItem { Header = "🗑 Delete" };
        miDel.Click += (_, _) =>
        {
            _store.Connections.Remove(conn);
            _storage.Save(_store);
            RebuildSidebarTree();
            UpdateStatsBadge();
        };
        ctx.Items.Add(miConnect);
        ctx.Items.Add(miEdit);
        ctx.Items.Add(miDuplicate);
        ctx.Items.Add(miFav);
        ctx.Items.Add(miWake);
        ctx.Items.Add(new Separator());
        ctx.Items.Add(miDel);
        item.ContextMenu = ctx;

        return item;
    }

    private void ConnectionsTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _draggedConnection = FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject)?.Tag as ConnectionItem;
    }

    private void ConnectionsTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedConnection == null) return;
        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) > 6 || Math.Abs(diff.Y) > 6)
        {
            var conn = _draggedConnection;
            _draggedConnection = null;
            DragDrop.DoDragDrop(ConnectionsTree, new DataObject(typeof(ConnectionItem), conn), DragDropEffects.Move);
        }
    }

    private void ConnectionsTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(ConnectionItem)))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void ConnectionsTree_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ConnectionItem))) return;
        var conn = (ConnectionItem)e.Data.GetData(typeof(ConnectionItem));
        var targetItem = FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject);

        string targetGroup = string.Empty;
        if (targetItem?.Tag is string grpPath)
            targetGroup = grpPath;
        else if (targetItem?.Tag is ConnectionItem targetConn)
            targetGroup = targetConn.GroupPath;

        if (!conn.GroupPath.Equals(targetGroup, StringComparison.OrdinalIgnoreCase))
        {
            conn.GroupPath = targetGroup;
            _storage.Save(_store);
            RebuildSidebarTree();
            RebuildDashboardCards();
        }
        e.Handled = true;
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T found) return found;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private void BtnNewFolder_Click(object sender, RoutedEventArgs e) => CreateFolderInteractive(null);

    private void CreateFolderInteractive(string? parentPath)
    {
        var prompt = string.IsNullOrEmpty(parentPath)
            ? "Enter new folder name (e.g. VNC\\NEW_TEAM):"
            : $"Enter subfolder name inside '{parentPath}':";
        var input = Microsoft.VisualBasic.Interaction.InputBox(prompt, "New Folder", "");
        if (string.IsNullOrWhiteSpace(input)) return;

        var fullPath = string.IsNullOrEmpty(parentPath)
            ? input.Trim()
            : $"{parentPath}\\{input.Trim()}";

        if (!_store.Groups.Any(g => g.Path.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            _store.Groups.Add(new GroupConfig { Path = fullPath });
            _store.Settings.ExpandedGroups ??= new List<string>();
            if (!string.IsNullOrEmpty(parentPath) && !_store.Settings.ExpandedGroups.Contains(parentPath, StringComparer.OrdinalIgnoreCase))
                _store.Settings.ExpandedGroups.Add(parentPath);
            _storage.Save(_store);
            RebuildSidebarTree();
        }
    }

    private void RenameFolderInteractive(string oldPath)
    {
        var lastSlash = oldPath.LastIndexOf('\\');
        var parent = lastSlash > 0 ? oldPath[..lastSlash] : string.Empty;
        var currentName = lastSlash >= 0 ? oldPath[(lastSlash + 1)..] : oldPath;

        var newName = Microsoft.VisualBasic.Interaction.InputBox($"Rename folder '{currentName}' to:", "Rename Folder", currentName);
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim().Equals(currentName, StringComparison.OrdinalIgnoreCase))
            return;

        var newPath = string.IsNullOrEmpty(parent) ? newName.Trim() : $"{parent}\\{newName.Trim()}";
        var oldPrefix = oldPath + "\\";

        foreach (var grp in _store.Groups)
        {
            if (grp.Path.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
                grp.Path = newPath;
            else if (grp.Path.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                grp.Path = newPath + grp.Path[oldPath.Length..];
        }

        foreach (var conn in _store.Connections)
        {
            if (conn.GroupPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
                conn.GroupPath = newPath;
            else if (conn.GroupPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                conn.GroupPath = newPath + conn.GroupPath[oldPath.Length..];
        }

        _storage.Save(_store);
        RebuildSidebarTree();
        RebuildDashboardCards();
    }

    private void DeleteFolder(string folderPath)
    {
        var res = System.Windows.MessageBox.Show(
            $"Delete folder '{folderPath}'? Connections inside will be moved to root (not deleted).",
            "Delete Folder", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        if (res != System.Windows.MessageBoxResult.Yes) return;

        var prefix = folderPath + "\\";
        _store.Groups.RemoveAll(g => g.Path.Equals(folderPath, StringComparison.OrdinalIgnoreCase) || g.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        foreach (var conn in _store.Connections)
        {
            if (conn.GroupPath.Equals(folderPath, StringComparison.OrdinalIgnoreCase) || conn.GroupPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                conn.GroupPath = string.Empty;
        }
        _storage.Save(_store);
        RebuildSidebarTree();
    }

    private void ConnectionsTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ConnectionsTree.SelectedItem is TreeViewItem tvi && tvi.Tag is ConnectionItem conn)
        {
            OpenSession(conn);
            e.Handled = true;
        }
    }

    private void OpenSession(ConnectionItem conn)
    {
        var existing = _openSessions.FirstOrDefault(s => s.Connection.Id == conn.Id);
        if (existing != null)
        {
            ActivateSession(existing);
            return;
        }

        var (user, domain, pass) = StorageService.ResolveCredentials(conn, _store.Groups);
        conn.LastConnected = DateTime.Now;
        _storage.Save(_store);

        var session = new SessionContainerControl(conn, user, domain, pass, _store.Settings);
        session.DetachRequested += DetachSessionToWindow;
        session.SaveQuickConnectRequested += SaveQuickConnectItem;
        session.ConnectionSettingsChanged += () => _storage.Save(_store);
        _openSessions.Add(session);
        ActivateSession(session);
    }

    private void SaveQuickConnectItem(ConnectionItem quickConn)
    {
        var copy = new ConnectionItem
        {
            Name = quickConn.Host,
            Host = quickConn.Host,
            Port = quickConn.Port,
            Protocol = quickConn.Protocol,
            GroupPath = quickConn.GroupPath,
            ViewOnly = quickConn.ViewOnly
        };
        var dlg = new ConnectionDialog(copy, _store.Groups.Select(g => g.Path)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Connections.Add(dlg.Result);
            if (!string.IsNullOrWhiteSpace(dlg.Result.GroupPath) &&
                !_store.Groups.Any(g => g.Path.Equals(dlg.Result.GroupPath, StringComparison.OrdinalIgnoreCase)))
            {
                _store.Groups.Add(new GroupConfig { Path = dlg.Result.GroupPath });
            }
            _storage.Save(_store);
            RebuildSidebarTree();
            UpdateStatsBadge();
            RebuildDashboardCards();
        }
    }

    private async Task WakeConnectionAsync(ConnectionItem conn)
    {
        if (string.IsNullOrWhiteSpace(conn.MacAddress))
        {
            System.Windows.MessageBox.Show(
                "No MAC Address saved for this PC. Opening Edit so you can enter it once for Wake-on-LAN.",
                "Wake-on-LAN", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            EditConnection(conn);
            return;
        }
        try
        {
            await WolService.SendMagicPacketAsync(conn.MacAddress);
            System.Windows.MessageBox.Show(
                $"Wake-on-LAN Magic Packet sent to {conn.Name} ({conn.MacAddress})!",
                "Wake-on-LAN", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"WoL failed: {ex.Message}", "Wake-on-LAN",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void ActivateSession(SessionContainerControl session)
    {
        _activeSession = session;
        WelcomePanel.Visibility = Visibility.Collapsed;
        TabStripBorder.Visibility = Visibility.Visible;
        SessionWorkspaceGrid.Visibility = Visibility.Visible;
        RebuildTabStrip();
        RebuildWorkspaceLayout();
    }

    private void CloseSession(SessionContainerControl session)
    {
        _openSessions.Remove(session);
        session.Dispose();

        if (_activeSession == session)
            _activeSession = _openSessions.LastOrDefault();

        if (_openSessions.Count == 0)
        {
            WelcomePanel.Visibility = Visibility.Visible;
            TabStripBorder.Visibility = Visibility.Collapsed;
            SessionWorkspaceGrid.Visibility = Visibility.Collapsed;
            SessionWorkspaceGrid.Children.Clear();
        }
        else
        {
            RebuildTabStrip();
            RebuildWorkspaceLayout();
        }
    }

    private void DetachSessionToWindow(SessionContainerControl session)
    {
        _openSessions.Remove(session);
        if (_activeSession == session)
            _activeSession = _openSessions.LastOrDefault();

        SessionWorkspaceGrid.Children.Remove(session);
        RebuildTabStrip();
        RebuildWorkspaceLayout();

        if (_openSessions.Count == 0)
        {
            WelcomePanel.Visibility = Visibility.Visible;
            TabStripBorder.Visibility = Visibility.Collapsed;
            SessionWorkspaceGrid.Visibility = Visibility.Collapsed;
        }

        var win = new FluentWindow
        {
            Title = $"{session.Connection.Name} ({session.Connection.DisplayEndpoint}) - RemoteDeck",
            Width = 1280,
            Height = 760,
            WindowBackdropType = WindowBackdropType.Mica,
            Content = session
        };
        win.Closed += (_, _) => session.Dispose();
        win.Show();
    }

    private void RebuildTabStrip()
    {
        TabStripPanel.Children.Clear();
        foreach (var s in _openSessions)
        {
            bool isActive = s == _activeSession;
            var tabBorder = new Border
            {
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Padding = new Thickness(12, 6, 8, 6),
                Margin = new Thickness(0, 0, 4, 0),
                Background = (Brush)FindResource(isActive ? "TabActiveBgBrush" : "TabInactiveBgBrush"),
                BorderBrush = isActive
                    ? new SolidColorBrush(Color.FromRgb(37, 99, 235))
                    : (Brush)FindResource("BorderSubtleBrush"),
                BorderThickness = isActive ? new Thickness(1, 2, 1, 0) : new Thickness(1, 1, 1, 0),
                Cursor = Cursors.Hand
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = s.Connection.Name,
                Foreground = (Brush)FindResource(isActive ? "TextPrimaryBrush" : "TextSecondaryBrush"),
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            var closeBtn = new Button
            {
                Content = "×",
                FontSize = 13,
                Padding = new Thickness(4, 0, 4, 1),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Cursor = Cursors.Hand
            };
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                CloseSession(s);
            };
            row.Children.Add(closeBtn);

            tabBorder.Child = row;
            tabBorder.MouseLeftButtonUp += (_, _) => ActivateSession(s);
            tabBorder.MouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    CloseSession(s);
                }
            };
            TabStripPanel.Children.Add(tabBorder);
        }
    }

    private void RebuildWorkspaceLayout()
    {
        SessionWorkspaceGrid.Children.Clear();
        SessionWorkspaceGrid.RowDefinitions.Clear();
        SessionWorkspaceGrid.ColumnDefinitions.Clear();

        if (_openSessions.Count == 0) return;

        if (_splitMode == 0 || _openSessions.Count == 1)
        {
            var target = _activeSession ?? _openSessions[0];
            SessionWorkspaceGrid.Children.Add(target);
            return;
        }

        if (_splitMode == 1) // 2x1 Side by Side
        {
            SessionWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition());
            SessionWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var list = _openSessions.Take(2).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                Grid.SetColumn(list[i], i);
                SessionWorkspaceGrid.Children.Add(list[i]);
            }
        }
        else // 2x2 Grid
        {
            SessionWorkspaceGrid.RowDefinitions.Add(new RowDefinition());
            SessionWorkspaceGrid.RowDefinitions.Add(new RowDefinition());
            SessionWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition());
            SessionWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var list = _openSessions.Take(4).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                Grid.SetRow(list[i], i / 2);
                Grid.SetColumn(list[i], i % 2);
                SessionWorkspaceGrid.Children.Add(list[i]);
            }
        }
    }

    private void BtnSplitMode_Click(object sender, RoutedEventArgs e)
    {
        _splitMode = (_splitMode + 1) % 3;
        BtnSplitMode.Content = _splitMode switch { 0 => "1×1", 1 => "2×1", _ => "2×2" };
        RebuildWorkspaceLayout();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
        else if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarVisible = !_sidebarVisible;
        SidebarColumn.Width = _sidebarVisible ? new GridLength(280) : new GridLength(0);
    }

    private async void BtnImportRdm_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Remote Desktop Manager (.rdm) Export",
            Filter = "RDM Export (*.rdm;*.xml)|*.rdm;*.xml|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog() != true) return;

        try
        {
            var result = RdmImporter.ImportFromFile(dlg.FileName);
            int added = 0;
            var existingIds = _store.Connections.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var conn in result.Connections)
            {
                if (existingIds.Add(conn.Id))
                {
                    _store.Connections.Add(conn);
                    added++;
                }
            }

            foreach (var gp in result.GroupPaths)
            {
                if (!_store.Groups.Any(g => g.Path.Equals(gp, StringComparison.OrdinalIgnoreCase)))
                    _store.Groups.Add(new GroupConfig { Path = gp });
            }

            _storage.Save(_store);
            RebuildSidebarTree();
            UpdateStatsBadge();

            System.Windows.MessageBox.Show(
                $"Imported {added} connections across {result.GroupPaths.Count} groups!\n\nTip: Right-click any group (like 'VNC') to set a shared password for all PCs inside it.",
                "Import Complete",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);

            await RefreshOnlineStatusAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Import failed: {ex.Message}", "Error",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void BtnAddConnection_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ConnectionDialog(null, _store.Groups.Select(g => g.Path)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Connections.Add(dlg.Result);
            _storage.Save(_store);
            RebuildSidebarTree();
            UpdateStatsBadge();
            RebuildDashboardCards();
        }
    }

    private void DuplicateConnection(ConnectionItem source)
    {
        var clone = new ConnectionItem
        {
            Id = Guid.NewGuid().ToString(),
            Name = $"{source.Name} (Copy)",
            Host = source.Host,
            Port = source.Port,
            Protocol = source.Protocol,
            GroupPath = source.GroupPath,
            Username = source.Username,
            Domain = source.Domain,
            EncryptedPassword = source.EncryptedPassword,
            ViewOnly = source.ViewOnly,
            IsFavorite = source.IsFavorite,
            Notes = source.Notes,
            MonitorCountOverride = source.MonitorCountOverride,
            MonitorSplitRatio = source.MonitorSplitRatio
        };

        var dlg = new ConnectionDialog(clone, _store.Groups.Select(g => g.Path)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Connections.Add(dlg.Result);
            if (!string.IsNullOrWhiteSpace(dlg.Result.GroupPath) &&
                !_store.Groups.Any(g => g.Path.Equals(dlg.Result.GroupPath, StringComparison.OrdinalIgnoreCase)))
            {
                _store.Groups.Add(new GroupConfig { Path = dlg.Result.GroupPath });
            }
            _storage.Save(_store);
            RebuildSidebarTree();
            UpdateStatsBadge();
            RebuildDashboardCards();
        }
    }

    private void EditConnection(ConnectionItem conn)
    {
        var dlg = new ConnectionDialog(conn, _store.Groups.Select(g => g.Path)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _storage.Save(_store);
            RebuildSidebarTree();
            RebuildDashboardCards();
        }
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog(_store.Settings) { Owner = this };
        dlg.ExportBackupRequested += ExportBackup;
        dlg.RestoreBackupRequested += RestoreBackup;
        if (dlg.ShowDialog() == true)
        {
            _storage.Save(_store);
        }
    }

    private void ExportBackup()
    {
        var sfd = new SaveFileDialog
        {
            Title = "Export RemoteDeck Backup",
            Filter = "RemoteDeck Backup (*.rdeck.json)|*.rdeck.json",
            FileName = $"RemoteDeck_Backup_{DateTime.Now:yyyyMMdd}.rdeck.json"
        };
        if (sfd.ShowDialog() != true) return;
        var json = JsonSerializer.Serialize(_store, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(sfd.FileName, json);
        System.Windows.MessageBox.Show("Backup exported successfully!", "Export Backup",
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    private void RestoreBackup()
    {
        var ofd = new OpenFileDialog
        {
            Title = "Restore RemoteDeck Backup",
            Filter = "RemoteDeck Backup (*.rdeck.json;*.json)|*.rdeck.json;*.json"
        };
        if (ofd.ShowDialog() != true) return;
        try
        {
            var json = File.ReadAllText(ofd.FileName);
            var restored = JsonSerializer.Deserialize<AppDataStore>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (restored != null)
            {
                _store = restored;
                _store.Settings ??= new AppSettings();
                _storage.Save(_store);
                RebuildSidebarTree();
                UpdateStatsBadge();
                RebuildDashboardCards();
                System.Windows.MessageBox.Show($"Restored {_store.Connections.Count} connections!", "Restore Complete",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Restore failed: {ex.Message}", "Error",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void OpenGroupCredentialsDialog(string groupPath)
    {
        var grp = _store.Groups.FirstOrDefault(g => g.Path.Equals(groupPath, StringComparison.OrdinalIgnoreCase));
        if (grp == null)
        {
            grp = new GroupConfig { Path = groupPath };
            _store.Groups.Add(grp);
        }

        var dlg = new GroupCredentialsDialog(grp) { Owner = this };
        if (dlg.ShowDialog() == true)
            _storage.Save(_store);
    }

    private async void BtnRefreshPing_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshOnlineStatusAsync();
        }
        catch { }
    }

    private async Task RefreshOnlineStatusAsync()
    {
        _pingCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pingCts = cts;
        try
        {
            await PingService.CheckAllAsync(_store.Connections, cts.Token);
            if (!cts.Token.IsCancellationRequested)
            {
                UpdateStatsBadge();
                RebuildDashboardCards();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void TxtSidebarFilter_TextChanged(object sender, TextChangedEventArgs e) => RebuildSidebarTree();
    private void FilterFav_Changed(object sender, RoutedEventArgs e) => RebuildSidebarTree();

    // --- Ctrl+K Command Palette ---
    private void MainWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            OpenCommandPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!_sidebarVisible)
            {
                _sidebarVisible = true;
                SidebarColumn.Width = new GridLength(290);
            }
            TxtSidebarFilter.Focus();
            TxtSidebarFilter.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && CommandPaletteOverlay.Visibility == Visibility.Visible)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void QuickSearchBar_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void QuickSearchBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // Prevent TitleBar DragMove from swallowing the click in windowed mode!
        OpenCommandPalette();
    }

    private void OpenCommandPalette()
    {
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        TxtPaletteSearch.Text = string.Empty;
        UpdatePaletteResults();
        TxtPaletteSearch.Focus();
    }

    private void UpdatePaletteResults()
    {
        var q = TxtPaletteSearch.Text?.Trim() ?? string.Empty;
        var matches = _store.Connections
            .Where(c => string.IsNullOrEmpty(q)
                || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Host.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.GroupPath.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Status == OnlineStatus.Online)
            .ThenBy(c => c.Name)
            .Take(25)
            .ToList();

        // Allow ad-hoc Quick Connect to any IP/hostname not in the list (supports optional :port)
        if (!string.IsNullOrWhiteSpace(q) && !q.Contains(' '))
        {
            string host = q;
            int? customPort = null;
            int colon = q.LastIndexOf(':');
            if (colon > 0 && int.TryParse(q[(colon + 1)..], out var parsedPort) && parsedPort > 0)
            {
                host = q[..colon];
                customPort = parsedPort;
            }

            if (!matches.Any(m => m.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
            {
                matches.Add(new ConnectionItem
                {
                    Id = $"quick-vnc-{host}-{customPort ?? 5900}",
                    Name = $"⚡ Quick VNC → {host}",
                    Host = host,
                    Port = customPort ?? 5900,
                    Protocol = ProtocolType.VNC,
                    GroupPath = "VNC", // inherits VNC group password automatically
                    ViewOnly = true
                });
                matches.Add(new ConnectionItem
                {
                    Id = $"quick-rdp-{host}-{customPort ?? 3389}",
                    Name = $"⚡ Quick RDP → {host}",
                    Host = host,
                    Port = customPort ?? 3389,
                    Protocol = ProtocolType.RDP,
                    GroupPath = "RDC" // inherits RDC group credentials automatically
                });
            }
        }

        PaletteResultsList.ItemsSource = matches;
        if (matches.Count > 0)
            PaletteResultsList.SelectedIndex = 0;
    }

    private void TxtPaletteSearch_TextChanged(object sender, TextChangedEventArgs e) => UpdatePaletteResults();

    private void TxtPaletteSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && PaletteResultsList.Items.Count > 0)
        {
            PaletteResultsList.SelectedIndex = Math.Min(PaletteResultsList.Items.Count - 1, PaletteResultsList.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && PaletteResultsList.Items.Count > 0)
        {
            PaletteResultsList.SelectedIndex = Math.Max(0, PaletteResultsList.SelectedIndex - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && PaletteResultsList.SelectedItem is ConnectionItem conn)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            OpenSession(conn);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void PaletteResultsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PaletteResultsList.SelectedItem is ConnectionItem conn)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            OpenSession(conn);
        }
    }

    private void CommandPaletteOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        CommandPaletteOverlay.Visibility = Visibility.Collapsed;
    }

    private void CommandPaletteCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
