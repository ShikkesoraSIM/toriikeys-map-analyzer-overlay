using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace ManiaMapAnalyzerOverlay.Avalonia.Infrastructure.Torii;

internal static class ToriiOverlayClient
{
    internal const int MaximumResponseBytes = 16 * 1024 * 1024;

    internal static async Task<JsonElement> ReadAsync(int processId, string command, string? hash, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        using var pipe = new NamedPipeClientStream(".", $"Torii.Overlay.v1.{processId}", PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(500, timeout.Token).ConfigureAwait(false);
            byte[] request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1,
                command,
                hash
            });
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, request.Length);
            await pipe.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            await pipe.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length <= 0 || length > MaximumResponseBytes)
            {
                throw new InvalidDataException("Torii overlay response exceeds the supported size.");
            }

            byte[] response = new byte[length];
            await pipe.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(response);
            Validate(document.RootElement, processId, DateTimeOffset.UtcNow);
            return document.RootElement.Clone();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or IOException or JsonException)
        {
            throw new ToriiOverlayUnavailableException(
                "Torii local overlay connection failed. Use a build with local overlay support and enable " +
                "Settings > Online > Allow local analysis overlays (Windows). No lazer offsets were used.", exception);
        }
    }

    internal static void Validate(JsonElement root, int processId, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1 ||
            !root.TryGetProperty("processId", out JsonElement pid) || pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out int receivedPid) || receivedPid != processId ||
            !root.TryGetProperty("capturedAt", out JsonElement at) || at.ValueKind != JsonValueKind.String || !at.TryGetDateTimeOffset(out DateTimeOffset capturedAt) ||
            now - capturedAt > TimeSpan.FromSeconds(5) || capturedAt - now > TimeSpan.FromSeconds(1))
        {
            throw new InvalidDataException("Torii overlay protocol, process identity, or snapshot age is invalid.");
        }
    }
}

internal sealed class ToriiOverlayUnavailableException : HttpRequestException
{
    public ToriiOverlayUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
