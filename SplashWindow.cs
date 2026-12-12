using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class SplashWindow : Window
    {
        private readonly TextBlock _statusText;

        public SplashWindow(string badgeLabel = "● LIVE PRODUCTION", string subtitleLabel = "Initializing broadcast engine...", string initialStatus = "Starting up...")
        {
            Width = 440;
            Height = 220;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 32)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(14),
                Padding = new Thickness(26, 22, 26, 22),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Opacity = 0.65
                }
            };

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 58, 138)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10),
                Child = new TextBlock
                {
                    Text = badgeLabel,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253))
                }
            };

            var title = new TextBlock
            {
                Text = "DECKLINK SWITCHER",
                FontSize = 24,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249))
            };

            var subtitle = new TextBlock
            {
                Text = subtitleLabel,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 4, 0, 18)
            };

            var progress = new ProgressBar
            {
                IsIndeterminate = true,
                Height = 6,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 10)
            };

            _statusText = new TextBlock
            {
                Text = initialStatus,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            stack.Children.Add(badge);
            stack.Children.Add(title);
            stack.Children.Add(subtitle);
            stack.Children.Add(progress);
            stack.Children.Add(_statusText);

            card.Child = stack;
            Content = card;
        }

        public void SetStatus(string text)
        {
            if (Dispatcher.CheckAccess())
                _statusText.Text = text;
            else
                Dispatcher.BeginInvoke(() => _statusText.Text = text);
        }
    }
}
