using System.Windows;
using System.Windows.Input;

namespace H08Multispectral;

public partial class LoginWindow : Window
{
    private readonly SettingsService _settingsService;

    public LoginWindow(SettingsService settingsService)
    {
        InitializeComponent();
        _settingsService = settingsService;
        ApplyLoginLanguage();
    }

    private void ApplyLoginLanguage()
    {
        UiText.Language = _settingsService.Current.UiLanguage;
        UiText.LocalizeTree(this);
        Title = UiText.Text("Login") + " - Multispectral Imaging Control";
        LoginLanguageButton.Content = UiText.Language == "en" ? "Tiếng Việt" : "English";
        ShowPasswordToggle.ToolTip = UiText.Text("Hiện / ẩn mật khẩu");
    }

    private void LoginLanguageButton_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.Current.UiLanguage = UiText.Language == "en" ? "vi" : "en";
        ApplyLoginLanguage();
        _settingsService.Save();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UsernameTextBox.Text = _settingsService.Current.LastUsername;
        RememberMeCheckBox.IsChecked = !string.IsNullOrWhiteSpace(_settingsService.Current.LastUsername);

        if (string.IsNullOrWhiteSpace(UsernameTextBox.Text))
        {
            UsernameTextBox.Focus();
            return;
        }

        PasswordBox.Focus();
    }

    private void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        TryLogin();
    }

    private void UsernameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (ShowPasswordToggle.IsChecked == true) VisiblePasswordTextBox.Focus();
            else PasswordBox.Focus();
        }
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TryLogin();
        }
    }

    private void ShowPasswordToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (ShowPasswordToggle.IsChecked == true)
        {
            VisiblePasswordTextBox.Text = PasswordBox.Password;
            PasswordBox.Visibility = Visibility.Collapsed;
            VisiblePasswordTextBox.Visibility = Visibility.Visible;
            VisiblePasswordTextBox.CaretIndex = VisiblePasswordTextBox.Text.Length;
            VisiblePasswordTextBox.Focus();
        }
        else
        {
            PasswordBox.Password = VisiblePasswordTextBox.Text;
            VisiblePasswordTextBox.Visibility = Visibility.Collapsed;
            PasswordBox.Visibility = Visibility.Visible;
            PasswordBox.Focus();
        }
    }

    private void TryLogin()
    {
        var username = UsernameTextBox.Text.Trim();
        var password = ShowPasswordToggle.IsChecked == true ? VisiblePasswordTextBox.Text : PasswordBox.Password;

        if (username != "admin" || password != "admin123")
        {
            LoginErrorText.Text = UiText.Text("Invalid username or password.");
            LoginErrorBorder.Visibility = Visibility.Visible;
            PasswordBox.Clear();
            VisiblePasswordTextBox.Clear();
            if (ShowPasswordToggle.IsChecked == true) VisiblePasswordTextBox.Focus();
            else PasswordBox.Focus();
            return;
        }

        LoginErrorBorder.Visibility = Visibility.Collapsed;
        _settingsService.Current.LastUsername = RememberMeCheckBox.IsChecked == true ? username : string.Empty;
        _settingsService.Save();

        var mainWindow = new MainWindow(_settingsService, username);
        Application.Current.MainWindow = mainWindow;
        mainWindow.Show();
        Close();
    }
}
