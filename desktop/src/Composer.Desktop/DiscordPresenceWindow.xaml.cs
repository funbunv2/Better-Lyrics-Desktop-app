using System.Windows;

namespace Composer.Desktop;

public partial class DiscordPresenceWindow : Window
{
    internal DiscordPresenceWindow(DiscordPresenceSettings settings)
    {
        InitializeComponent();
        Settings = settings;
        PresenceEnabled.IsChecked = settings.Enabled;
        ShareTitle.IsChecked = settings.ShowSongTitle;
        ShareArtwork.IsChecked = settings.ShowArtwork;
        SecondaryLine.SelectedValue = settings.SecondaryLine.ToString();
        ApplicationId.Text = settings.ApplicationId;
    }

    internal DiscordPresenceSettings Settings { get; private set; }

    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        var enabled = PresenceEnabled.IsChecked == true;
        var applicationId = enabled ? ApplicationId.Text.Trim() : Settings.ApplicationId;
        if (!DiscordPresenceSettings.IsApplicationId(applicationId))
        {
            ValidationMessage.Text = "Enter the numeric Application ID from the Discord Developer Portal.";
            ApplicationId.Focus();
            return;
        }

        var extra = Enum.TryParse<DiscordSecondaryLine>(SecondaryLine.SelectedValue as string, out var selected)
            ? selected : DiscordSecondaryLine.Activity;
        var updated = new DiscordPresenceSettings(applicationId, enabled, ShareTitle.IsChecked == true, extra,
            ShareArtwork.IsChecked == true);
        try
        {
            updated.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ValidationMessage.Text = "Composer could not save these settings. " + error.Message;
            return;
        }
        Settings = updated;
        DialogResult = true;
    }
}
