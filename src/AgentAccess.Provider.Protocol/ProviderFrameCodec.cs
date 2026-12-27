using System.Buffers.Binary;
using System.Text.Json;

namespace AgentAccess.Provider.Protocol;

public static class ProviderFrameCodec
{
    public static async Task WriteAsync(
        Stream stream,
        ProviderEnvelope envelope,
        int maximumFrameBytes = ProviderProtocolConstants.DefaultMaxFrameBytes,
        CancellationToken cancellationToken = default,
        Action? onWriteStarting = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ProviderProtocolValidator.ValidateEnvelope(envelope, maximumFrameBytes);

        var payload = JsonSerializer.SerializeToUtf8Bytes(
            envelope,
            ProviderJson.CreateOptions());
        if (payload.Length <= 0 || payload.Length > maximumFrameBytes)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_TOO_LARGE",
                $"Provider frame length {payload.Length} exceeds the bounded limit.");
        }

        var header = new byte[ProviderProtocolConstants.HeaderLength];
        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(0, 4),
            ProviderProtocolConstants.FrameMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header.AsSpan(4, 2),
            ProviderProtocolConstants.FrameVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), payload.Length);

        onWriteStarting?.Invoke();
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProviderEnvelope?> ReadAsync(
        Stream stream,
        int maximumFrameBytes = ProviderProtocolConstants.DefaultMaxFrameBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maximumFrameBytes is < 1024
            or > ProviderProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFrameBytes));
        }

        var header = new byte[ProviderProtocolConstants.HeaderLength];
        var first = await stream.ReadAsync(
            header.AsMemory(0, 1),
            cancellationToken).ConfigureAwait(false);
        if (first == 0)
        {
            return null;
        }

        await ReadExactlyAsync(
            stream,
            header.AsMemory(1),
            cancellationToken).ConfigureAwait(false);

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4, 2));
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6, 2));
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));

        if (magic != ProviderProtocolConstants.FrameMagic)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_MAGIC_INVALID",
                "Provider frame magic did not match the private protocol.");
        }

        if (version != ProviderProtocolConstants.FrameVersion)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_VERSION_INVALID",
                $"Unsupported provider frame version '{version}'.");
        }

        if (flags != 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_FLAGS_INVALID",
                "Provider frame contained unsupported flags.");
        }

        if (length <= 0 || length > maximumFrameBytes)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_LENGTH_INVALID",
                $"Provider frame length '{length}' is invalid or exceeds the limit.");
        }

        var payload = new byte[length];
        await ReadExactlyAsync(stream, payload, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var envelope = JsonSerializer.Deserialize<ProviderEnvelope>(
                payload,
                ProviderJson.CreateOptions())
                ?? throw new ProviderProtocolException(
                    "PROVIDER_FRAME_NULL",
                    "Provider frame deserialized to null.");
            ProviderProtocolValidator.ValidateEnvelope(
                envelope,
                maximumFrameBytes);
            return envelope;
        }
        catch (ProviderProtocolException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new ProviderProtocolException(
                "PROVIDER_FRAME_JSON_INVALID",
                "Provider frame JSON was malformed or violated the strict contract.",
                ex);
        }
    }

    private static async Task ReadExactlyAsync(
        Stream stream,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = await stream.ReadAsync(
                destination[total..],
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_FRAME_TRUNCATED",
                    "The provider disconnected before the current frame completed.");
            }

            total += read;
        }
    }
}
