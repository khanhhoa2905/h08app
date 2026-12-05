using System.Windows;

namespace H08Multispectral;

public partial class MainWindow
{
    private void SwitchLanguageButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SwitchLanguageButton_Click), sender, e)) return;
        ChangeUiLanguage(_settingsService.Current.UiLanguage == "en" ? "vi" : "en");
    }

    private void ChangeUiLanguage(string language)
    {
        _settingsService.Current.UiLanguage = language == "en" ? "en" : "vi";
        ApplyLanguage(_settingsService.Current.UiLanguage);
        SaveDeviceSettings();
        SynchronizeDisplayWindows();
        SetStatusSuccess(T("Đã chuyển sang tiếng Việt.", "Switched to English."));
    }
}
