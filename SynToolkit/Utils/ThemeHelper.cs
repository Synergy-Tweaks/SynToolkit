#nullable enable

using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using System;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace SynToolkit.Utils
{
    public enum AppThemeMode
    {
        System,
        Light,
        Dark,
        Oled
    }

    /// <summary>
    /// Persists and applies the app appearance: follow Windows, light, dark,
    /// or a true-black OLED dark theme with Mica turned off.
    /// Fresh installs default to Black OLED.
    /// </summary>
    public static class ThemeHelper
    {
        private const string SettingsKey = @"HKLM\SOFTWARE\SynToolkit";
        private const string ValueName = "AppTheme";

        public static event Action? ThemeChanged;

        public static AppThemeMode Current
        {
            get
            {
                try
                {
                    if (!RegistryHelper.TryReadValue(SettingsKey, ValueName, out object? value) || value is null)
                    {
                        return AppThemeMode.Oled;
                    }

                    return Parse(value.ToString());
                }
                catch (Exception exception)
                {
                    App.logger?.Warn(exception, "Unable to read the app theme preference.");
                    return AppThemeMode.Oled;
                }
            }
        }

        public static bool IsLight =>
            Current switch
            {
                AppThemeMode.Light => true,
                AppThemeMode.Dark or AppThemeMode.Oled => false,
                _ => SystemUsesLightTheme()
            };

        public static bool IsOled => Current == AppThemeMode.Oled;

        public static void InitializeApplicationTheme()
        {
            // Application.RequestedTheme can only be set before windows exist.
            // Leave it at the OS default so a later switch back to System works.
            // Window chrome is applied when each window is created.
        }

        public static void SetMode(AppThemeMode mode)
        {
            if (mode == Current)
            {
                return;
            }

            RegistryHelper.SetValue(SettingsKey, ValueName, mode.ToString(), RegistryValueKind.String);
            try
            {
                ApplyToOpenWindows();
                ThemeChanged?.Invoke();
            }
            catch (Exception exception)
            {
                App.logger?.Warn(exception, "Unable to apply the selected app theme.");
            }
        }

        public static void ApplyToOpenWindows()
        {
            ApplyToWindow(App.s_window);
            ApplyToWindow(App.m_window);
            ApplyToWindow(App.f_window);
        }

        public static void ApplyToWindow(Window? window)
        {
            if (window?.Content is not FrameworkElement root)
            {
                return;
            }

            try
            {
                AppThemeMode mode = Current;
                ElementTheme requestedTheme = ResolveElementTheme(mode);
                if (root.RequestedTheme != requestedTheme)
                {
                    root.RequestedTheme = requestedTheme;
                }

                if (root is Panel panel)
                {
                    ApplyBackdrop(window, panel, mode);
                }
                else if (mode == AppThemeMode.Oled)
                {
                    window.SystemBackdrop = null;
                }
                else if (window.SystemBackdrop is not MicaBackdrop)
                {
                    window.SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
                }

                ApplyOledSurfaces(root, mode == AppThemeMode.Oled);
                ApplyTitleBarTheme(window, mode);
            }
            catch (Exception exception)
            {
                App.logger?.Warn(exception, "Unable to apply the app theme to a window.");
            }
        }

        public static void ApplyToPage(Page? page)
        {
            if (page is null)
            {
                return;
            }

            try
            {
                page.Background = Current == AppThemeMode.Oled
                    ? new SolidColorBrush(Colors.Black)
                    : null;
            }
            catch (Exception exception)
            {
                App.logger?.Warn(exception, "Unable to apply the app theme to a page.");
            }
        }

        public static AppThemeMode Parse(string? value)
        {
            if (Enum.TryParse(value, ignoreCase: true, out AppThemeMode mode) &&
                Enum.IsDefined(mode))
            {
                return mode;
            }

            return AppThemeMode.Oled;
        }

        private static ElementTheme ResolveElementTheme(AppThemeMode mode) =>
            mode switch
            {
                AppThemeMode.Light => ElementTheme.Light,
                AppThemeMode.Dark or AppThemeMode.Oled => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

        private static void ApplyBackdrop(Window window, Panel rootPanel, AppThemeMode mode)
        {
            if (mode == AppThemeMode.Oled)
            {
                window.SystemBackdrop = null;
                rootPanel.Background = new SolidColorBrush(Colors.Black);
                return;
            }

            if (window.SystemBackdrop is not MicaBackdrop)
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
            }

            rootPanel.Background = null;
            BackdropHelper.ApplySafeMicaFallback(window, rootPanel);
        }

        private static void ApplyOledSurfaces(DependencyObject node, bool oled)
        {
            SolidColorBrush? oledBrush = oled ? new SolidColorBrush(Colors.Black) : null;

            if (node is NavigationView navigationView)
            {
                navigationView.Background = oledBrush;
            }
            else if (node is Frame frame)
            {
                frame.Background = oledBrush;
            }
            else if (node is Page page)
            {
                page.Background = oledBrush;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(node);
            if (childCount > 0)
            {
                for (int i = 0; i < childCount; i++)
                {
                    ApplyOledSurfaces(VisualTreeHelper.GetChild(node, i), oled);
                }

                return;
            }

            // Newly constructed windows may not have a visual tree yet, so walk
            // the logical children that XAML already created.
            switch (node)
            {
                case Panel panel:
                    foreach (UIElement child in panel.Children)
                    {
                        ApplyOledSurfaces(child, oled);
                    }
                    break;
                case NavigationView navigation when navigation.Content is DependencyObject navigationContent:
                    ApplyOledSurfaces(navigationContent, oled);
                    break;
                case ContentControl contentControl when contentControl.Content is DependencyObject content:
                    ApplyOledSurfaces(content, oled);
                    break;
            }
        }

        private static void ApplyTitleBarTheme(Window window, AppThemeMode mode)
        {
            try
            {
                window.AppWindow.TitleBar.PreferredTheme = mode switch
                {
                    AppThemeMode.Light => TitleBarTheme.Light,
                    AppThemeMode.Dark or AppThemeMode.Oled => TitleBarTheme.Dark,
                    _ => TitleBarTheme.UseDefaultAppMode
                };
            }
            catch (Exception exception)
            {
                App.logger?.Debug(exception, "Unable to apply the title bar theme.");
            }
        }

        public static bool SystemUsesLightTheme()
        {
            try
            {
                Color background = new UISettings().GetColorValue(UIColorType.Background);
                return background.R > 128 || background.G > 128 || background.B > 128;
            }
            catch
            {
                return Application.Current.RequestedTheme == ApplicationTheme.Light;
            }
        }
    }
}