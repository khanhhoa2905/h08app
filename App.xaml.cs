using System.Windows;
using System.Windows.Input;

namespace H08Multispectral;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsService = new SettingsService();
        AuthService.EnsureDefaultAccounts(settingsService.Current);
        settingsService.Save();

        UiText.Language = settingsService.Current.UiLanguage;
        ThemeManager.Apply(settingsService.Current.Theme);

        var bypassAutoLogin = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (settingsService.Current.AutoLoginOperator && !bypassAutoLogin)
        {
            var mainWindow = new MainWindow(settingsService, "operator");
            MainWindow = mainWindow;
            mainWindow.Show();
            return;
        }

        var loginWindow = new LoginWindow(settingsService);
        MainWindow = loginWindow;
        loginWindow.Show();
    }
}
