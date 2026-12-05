using System.Windows;

namespace H08Multispectral;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsService = new SettingsService();
        UiText.Language = settingsService.Current.UiLanguage;
        ThemeManager.Apply(settingsService.Current.Theme);
        var loginWindow = new LoginWindow(settingsService);
        MainWindow = loginWindow;
        loginWindow.Show();
    }
}
