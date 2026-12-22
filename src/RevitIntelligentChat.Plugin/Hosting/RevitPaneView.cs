using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Content of the dockable pane. Revit can show the pane before the chat exists, and WPF paints an empty pane black.
    /// The background and hint are visible until the opaque chat view covers them.
    /// </summary>
    internal sealed class RevitPaneView : Grid
    {
        private readonly Func<bool?> _prefersDark;
        private readonly TextBlock _hint;

        /// <summary>Holds the chat view only.</summary>
        public Grid Chat { get; } = new Grid();

        public RevitPaneView(string hint, Func<bool?> prefersDark)
        {
            _prefersDark = prefersDark;
            _hint = new TextBlock
            {
                Text = hint,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                FontSize = 14,
            };
            Children.Add(_hint);
            Children.Add(Chat);
            ApplyTheme();
            // The Revit theme may have changed while the pane was hidden.
            IsVisibleChanged += (sender, args) => ApplyTheme();
        }

        // The same colors as the chat (Bg and Muted in ChatTheme).
        private void ApplyTheme()
        {
            var dark = _prefersDark() == true;
            Background = new SolidColorBrush(dark ? Color.FromRgb(0x10, 0x11, 0x14) : Color.FromRgb(0xFB, 0xFB, 0xFC));
            _hint.Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xA0, 0xA7, 0xB2) : Color.FromRgb(0x4F, 0x58, 0x67));
        }
    }
}
