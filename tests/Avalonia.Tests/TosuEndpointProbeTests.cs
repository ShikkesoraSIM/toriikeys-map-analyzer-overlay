using System.Net;
using System.Text;
using ManiaMapAnalyzerOverlay.Avalonia.Services;
using Xunit;

namespace ManiaMapAnalyzerOverlay.Avalonia.Tests;

public sealed class TosuEndpointProbeTests
{
    [Fact]
    public async Task AnalyzerHostIsReadyWithoutAnUpstreamMemoryApi()
    {
        using var handler = new HostHandler("<main class='main-card'><div class='mode-tag-group'></div></main>");
        using var client = new HttpClient(handler);

        TosuEndpointCompatibility result = await TosuEndpointProbe.CheckAsync(client, TosuEndpointProbe.DefaultBaseUri);

        Assert.Equal(TosuEndpointCompatibility.ApplicationCompatible, result);
        Assert.Equal(0, handler.ApiCalls);
    }

    [Theory]
    [InlineData("<html>unrelated application</html>")]
    [InlineData("<main class='main-card'></main>")]
    [InlineData("")]
    public async Task ArbitrarySuccessfulPageIsNotACompatibleHost(string html)
    {
        using var client = new HttpClient(new HostHandler(html));

        Assert.Equal(TosuEndpointCompatibility.Unavailable,
            await TosuEndpointProbe.CheckAsync(client, TosuEndpointProbe.DefaultBaseUri));
    }

    [Fact]
    public async Task ServiceAttachesToHostWithoutLaunchingAnotherProcess()
    {
        using var client = new HttpClient(new HostHandler("<main class='main-card'><div class='mode-tag-group'></div></main>"));
        using var service = new TosuService(client,
            () => throw new InvalidOperationException("A ready host must not trigger executable lookup."),
            _ => throw new InvalidOperationException("A ready host must not trigger process startup."));

        await service.StartAsync();

        Assert.True(service.IsRunning);
        Assert.Equal(TosuInstanceOwnership.External, service.Ownership);
    }

    private sealed class HostHandler(string html) : HttpMessageHandler
    {
        public int ApiCalls
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/ManiaMapAnalyser/")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                });
            }

            ApiCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("null", Encoding.UTF8, "application/json")
            });
        }
    }
}
