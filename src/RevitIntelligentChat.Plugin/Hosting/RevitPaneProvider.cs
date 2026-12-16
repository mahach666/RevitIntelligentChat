using System;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>Стыкуемая панель Revit, в которой живёт окно чата.</summary>
    internal sealed class RevitPaneProvider : IDockablePaneProvider
    {
        public static readonly DockablePaneId PaneId = new DockablePaneId(new Guid("2E9A8F41-5C7D-4B6E-9F10-7A3D4C8E1B62"));

        public static RevitPaneProvider Current { get; private set; }

        public Grid Root { get; } = new Grid();

        public RevitPaneProvider()
        {
            Current = this;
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
