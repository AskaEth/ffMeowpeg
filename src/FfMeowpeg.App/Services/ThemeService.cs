using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.Services;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public sealed class ThemeService
{
    public AppThemeMode Mode { get; private set; } = AppThemeMode.System;

    public event EventHandler? ModeChanged;

    public void SetMode(AppThemeMode mode)
    {
        if (Mode == mode)
        {
            return;
        }

        Mode = mode;
        ModeChanged?.Invoke(this, EventArgs.Empty);
    }

    public static ElementTheme ToElementTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ElementTheme.Light,
        AppThemeMode.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };
}
