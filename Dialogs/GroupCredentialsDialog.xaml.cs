using System.Windows;
using RemoteDeck.Models;
using RemoteDeck.Services;
using Wpf.Ui.Controls;

namespace RemoteDeck.Dialogs;

public partial class GroupCredentialsDialog : FluentWindow
{
    public GroupConfig Result { get; }

    public GroupCredentialsDialog(GroupConfig config)
    {
        InitializeComponent();
        Result = config;
        TxtHeader.Text = $"Group: {config.Path}";
        TxtUser.Text = config.DefaultUsername;
        TxtDomain.Text = config.DefaultDomain;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        Result.DefaultUsername = TxtUser.Text.Trim();
        Result.DefaultDomain = TxtDomain.Text.Trim();
        if (!string.IsNullOrEmpty(TxtPassword.Password))
            Result.EncryptedDefaultPassword = VaultService.Encrypt(TxtPassword.Password);

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
