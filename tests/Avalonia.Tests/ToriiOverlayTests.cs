using System.Net;
using System.Text.Json;
using ManiaMapAnalyzerOverlay.Avalonia.Infrastructure.Torii;
using ManiaMapAnalyzerOverlay.Avalonia.Infrastructure.Tosu;
using Xunit;

namespace ManiaMapAnalyzerOverlay.Avalonia.Tests;

public sealed class ToriiOverlayTests
{
    private static JsonElement Envelope(int pid = 123, int schema = 1, DateTimeOffset? at = null, string? error = null) =>
        JsonSerializer.SerializeToElement(new
        {
            schema,
            processId = pid,
            capturedAt = at ?? DateTimeOffset.UtcNow,
            hash = "map-hash",
            error,
            rawBeatmap = "osu file format v14\n[General]\nMode:3\n",
            payload = new
            {
                toriiProcessId = pid,
                state = new
                {
                    name = "SelectPlay",
                    number = 5
                },
                beatmap = new
                {
                    id = "42",
                    hash = "map-hash",
                    set = 7,
                    title = "Map",
                    mode_int = 3
                },
                play = new
                {
                    speedRate = 1.85,
                    mods = new
                    {
                        list = new[] { new { acronym = "DT", settings = new { speed_change = 1.85 } } }
                    }
                }
            }
        });

    [Theory]
    [InlineData(2, 123, 0)]
    [InlineData(1, 456, 0)]
    [InlineData(1, 123, -10)]
    [InlineData(1, 123, 10)]
    public void RejectsWrongSchemaProcessAndStaleOrFutureData(int schema, int pid, int seconds)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        JsonElement data = Envelope(pid, schema, now.AddSeconds(seconds));
        Assert.Throws<InvalidDataException>(() => ToriiOverlayClient.Validate(data, 123, now));
    }

    [Fact]
    public void AcceptsCurrentVersionedSnapshot()
    {
        ToriiOverlayClient.Validate(Envelope(), 123, DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"schema\":\"1\"}")]
    [InlineData("{\"schema\":1,\"processId\":\"123\"}")]
    [InlineData("{\"schema\":1,\"processId\":123,\"capturedAt\":42}")]
    public void RejectsMalformedEnvelopeTypes(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Throws<InvalidDataException>(() => ToriiOverlayClient.Validate(document.RootElement, 123, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task SwitchingClientsResetsPreviousHitCountsAndTiming()
    {
        JsonElement[] frames =
        [
            JsonSerializer.SerializeToElement(new
            {
                toriiProcessId = 123,
                state = new { name = "Play", number = 2 },
                beatmap = new { id = "42" },
                play = new { accuracy = 0.95, hits = new Dictionary<string, int> { ["300"] = 50 }, hitErrorArray = new[] { 1, 2, 3 } }
            }),
            JsonSerializer.SerializeToElement(new
            {
                toriiProcessId = 456,
                state = new { name = "Play", number = 2 },
                beatmap = new { id = "42" }
            })
        ];
        int index = 0;
        var source = new TosuRealtimeTelemetrySource(_ => Task.FromResult<JsonElement?>(frames[index++]));
        var first = await source.ReadAsync();
        var second = await source.ReadAsync();
        Assert.Equal("torii-local:123", first!.Source);
        Assert.Equal("torii-local:456", second!.Source);
        Assert.Null(second.Sample.Accuracy);
        Assert.Empty(second.Sample.HitErrorArray);
    }

    [Fact]
    public async Task ExistingAnalysisSourceConsumesToriiMapAndCustomRate()
    {
        var commands = new List<string>();
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => 123, (pid, command, hash, token) =>
        {
            commands.Add(command);
            Assert.Equal(123, pid);
            Assert.Equal(command == "beatmap" ? "map-hash" : null, hash);
            return Task.FromResult(Envelope());
        }, fallback);
        using var client = new HttpClient(handler);
        var source = new TosuBeatmapSource(client, new Uri("http://127.0.0.1:24050"));
        TosuBeatmapSnapshot map = await source.GetCurrentAsync();
        Assert.Equal("42", map.Identity.Id);
        Assert.Equal(1.85, map.Rate);
        Assert.Equal(["DT"], map.Mods.ToArray());
        Assert.Contains("Mode:3", map.RawBeatmap);
        _ = await source.GetCurrentAsync();
        Assert.Equal(1, commands.Count(command => command == "beatmap"));
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task UpstreamTrafficUsesExistingTosu()
    {
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => null,
            (_, _, _, _) => throw new InvalidOperationException("Should not contact Torii"), fallback);
        using var client = new HttpClient(handler);
        using HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:24050/json/v2");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, fallback.Calls);
    }

    [Fact]
    public async Task MissingToriiBridgeDoesNotFallBackToLazerOffsets()
    {
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => 123,
            (_, _, _, _) => throw new HttpRequestException("Bridge disabled"), fallback);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://127.0.0.1:24050/json/v2"));
        Assert.Equal(0, fallback.Calls);
    }

    [Theory]
    [InlineData(456)]
    [InlineData(null)]
    public async Task FocusSwitchCannotPairToriiSnapshotWithAnotherClientsFile(int? nextProcess)
    {
        int? selected = 123;
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => selected, (_, _, _, _) => Task.FromResult(Envelope()), fallback);
        using var client = new HttpClient(handler);
        using HttpResponseMessage snapshot = await client.GetAsync("http://127.0.0.1:24050/json/v2");
        selected = nextProcess;
        using HttpResponseMessage file = await client.GetAsync("http://127.0.0.1:24050/files/beatmap/file");
        Assert.Equal(HttpStatusCode.Conflict, file.StatusCode);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task ChangedMapIsRejectedRatherThanDisplayedUnderPreviousIdentity()
    {
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => 123,
            (_, command, _, _) => Task.FromResult(Envelope(error: command == "beatmap" ? "beatmap_changed" : null)), fallback);
        using var client = new HttpClient(handler);
        using HttpResponseMessage snapshot = await client.GetAsync("http://127.0.0.1:24050/json/v2");
        using HttpResponseMessage file = await client.GetAsync("http://127.0.0.1:24050/files/beatmap/file");
        Assert.Equal(HttpStatusCode.Conflict, file.StatusCode);
    }

    [Fact]
    public async Task CancellationIsPreserved()
    {
        using var fallback = new FallbackHandler();
        using var handler = new ToriiOverlayHttpHandler(() => 123, async (_, _, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Envelope();
        }, fallback);
        using var client = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("http://127.0.0.1:24050/json/v2", cancellation.Token));
    }

    private sealed class FallbackHandler : HttpMessageHandler
    {
        public int Calls
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }
}
