using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace S9A1.LauncherUI;

// A view of LauncherForm's existing sync owner; closing this window never cancels a sync.
internal sealed class OriginSyncForm : Form
{
    private readonly WebView2 view = new() { Dock = DockStyle.Fill };
    private bool ready;

    public OriginSyncForm()
    {
        Text = "同步服务端最新代码";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1200, 820);
        MinimumSize = new Size(820, 600);
        Controls.Add(view);
    }

    public async Task InitializeAsync(CoreWebView2Environment environment, string uiPath,
        EventHandler<CoreWebView2WebMessageReceivedEventArgs> onMessage)
    {
        await view.EnsureCoreWebView2Async(environment);
        if (IsDisposed || Disposing) return;
        var core = view.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping("launcher.local", uiPath, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri != "https://launcher.local/sync.html") e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) => { ready = true; onMessage(this, e); };
        core.Navigate("https://launcher.local/sync.html");
    }

    public void Send(string json)
    {
        if (ready && !IsDisposed && !Disposing) view.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
