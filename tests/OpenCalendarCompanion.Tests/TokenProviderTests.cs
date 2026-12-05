using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class TokenProviderTests
{
    static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task CreatesBrowserOnlyWhenNeededAndReusesTokenAfterDisposal()
    {
        var browsers = new List<FakeBrowser>();
        using var provider = CreateProvider(browsers);
        Assert.Empty(browsers);

        var token = provider.GetTokenAsync();
        var browser = Assert.Single(browsers);
        Assert.Same(token, provider.GetTokenAsync());
        browser.Receive("Bearer first");

        Assert.Equal("Bearer first", await token.WaitAsync(TestTimeout));
        await browser.Disposed.Task.WaitAsync(TestTimeout);
        Assert.Equal("Bearer first", await provider.GetTokenAsync());
        Assert.Single(browsers);

        provider.Invalidate();
        var refreshed = provider.GetTokenAsync();
        Assert.Equal(2, browsers.Count);
        browsers[0].Receive("Bearer stale");
        Assert.False(refreshed.IsCompleted);
        browsers[1].Receive("Bearer refreshed");
        Assert.Equal("Bearer refreshed", await refreshed.WaitAsync(TestTimeout));
        await browsers[1].Disposed.Task.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task KeepsBrowserUntilAllRequestedResourcesAreCaptured()
    {
        var browsers = new List<FakeBrowser>();
        using var provider = CreateProvider(browsers);
        var outlook = provider.GetTokenAsync();
        var graph = provider.GetTokenAsync(TokenResource.Graph);
        var browser = Assert.Single(browsers);

        browser.Receive("Bearer outlook");
        Assert.Equal("Bearer outlook", await outlook.WaitAsync(TestTimeout));
        Assert.False(graph.IsCompleted);
        Assert.False(browser.Disposed.Task.IsCompleted);

        browser.Receive("Bearer graph", "https://graph.microsoft.com/v1.0/me");
        Assert.Equal("Bearer graph", await graph.WaitAsync(TestTimeout));
        await browser.Disposed.Task.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task TimesOutEvenWhenNoAuthorizationHeaderWasCapturedAndAllowsRetry()
    {
        var browsers = new List<FakeBrowser>();
        using var provider = CreateProvider(browsers, timeout: TimeSpan.FromMilliseconds(50));
        var error = await Assert.ThrowsAsync<TimeoutException>(() => provider.GetTokenAsync().WaitAsync(TestTimeout));
        Assert.StartsWith("Sign-in timed out.", error.Message);
        await browsers[0].Disposed.Task.WaitAsync(TestTimeout);

        var retry = provider.GetTokenAsync();
        browsers[1].Receive("Bearer retry");
        Assert.Equal("Bearer retry", await retry.WaitAsync(TestTimeout));
        await browsers[1].Disposed.Task.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task CancellationFailsAllWaitersAndReleasesBrowser()
    {
        var browsers = new List<FakeBrowser>();
        using var provider = CreateProvider(browsers);
        var outlook = provider.GetTokenAsync();
        var graph = provider.GetTokenAsync(TokenResource.Graph);
        browsers[0].Cancel();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => outlook.WaitAsync(TestTimeout));
        Assert.Equal("Sign-in was cancelled.", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => graph.WaitAsync(TestTimeout));
        await browsers[0].Disposed.Task.WaitAsync(TestTimeout);

        var retry = provider.GetTokenAsync();
        browsers[1].Receive("Bearer retry");
        Assert.Equal("Bearer retry", await retry.WaitAsync(TestTimeout));
        await browsers[1].Disposed.Task.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task SwitchingAccountClearsProfileBeforeNavigationAndDoesNotReuseOldToken()
    {
        var clear = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var browsers = new List<FakeBrowser>();
        using var provider = CreateProvider(browsers, clearAccount: clear.Task);
        var first = provider.GetTokenAsync();
        browsers[0].Receive("Bearer old-account");
        await first.WaitAsync(TestTimeout);
        await browsers[0].Disposed.Task.WaitAsync(TestTimeout);

        var switching = provider.SwitchAccountAsync();
        var token = provider.GetTokenAsync();
        Assert.True(browsers[1].ClearingAccount);
        Assert.False(browsers[1].Navigated.Task.IsCompleted);
        Assert.False(token.IsCompleted);
        clear.SetResult();
        await browsers[1].Navigated.Task.WaitAsync(TestTimeout);
        browsers[1].Receive("Bearer new-account");
        await switching.WaitAsync(TestTimeout);
        Assert.Equal("Bearer new-account", await token.WaitAsync(TestTimeout));
        await browsers[1].Disposed.Task.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task InitializationFailureAndProviderDisposalSettlePendingRequests()
    {
        var failedBrowser = new FakeBrowser { Navigation = Task.FromException(new IOException("Browser failed.")) };
        using (var provider = new OwaTokenProvider(() => failedBrowser, "https://outlook.example/calendar",
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetTokenAsync().WaitAsync(TestTimeout));
            Assert.Contains("Browser failed.", error.Message);
            await failedBrowser.Disposed.Task.WaitAsync(TestTimeout);
        }

        var browsers = new List<FakeBrowser>();
        var closingProvider = CreateProvider(browsers);
        var token = closingProvider.GetTokenAsync();
        closingProvider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => token.WaitAsync(TestTimeout));
        await browsers[0].Disposed.Task.WaitAsync(TestTimeout);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => closingProvider.GetTokenAsync());
    }

    static OwaTokenProvider CreateProvider(List<FakeBrowser> browsers, TimeSpan? timeout = null, Task? clearAccount = null) =>
        new(() =>
        {
            var browser = new FakeBrowser { ClearAccount = clearAccount ?? Task.CompletedTask };
            browsers.Add(browser);
            return browser;
        }, "https://outlook.example/calendar", TimeSpan.FromMinutes(1), timeout ?? TimeSpan.FromMinutes(2));

    sealed class FakeBrowser : IOwaSignInBrowser
    {
        public event Action<Uri, string>? TokenReceived;
        public event Action? Cancelled;
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Navigated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Navigation { get; init; } = Task.CompletedTask;
        public Task ClearAccount { get; init; } = Task.CompletedTask;
        public bool ClearingAccount { get; private set; }

        public Task NavigateAsync(string url) { Navigated.TrySetResult(); return Navigation; }
        public Task ClearAccountAsync() { ClearingAccount = true; return ClearAccount; }
        public void ShowForSignIn() { }
        public void Receive(string token, string url = "https://outlook.example/api/v2.0/me") => TokenReceived?.Invoke(new Uri(url), token);
        public void Cancel() => Cancelled?.Invoke();
        public void Dispose() => Disposed.TrySetResult();
    }
}
