using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NetIntelligentChat.Wpf.Hosting;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Hosting;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>Ribbon button command: starts (or recreates for a new document) the chat and shows the pane.</summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class OpenChatCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var uiApp = commandData?.Application;
                if (uiApp == null)
                {
                    message = "Revit did not provide the application.";
                    return Result.Failed;
                }
                RevitChatHost.EnsureStarted(uiApp);
                var host = RevitChatHost.Current;
                if (host == null)
                {
                    message = "Chat failed to start. See %LocalAppData%\\" + RevitProfile.ProductId + "\\startup-failure.txt for details.";
                    return Result.Failed;
                }
                host.OpenChat();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                ChatHost.TryWriteStartupFailure(RevitProfile.ProductId, ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
