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

        private Style? _defaultButtonStyle;
        private Brush? _defaultRootBackground;
        private Brush? _defaultRootBorderBrush;

        public HeaderTile()
        {
            this.InitializeComponent();
            Loaded += HeaderTile_Loaded;
            Unloaded += HeaderTile_Unloaded;
            UpdateActionSemantics();
            ApplyOledAppearance();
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

            _defaultButtonStyle ??= TileButton.Style;
            _defaultRootBackground ??= TileRoot.Background;
            _defaultRootBorderBrush ??= TileRoot.BorderBrush;

            if (!ThemeHelper.IsOled)
            {
                TileButton.Style = _defaultButtonStyle;
                TileButton.ClearValue(Control.BackgroundProperty);
                TileRoot.Background = _defaultRootBackground;
                TileRoot.BorderBrush = _defaultRootBorderBrush;
                TileRoot.BorderThickness = new Thickness(0);
                return;
            }

            SolidColorBrush black = new(Colors.Black);
            TileRoot.Background = black;
            TileRoot.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 42, 42, 42));
            TileRoot.BorderThickness = new Thickness(1);
            TileButton.Background = black;
            if (Resources.TryGetValue("OledTileButtonStyle", out object? style) && style is Style oledStyle)
            {
                TileButton.Style = oledStyle;
            }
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
