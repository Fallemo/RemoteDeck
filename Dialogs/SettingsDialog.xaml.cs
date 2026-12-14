using System.Windows;
using RemoteDeck.Models;
using Wpf.Ui.Controls;

namespace RemoteDeck.Dialogs;

public partial class SettingsDialog : FluentWindow
{
    public AppSettings Settings { get; }
    public event Action? ExportBackupRequested;
    public event Action? RestoreBackupRequested;

    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();
        Settings = settings;

        var screens = System.Windows.Forms.Screen.AllScreens
            .OrderBy(s => s.Bounds.Left)
            .ToArray();

        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var label = $"Monitor {i + 1} ({s.Bounds.Width}×{s.Bounds.Height})" + (s.Primary ? " ★" : "");
            CmbMon1.Items.Add(label);
            CmbMon2.Items.Add(label);
        }

        if (screens.Length > 0)
        {
            CmbMon1.SelectedIndex = Math.Clamp(settings.DualMonitorIndex1, 0, screens.Length - 1);
            CmbMon2.SelectedIndex = Math.Clamp(settings.DualMonitorIndex2, 0, screens.Length - 1);
        }

        ChkAutoReconnect.IsChecked = settings.AutoReconnect;
        ChkAutoPing.IsChecked = settings.AutoPingEnabled;
        ChkMinimizeTray.IsChecked = settings.MinimizeToTray;
    }

    private void BtnExportBackup_Click(object sender, RoutedEventArgs e) => ExportBackupRequested?.Invoke();
    private void BtnRestoreBackup_Click(object sender, RoutedEventArgs e) => RestoreBackupRequested?.Invoke();

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (CmbMon1.SelectedIndex >= 0) Settings.DualMonitorIndex1 = CmbMon1.SelectedIndex;
        if (CmbMon2.SelectedIndex >= 0) Settings.DualMonitorIndex2 = CmbMon2.SelectedIndex;
        Settings.AutoReconnect = ChkAutoReconnect.IsChecked == true;
        Settings.AutoPingEnabled = ChkAutoPing.IsChecked == true;
        Settings.MinimizeToTray = ChkMinimizeTray.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
