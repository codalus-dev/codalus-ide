using Codalus.Plugins.Protocol;
using Codalus.Shell.Views;

namespace Codalus.Shell;

/// <summary>
/// Plugins' declarative views in document tabs (plugin API 1.7.0, <c>IWindow.ShowViewDocumentAsync</c>): opened or brought
/// to the front at the plugin's request; the user closing one tells the plugin, the plugin closing one doesn't.
/// </summary>
public sealed partial class ShellHost
{
    private readonly HashSet<string> _closingPluginViews = new(StringComparer.Ordinal);

    private void InitializePluginViewDocuments() =>
        Layout.DocumentClosed += (_, document) =>
        {
            if (document is PluginViewDocument closed && !_closingPluginViews.Remove(closed.ViewId))
            {
                _ = Plugins.CloseViewDocumentAsync(closed.ViewId, CancellationToken.None);
            }
        };

    /// <summary>Opens a plugin's view document, or brings the open one to the front (the UI thread).</summary>
    internal void ShowPluginViewDocument(ViewDocumentParams request)
    {
        if (Layout.FindDocument<PluginViewDocument>(PluginViewDocument.IdFor(request.ViewId)) is { } open)
        {
            Layout.OpenDocument(open, focus: request.Activate, activate: request.Activate);
            return;
        }

        var document = new PluginViewDocument(request.PluginId, request.ViewId, request.Title, request.Icon, request.Tooltip, Plugins)
        {
            RowMenu = (table, rows) => PluginViewRowMenu(request.ViewId, request.ViewId, table, rows),
        };
        Layout.OpenDocument(document, focus: request.Activate, activate: request.Activate);
    }

    /// <summary>Closes a plugin's view document at its request (the UI thread): the plugin isn't told.</summary>
    internal void ClosePluginViewDocument(string pluginId, string viewId)
    {
        if (Layout.FindDocument<PluginViewDocument>(PluginViewDocument.IdFor(viewId)) is { } open && open.PluginId == pluginId)
        {
            _closingPluginViews.Add(viewId);
            Layout.CloseDocument(open);
        }
    }
}
