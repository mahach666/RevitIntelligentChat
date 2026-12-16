using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NetIntelligentChat.Wpf.Hosting;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Hosting;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>Команда кнопки ленты: поднимает (или пересобирает для нового документа) чат и показывает панель.</summary>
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
                    message = "Revit не передал приложение.";
                    return Result.Failed;
                }
                RevitChatHost.EnsureStarted(uiApp);
                var host = RevitChatHost.Current;
                if (host == null)
                {
                    message = "Чат не запустился. Подробности в %LocalAppData%\\" + RevitProfile.ProductId + "\\startup-failure.txt";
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
