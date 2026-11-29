using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using ManiaMapAnalyzerOverlay.Avalonia.Platform;

namespace ManiaMapAnalyzerOverlay.Avalonia.Infrastructure.Torii;

/// <summary>Adapts the local Torii protocol to the existing analysis input, not tosu memory offsets.</summary>
internal sealed class ToriiOverlayHttpHandler : DelegatingHandler
{
    private readonly Func<int?> _selectProcess;
    private readonly Func<int, string, string?, CancellationToken, Task<JsonElement>> _read;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int? _snapshotProcess;
    private string? _snapshotHash;
    private string? _cachedMap;
    private string? _cachedMapHash;
    private int? _cachedMapProcess;

    public ToriiOverlayHttpHandler()
        : this(SelectProcess, ToriiOverlayClient.ReadAsync, new HttpClientHandler())
    {
    }

    internal ToriiOverlayHttpHandler(Func<int?> selectProcess,
        Func<int, string, string?, CancellationToken, Task<JsonElement>> read, HttpMessageHandler fallback)
        : base(fallback)
    {
        _selectProcess = selectProcess;
        _read = read;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (request.Method != HttpMethod.Get || path is not ("/json/v2" or "/files/beatmap/file"))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int? selected = _selectProcess();
            if (selected is null)
            {
                // A Torii map must never be paired with an upstream map file after a focus switch.
                if (path == "/files/beatmap/file" && _snapshotProcess is not null)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                _snapshotProcess = null;
                _snapshotHash = null;
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }

            bool snapshot = path == "/json/v2";
            if (!snapshot && (selected != _snapshotProcess || string.IsNullOrEmpty(_snapshotHash)))
            {
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            if (!snapshot && _cachedMap is not null && _cachedMapHash == _snapshotHash && _cachedMapProcess == selected)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_cachedMap, System.Text.Encoding.UTF8, "text/plain")
                };
            }

            JsonElement envelope = await _read(selected.Value, snapshot ? "snapshot" : "beatmap",
                snapshot ? null : _snapshotHash, cancellationToken).ConfigureAwait(false);
            ToriiOverlayClient.Validate(envelope, selected.Value, DateTimeOffset.UtcNow);
            if (envelope.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String)
            {
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            if (snapshot)
            {
                if (!envelope.TryGetProperty("payload", out JsonElement payload) || payload.ValueKind != JsonValueKind.Object ||
                    !envelope.TryGetProperty("hash", out JsonElement hash) || hash.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException("Torii overlay snapshot has no valid map payload.");
                }

                _snapshotProcess = selected;
                _snapshotHash = hash.GetString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload.GetRawText(), System.Text.Encoding.UTF8, "application/json")
                };
            }

            if (!envelope.TryGetProperty("hash", out JsonElement mapHash) || mapHash.GetString() != _snapshotHash ||
                !envelope.TryGetProperty("rawBeatmap", out JsonElement raw) || raw.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("Torii returned a different map or no beatmap file.");
            }

            _cachedMap = raw.GetString()!;
            _cachedMapHash = _snapshotHash;
            _cachedMapProcess = selected;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_cachedMap, System.Text.Encoding.UTF8, "text/plain")
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private static int? SelectProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        Process[] processes = GameProcessNames.GetProcesses();
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
            Process? active = processes.FirstOrDefault(process => process.Id == foreground);
            if (active is not null)
            {
                return IsTorii(active.ProcessName) ? active.Id : null;
            }

            Process[] torii = processes.Where(process => IsTorii(process.ProcessName)).ToArray();
            if (torii.Length == 0)
            {
                return null;
            }

            if (torii.Length == 1 && processes.Length == 1)
            {
                return torii[0].Id;
            }

            throw new ToriiOverlayUnavailableException("Torii overlay: multiple game clients are open. Focus the game to select its data source.");
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static bool IsTorii(string name) =>
        string.Equals(name, "Torii", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "osu-torii", StringComparison.OrdinalIgnoreCase);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
