using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Companion;

internal interface IOwaSignInBrowser : IDisposable
{
    event Action<Uri, string>? TokenReceived;
    event Action? Cancelled;
    Task NavigateAsync(string url);
    Task ClearAccountAsync();
    void ShowForSignIn();
}

sealed class OwaSignInBrowser : IOwaSignInBrowser
{
    readonly CoreWebView2Environment environment;
    readonly Form form;
    readonly WebView2 view;
    Task? initialization;
    bool disposed;

    public event Action<Uri, string>? TokenReceived;
    public event Action? Cancelled;

    public OwaSignInBrowser(CoreWebView2Environment environment, AppInfo app)
    {
        this.environment = environment;
        form = new HiddenForm
        {
            Text = $"Sign in to Microsoft 365 - {app.Name}",
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-20000, -20000),
            Size = new Size(900, 760),
            Icon = AppIcon.Get(),
        };
        view = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(view);
        form.FormClosing += (_, e) =>
        {
            if (disposed || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            form.Hide();
            Cancelled?.Invoke();
        };
    }

    async Task InitializeAsync()
    {
        form.Show();
        await view.EnsureCoreWebView2Async(environment);
        ObjectDisposedException.ThrowIf(disposed, this);
        var core = view.CoreWebView2;
        foreach (var filter in new[] { "*/owa/service.svc*", "*/api/v2.0/*", "*/search/api/*", "https://graph.microsoft.com/*", "https://presence.teams.microsoft.com/*" })
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var headers = e.Request.Headers;
            if (!headers.Contains("Authorization")) return;
            var auth = headers.GetHeader("Authorization");
            if (string.IsNullOrWhiteSpace(auth)) return;
            if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) auth = "Bearer " + auth;
            TokenReceived?.Invoke(new Uri(e.Request.Uri), auth);
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
    }

    async Task EnsureInitializedAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await (initialization ??= InitializeAsync());
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    public async Task NavigateAsync(string url)
    {
        await EnsureInitializedAsync();
        view.CoreWebView2.Navigate(url);
    }

    public async Task ClearAccountAsync()
    {
        await EnsureInitializedAsync();
        view.CoreWebView2.CookieManager.DeleteAllCookies();
        await view.CoreWebView2.Profile.ClearBrowsingDataAsync();
    }

    public void ShowForSignIn()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var area = Screen.PrimaryScreen!.WorkingArea;
        form.Location = new Point(area.Left + (area.Width - form.Width) / 2, area.Top + (area.Height - form.Height) / 2);
        form.FormBorderStyle = FormBorderStyle.Sizable;
        form.Show();
        form.Activate();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        form.Dispose();
    }

    sealed class HiddenForm : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }
        }
    }
}
