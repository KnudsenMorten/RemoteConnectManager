using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Rcm.App;

/// <summary>Shows pages that were installed with RCM. They can't leave their own folder, open windows or ask for rights.</summary>
internal static class LocalPage
{
    public static async Task<CoreWebView2> PrepareAsync(WebView2 view, string host, string folder)
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Folder, "Terminal"));
        await view.EnsureCoreWebView2Async(environment);
        var web = view.CoreWebView2;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.AreBrowserAcceleratorKeysEnabled = false;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.SetVirtualHostNameToFolderMapping(host, Path.Combine(AppContext.BaseDirectory, folder), CoreWebView2HostResourceAccessKind.Deny);
        web.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith($"https://{host}/", StringComparison.Ordinal);
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        return web;
    }
}
