using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Companion;

public static class TokenResource
{
    public const string Outlook = "outlook";
    public const string Graph = "graph";
    public const string Presence = "presence";
}

public interface ITokenProvider
{
    string Host { get; }
    Task<string> GetTokenAsync(string resource = TokenResource.Outlook);
    void Invalidate(string resource = TokenResource.Outlook);
}

// Gets access tokens by letting Outlook on the web sign in (via Windows SSO) inside a WebView2 we
// host, then reading the Authorization headers OWA itself sends to Outlook, Microsoft Graph and
// Teams presence. Tokens are only ever held in memory and are never written to disk or logged.
public sealed class OwaTokenProvider : ITokenProvider, IDisposable
{
    static readonly TimeSpan SignInPromptDelay = TimeSpan.FromSeconds(20);
    static readonly TimeSpan UnavailableDelay = TimeSpan.FromSeconds(45);
    static readonly TimeSpan InteractiveSignInTimeout = TimeSpan.FromMinutes(3);
    readonly Func<IOwaSignInBrowser> createBrowser;
    readonly string owaUrl;
    readonly TimeSpan promptDelay, unavailableDelay;
    readonly Dictionary<string, (string Token, DateTimeOffset Expires)> tokens = [];
    Session? session;
    bool disposed;

    public OwaTokenProvider(CoreWebView2Environment env, AppInfo app)
        : this(() => new OwaSignInBrowser(env, app), app.OwaUrl, SignInPromptDelay, UnavailableDelay) { }

    internal OwaTokenProvider(Func<IOwaSignInBrowser> createBrowser, string owaUrl, TimeSpan promptDelay, TimeSpan unavailableDelay)
    {
        this.createBrowser = createBrowser;
        this.owaUrl = owaUrl;
        this.promptDelay = promptDelay;
        this.unavailableDelay = unavailableDelay;
    }

    public string Host { get; private set; } = "https://outlook.office.com";

    public void Invalidate(string resource = TokenResource.Outlook) => tokens.Remove(resource);

    public Task<string> GetTokenAsync(string resource = TokenResource.Outlook)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (tokens.TryGetValue(resource, out var t) && DateTimeOffset.UtcNow < t.Expires - TimeSpan.FromMinutes(5))
            return Task.FromResult(t.Token);
        if (session is { } current) return GetPending(current, resource);
        return StartSession(resource, clearAccount: false, interactive: false);
    }

    static Task<string> GetPending(Session current, string resource)
    {
        if (current.Pending.TryGetValue(resource, out var waiting)) return waiting.Task;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        current.Pending[resource] = tcs;
        return tcs.Task;
    }

    Task<string> StartSession(string resource, bool clearAccount, bool interactive)
    {
        var current = new Session(createBrowser(), unavailableDelay);
        session = current;
        var task = GetPending(current, resource);
        current.Browser.TokenReceived += (uri, auth) => OnTokenReceived(current, uri, auth);
        current.Browser.Cancelled += () => FailSession(current, new InvalidOperationException("Sign-in was cancelled."));
        _ = RunSessionAsync(current, clearAccount, interactive);
        return task;
    }

    async Task RunSessionAsync(Session current, bool clearAccount, bool interactive)
    {
        try
        {
            if (clearAccount)
                await current.Browser.ClearAccountAsync().WaitAsync(current.Timeout.Token);
            await current.Browser.NavigateAsync(owaUrl).WaitAsync(current.Timeout.Token);
            if (interactive) ShowForSignIn(current);
            var prompt = Task.Delay(promptDelay, current.Timeout.Token);
            if (await Task.WhenAny(current.Completed.Task, prompt) == prompt)
            {
                await prompt;
                if (!current.Captured && !current.Interactive) ShowForSignIn(current);
            }
            await current.Completed.Task.WaitAsync(current.Timeout.Token);
        }
        catch (OperationCanceledException) when (current.Timeout.IsCancellationRequested)
        {
            FailSession(current, new TimeoutException(current.Captured
                ? "That service isn't available for this account. Try signing in again."
                : "Sign-in timed out. Try again, or choose Sign in from the tray menu."));
        }
        catch (Exception ex)
        {
            FailSession(current, new InvalidOperationException("Couldn't sign in to Microsoft 365. " + ex.Message, ex));
        }
        finally
        {
            // Resume outside WebResourceRequested before closing its controller.
            await Task.Yield();
            current.Timeout.Cancel();
            current.Browser.Dispose();
            current.Timeout.Dispose();
        }
    }

    void ShowForSignIn(Session current)
    {
        if (session != current) return;
        current.Interactive = true;
        current.Timeout.CancelAfter(InteractiveSignInTimeout);
        current.Browser.ShowForSignIn();
    }

    public Task SignInAsync()
    {
        Invalidate();
        var task = GetTokenAsync();
        if (session is { } current) ShowForSignIn(current);
        return task;
    }

    void FailSession(Session current, Exception error)
    {
        if (session != current) return;
        session = null;
        foreach (var waiting in current.Pending.Values) waiting.TrySetException(error);
        current.Pending.Clear();
        current.Completed.TrySetResult();
        current.Timeout.Cancel();
    }

    public Task SwitchAccountAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (session is { } current)
            FailSession(current, new InvalidOperationException("The account is changing. Please refresh your calendar or people."));
        tokens.Clear();
        Host = "https://outlook.office.com";
        return StartSession(TokenResource.Outlook, clearAccount: true, interactive: true);
    }

    void OnTokenReceived(Session current, Uri uri, string auth)
    {
        if (session != current) return;
        var resource = ResourceFor(uri);
        tokens[resource] = (auth, ReadExpiry(auth) ?? DateTimeOffset.UtcNow.AddMinutes(45));
        if (resource == TokenResource.Outlook) Host = uri.GetLeftPart(UriPartial.Authority);
        current.Captured = true;
        if (current.Pending.Remove(resource, out var waiting))
        {
            if (current.Pending.Count == 0)
            {
                session = null;
                current.Completed.TrySetResult();
            }
            waiting.TrySetResult(auth);
        }
    }

    internal static string ResourceFor(Uri uri) => uri.Host.ToLowerInvariant() switch
    {
        "graph.microsoft.com" => TokenResource.Graph,
        "presence.teams.microsoft.com" => TokenResource.Presence,
        _ => TokenResource.Outlook,
    };

    static DateTimeOffset? ReadExpiry(string bearer)
    {
        try
        {
            var parts = bearer["Bearer ".Length..].Split('.');
            if (parts.Length < 2) return null;
            var b64 = parts[1].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
            return doc.RootElement.TryGetProperty("exp", out var exp) ? DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64()) : null;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        tokens.Clear();
        if (session is { } current) FailSession(current, new ObjectDisposedException(nameof(OwaTokenProvider)));
    }

    sealed class Session(IOwaSignInBrowser browser, TimeSpan timeout)
    {
        public IOwaSignInBrowser Browser { get; } = browser;
        public CancellationTokenSource Timeout { get; } = new(timeout);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Dictionary<string, TaskCompletionSource<string>> Pending { get; } = [];
        public bool Captured { get; set; }
        public bool Interactive { get; set; }
    }
}
