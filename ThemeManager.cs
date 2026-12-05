using System.Windows;

namespace H08Multispectral;

public static class ThemeManager
{
    private const string LightUri = "Themes/LightTheme.xaml";
    private const string DarkUri = "Themes/DarkTheme.xaml";

    public static string CurrentTheme { get; private set; } = "Light";
    public static bool IsDark => string.Equals(CurrentTheme, "Dark", StringComparison.OrdinalIgnoreCase);

    public static void Apply(string? themeName)
    {
        var normalized = string.Equals(themeName, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        CurrentTheme = normalized;

        if (Application.Current?.Resources is not { } resources)
        {
            return;
        }

        var sourceUri = new Uri(normalized == "Dark" ? DarkUri : LightUri, UriKind.Relative);
        var nextDictionary = new ResourceDictionary { Source = sourceUri };

        var merged = resources.MergedDictionaries;
        var existingIndex = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source?.OriginalString;
            if (src is not null && src.Contains("Theme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            merged[existingIndex] = nextDictionary;
        }
        else
        {
            merged.Insert(0, nextDictionary);
        }
    }
}
