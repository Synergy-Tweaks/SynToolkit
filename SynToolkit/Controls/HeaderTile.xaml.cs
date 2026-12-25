#nullable enable

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SynToolkit.Utils;
using System;
using Windows.UI;

//Taken from https://github.com/microsoft/WinUI-Gallery/blob/main/WinUIGallery/Controls/HeaderTile.xaml.cs

namespace SynToolkit.Controls
{
    public sealed partial class HeaderTile : UserControl
    {
        public event RoutedEventHandler? Click;

        public string Title
        {
            get { return (string)GetValue(TitleProperty); }
            set { SetValue(TitleProperty, value); }
        }

        public static readonly DependencyProperty TitleProperty =
            DependencyProperty.Register("Title", typeof(string), typeof(HeaderTile), new PropertyMetadata(null));

        public string Description
        {
            get { return (string)GetValue(DescriptionProperty); }
            set { SetValue(DescriptionProperty, value); }
        }

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register("Description", typeof(string), typeof(HeaderTile), new PropertyMetadata(null));

        public object Source
        {
            get { return (object)GetValue(SourceProperty); }
            set { SetValue(SourceProperty, value); }
        }

        public static readonly DependencyProperty SourceProperty =
            DependencyProperty.Register("Source", typeof(object), typeof(HeaderTile), new PropertyMetadata(null));

        public string Link
        {
            get { return (string)GetValue(LinkProperty); }
            set { SetValue(LinkProperty, value); }
        }

        public static readonly DependencyProperty LinkProperty =
            DependencyProperty.Register(
                "Link",
                typeof(string),
                typeof(HeaderTile),
                new PropertyMetadata(null, OnLinkChanged));

        private static readonly string[] OledResourceKeys =
        [
            "AcrylicBackgroundFillColorDefaultBrush",
            "ButtonBackground",
            "ButtonBackgroundPointerOver",
            "ButtonBackgroundPressed",
            "ControlFillColorDefaultBrush",
            "ControlFillColorSecondaryBrush",
            "ControlFillColorTertiaryBrush"
        ];

        public HeaderTile()
        {
            this.InitializeComponent();
            Loaded += HeaderTile_Loaded;
            Unloaded += HeaderTile_Unloaded;
            UpdateActionSemantics();
        }

        private void HeaderTile_Loaded(object sender, RoutedEventArgs e)
        {
            ThemeHelper.ThemeChanged -= ApplyOledAppearance;
            ThemeHelper.ThemeChanged += ApplyOledAppearance;
            ApplyOledAppearance();
        }

        private void HeaderTile_Unloaded(object sender, RoutedEventArgs e)
        {
            ThemeHelper.ThemeChanged -= ApplyOledAppearance;
        }

        private void ApplyOledAppearance()
        {
            if (TileRoot is null || TileButton is null)
            {
                return;
            }

            if (!ThemeHelper.IsOled)
            {
                foreach (string key in OledResourceKeys)
                {
                    if (Resources.ContainsKey(key))
                    {
                        Resources.Remove(key);
                    }
                }

                TileRoot.BorderThickness = new Thickness(0);
                RefreshThemeResources();
                return;
            }

            SolidColorBrush black = new(Colors.Black);
            SolidColorBrush hover = new(Color.FromArgb(255, 20, 20, 20));
            SolidColorBrush pressed = new(Color.FromArgb(255, 28, 28, 28));
            Resources["AcrylicBackgroundFillColorDefaultBrush"] = black;
            Resources["ButtonBackground"] = black;
            Resources["ButtonBackgroundPointerOver"] = hover;
            Resources["ButtonBackgroundPressed"] = pressed;
            Resources["ControlFillColorDefaultBrush"] = black;
            Resources["ControlFillColorSecondaryBrush"] = hover;
            Resources["ControlFillColorTertiaryBrush"] = pressed;
            TileRoot.BorderThickness = new Thickness(1);
            RefreshThemeResources();
        }

        private void RefreshThemeResources()
        {
            ElementTheme current = RequestedTheme;
            RequestedTheme = ElementTheme.Default;
            RequestedTheme = current;
        }

        private async void TileButton_Click(object sender, RoutedEventArgs e)
        {
            Click?.Invoke(this, e);

            if (string.IsNullOrWhiteSpace(Link))
            {
                return;
            }

            if (!Uri.TryCreate(Link, UriKind.Absolute, out Uri? linkUri))
            {
                App.logger.Warn("Header tile contains an invalid link: {Link}", Link);
                return;
            }

            try
            {
                await Windows.System.Launcher.LaunchUriAsync(linkUri);
            }
            catch (Exception exception)
            {
                App.logger.Warn(exception, "Header tile link could not be opened.");
            }
        }

        private static void OnLinkChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
        {
            if (dependencyObject is HeaderTile tile)
            {
                tile.UpdateActionSemantics();
            }
        }

        private void UpdateActionSemantics()
        {
            if (TileButton is null || ActionIcon is null)
            {
                return;
            }

            bool opensExternalLink = !string.IsNullOrWhiteSpace(Link);
            AutomationProperties.SetLocalizedControlType(TileButton, opensExternalLink ? "link" : "button");
            ActionIcon.Glyph = opensExternalLink ? "\uE8A7" : "\uE946";
        }
    }
}
