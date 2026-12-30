using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.UI;
using NetIntelligentChat.Wpf.Hosting;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Where the chat is shown in Revit: a dockable pane on the right (or a separate window if the pane is not registered).
    /// Called only from the Revit UI thread.
    /// </summary>
    internal sealed class RevitChatSurface : IChatSurface, IDisposable
    {
        private readonly UIApplication _uiApp;
        private Window _window;
        private bool _windowOpen;
        private FrameworkElement _view;

        public RevitChatSurface(UIApplication uiApp)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));
        }

        public bool WasShown => _view != null;

        private DockablePane Pane()
        {
            var provider = RevitPaneProvider.Current;
            if (provider == null)
                return null;
            try
            {
                return _uiApp.GetDockablePane(RevitPaneProvider.PaneId);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool IsOpen(string title)
        {
            var pane = Pane();
            if (pane != null)
                return pane.IsShown();
            return _windowOpen && _window != null && _window.IsVisible;
        }

        public void Activate(string title)
        {
            var pane = Pane();
            if (pane != null)
            {
                pane.Show();
                return;
            }
            if (_window != null)
            {
                if (!_window.IsVisible)
                    _window.Show();
                _window.Activate();
            }
        }

        public void Open(string title, FrameworkElement view)
        {
            _view = view;
            var provider = RevitPaneProvider.Current;
            var pane = Pane();
            if (provider != null && pane != null)
            {
                var root = provider.Root;
                if (view.Parent != null && !ReferenceEquals(view.Parent, root))
                    throw new InvalidOperationException("The chat view is already hosted elsewhere.");
                if (root.Children.Count != 1 || !ReferenceEquals(root.Children[0], view))
                {
                    root.Children.Clear();
                    root.Children.Add(view);
                }
                pane.Show();
                return;
            }

            if (_window == null)
            {
                _window = new Window
                {
                    Title = title,
                    Width = 520,
                    Height = 760,
                    MinWidth = 380,
                    MinHeight = 480,
                    Content = view,
                };
                try
                {
                    new WindowInteropHelper(_window) { Owner = _uiApp.MainWindowHandle };
                }
                catch (Exception)
                {
                    // a window without an owner is also acceptable
                }
                _window.Closed += (s, e) => _windowOpen = false;
            }
            else if (!ReferenceEquals(_window.Content, view))
            {
                if (view.Parent != null && !ReferenceEquals(view.Parent, _window))
                    throw new InvalidOperationException("The chat view is already hosted elsewhere.");
                _window.Content = view;
            }
            _windowOpen = true;
            if (!_window.IsVisible)
                _window.Show();
            _window.Activate();
        }

        public void Dispose()
        {
            if (_view != null && RevitPaneProvider.Current?.Root is Grid root)
                root.Children.Remove(_view);
            _view = null;
            if (_windowOpen)
                _window.Close();
            _window = null;
        }
    }
}
