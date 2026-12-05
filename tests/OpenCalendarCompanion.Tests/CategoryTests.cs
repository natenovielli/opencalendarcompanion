using System.Net;
using System.Text;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class CategoryTests
{
    [Fact]
    public async Task ReloadsCategoriesAfterAccountChanges()
    {
        var tokens = new FakeTokenProvider();
        using var client = new HttpClient(new FakeOutlookHandler());
        var source = new OutlookRestSource(tokens, client);

        var first = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));
        tokens.Account = "second";
        var second = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));

        Assert.Equal("Preset0", first.Categories["Work"]);
        Assert.Equal("Preset1", second.Categories["Work"]);
    }

    [Fact]
    public async Task CancellationInterruptsTokenAcquisition()
    {
        var tokens = new WaitingTokenProvider();
        using var client = new HttpClient(new FakeOutlookHandler());
        var source = new OutlookRestSource(tokens, client);
        using var cancellation = new CancellationTokenSource();

        var loading = source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1), cancellation.Token);
        await tokens.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    sealed class WaitingTokenProvider : ITokenProvider
    {
        readonly TaskCompletionSource<string> token = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Host => "https://outlook.example";
        public Task<string> GetTokenAsync(string resource = TokenResource.Outlook) { Requested.TrySetResult(); return token.Task; }
        public void Invalidate(string resource = TokenResource.Outlook) { }
    }

    sealed class FakeTokenProvider : ITokenProvider
    {
        public string Account { get; set; } = "first";
        public string Host => "https://outlook.example";
        public Task<string> GetTokenAsync(string resource = TokenResource.Outlook) => Task.FromResult("Bearer " + Account);
        public void Invalidate(string resource = TokenResource.Outlook) { }
    }

    sealed class FakeOutlookHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var account = request.Headers.Authorization?.Parameter;
            var color = account switch
            {
                "first" => "Preset0",
                "second" => "Preset1",
                _ => throw new InvalidOperationException("Unexpected account.")
            };
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/MasterCategories", StringComparison.Ordinal)
                ? $"{{\"value\":[{{\"DisplayName\":\"Work\",\"Color\":\"{color}\"}}]}}"
                : path.EndsWith("/calendarview", StringComparison.Ordinal)
                    ? "{\"value\":[]}"
                    : throw new InvalidOperationException("Unexpected Outlook endpoint.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
