using System;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>Revit dockable pane that hosts the chat window.</summary>
    internal sealed class RevitPaneProvider : IDockablePaneProvider
    {
        public static readonly DockablePaneId PaneId = new DockablePaneId(new Guid("2E9A8F41-5C7D-4B6E-9F10-7A3D4C8E1B62"));

        public static RevitPaneProvider Current { get; private set; }

        public Grid Root { get; } = new Grid();
        private bool _restorePending;

        public RevitPaneProvider()
        {
            Current = this;
            // Revit can restore a visible pane from the previous session without running the ribbon command.
            Root.IsVisibleChanged += (sender, args) => _restorePending = Root.IsVisible;
        }

        public bool TakeRestoreRequest()
        {
            if (!_restorePending) return false;
            _restorePending = false;
            return Root.IsVisible && Root.Children.Count == 0;
        }

        public void SetupDockablePane(DockablePaneProviderData data)
        {
            data.FrameworkElement = Root;
            data.InitialState = new DockablePaneState
            {
                DockPosition = DockPosition.Right,
                MinimumWidth = 420,
                MinimumHeight = 400,
            };
            data.VisibleByDefault = false;
        }
    }
}
