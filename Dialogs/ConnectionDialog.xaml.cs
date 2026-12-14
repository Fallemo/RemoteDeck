using System.Windows;
using System.Windows.Controls;
using RemoteDeck.Models;
using RemoteDeck.Services;
using Wpf.Ui.Controls;

namespace RemoteDeck.Dialogs;

public partial class ConnectionDialog : FluentWindow
{
    public ConnectionItem Result { get; }

    public ConnectionDialog(ConnectionItem? existing = null, IEnumerable<string>? groupPaths = null)
    {
        InitializeComponent();
        Result = existing ?? new ConnectionItem { Protocol = ProtocolType.VNC, Port = 5900 };

        if (groupPaths != null)
        {
            foreach (var g in groupPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
                CmbGroup.Items.Add(g);
        }

        TxtName.Text = Result.Name;
        TxtHost.Text = Result.Host;
        TxtPort.Text = Result.Port.ToString();
        CmbProtocol.SelectedIndex = Result.Protocol == ProtocolType.VNC ? 0 : 1;
        CmbGroup.Text = Result.GroupPath;
        TxtUser.Text = Result.Username;
        TxtDomain.Text = Result.Domain;
        TxtMac.Text = Result.MacAddress;
        TxtNotes.Text = Result.Notes;
        ChkViewOnly.IsChecked = Result.ViewOnly;
        ChkFavorite.IsChecked = Result.IsFavorite;
    }

    private void CmbProtocol_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (CmbProtocol.SelectedIndex == 0 && TxtPort.Text == "3389")
            TxtPort.Text = "5900";
        else if (CmbProtocol.SelectedIndex == 1 && TxtPort.Text == "5900")
            TxtPort.Text = "3389";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtName.Text) || string.IsNullOrWhiteSpace(TxtHost.Text))
            return;

        Result.Name = TxtName.Text.Trim();
        Result.Host = TxtHost.Text.Trim();
        Result.Protocol = CmbProtocol.SelectedIndex == 0 ? ProtocolType.VNC : ProtocolType.RDP;
        Result.Port = int.TryParse(TxtPort.Text, out var p) && p > 0 ? p : (Result.Protocol == ProtocolType.VNC ? 5900 : 3389);
        Result.GroupPath = CmbGroup.Text?.Trim() ?? string.Empty;
        Result.Username = TxtUser.Text.Trim();
        Result.Domain = TxtDomain.Text.Trim();
        Result.MacAddress = TxtMac.Text.Trim();
        Result.Notes = TxtNotes.Text.Trim();
        Result.ViewOnly = ChkViewOnly.IsChecked == true;
        Result.IsFavorite = ChkFavorite.IsChecked == true;

        if (!string.IsNullOrEmpty(TxtPassword.Password))
            Result.EncryptedPassword = VaultService.Encrypt(TxtPassword.Password);

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
