using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace SynToolkit.Controls
{
    /// <summary>
    /// Seasonal winter decoration: a translucent ice gradient plus falling snow.
    /// The flakes animate on the compositor, so the UI thread stays idle.
    /// </summary>
    public sealed partial class WinterBackdrop : UserControl
    {
        private const int FlakeCount = 24;
        private const float RebuildThreshold = 80f;

        private readonly Random _random = new();
        private readonly List<Visual> _flakes = new();
        private float _builtWidth;
        private float _builtHeight;

        public WinterBackdrop()
        {
            this.InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += OnSizeChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Rebuild();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            StopAnimations();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (Visibility != Visibility.Visible)
            {
                return;
            }

            // The first layout pass can happen before the control has a size, so any
            // later size change must be able to seed the flakes from scratch.
            if (_builtWidth <= 0 ||
                Math.Abs(e.NewSize.Width - _builtWidth) > RebuildThreshold ||
                Math.Abs(e.NewSize.Height - _builtHeight) > RebuildThreshold)
            {
                Rebuild();
            }
        }

        private void Rebuild()
        {
            if (ActualWidth <= 0 || ActualHeight <= 0)
            {
                return;
            }

            StopAnimations();
            SnowLayer.Children.Clear();

            _builtWidth = (float)ActualWidth;
            _builtHeight = (float)ActualHeight;

            for (int index = 0; index < FlakeCount; index++)
            {
                Ellipse flake = CreateFlake(_builtWidth);

                // The visual only exists once the flake is in the tree.
                SnowLayer.Children.Add(flake);
                AnimateFlake(flake, _builtHeight);
            }
        }

        private Ellipse CreateFlake(float width)
        {
            float diameter = 2f + (float)_random.NextDouble() * 4.5f;
            float x = (float)_random.NextDouble() * width;

            Ellipse flake = new()
            {
                Width = diameter,
                Height = diameter,
                Fill = new SolidColorBrush(Microsoft.UI.Colors.White),
                Opacity = 0.2 + _random.NextDouble() * 0.35,
                Margin = new Thickness(x, 0, 0, 0),
            };
            flake.HorizontalAlignment = HorizontalAlignment.Left;
            flake.VerticalAlignment = VerticalAlignment.Top;

            return flake;
        }

        private void AnimateFlake(Ellipse flake, float height)
        {
            float diameter = (float)flake.Width;

            // The fall loops from above the top edge to below the bottom edge, so the
            // wrap-around always happens outside the visible area.
            float travel = height + diameter * 4;
            float startY = -(float)_random.NextDouble() * travel;
            TimeSpan duration = TimeSpan.FromSeconds(7d + _random.NextDouble() * 9d);

            // Translation is a compositor-only property, so layout cannot overwrite the
            // falling offset the way it does for Visual.Offset.
            ElementCompositionPreview.SetIsTranslationEnabled(flake, true);
            Visual visual = ElementCompositionPreview.GetElementVisual(flake);

            ScalarKeyFrameAnimation fall = visual.Compositor.CreateScalarKeyFrameAnimation();
            fall.InsertKeyFrame(0f, startY);
            fall.InsertKeyFrame(1f, travel);
            fall.Duration = duration;
            fall.IterationBehavior = AnimationIterationBehavior.Forever;

            visual.StartAnimation("Translation.Y", fall);
            _flakes.Add(visual);
        }

        private void StopAnimations()
        {
            foreach (Visual visual in _flakes)
            {
                visual.StopAnimation("Translation.Y");
            }

            _flakes.Clear();
        }
    }
}




