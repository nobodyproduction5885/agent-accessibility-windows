using System.Buffers.Binary;
using System.Text.Json;

namespace AgentAccess.External.Protocol;

public static class ExternalFrameCodec
{
    public static async ValueTask WriteAsync(
        Stream stream,
        ExternalEnvelope envelope,
        int maximumFrameBytes =
            ExternalProtocolConstants.DefaultMaximumFrameBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(envelope);
        ValidateMaximum(maximumFrameBytes);
        ExternalProtocolValidator.ValidateEnvelope(envelope);

        byte[] payload;
        try
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(
                envelope,
                ExternalJson.Options);
        }
        catch (JsonException ex)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_SERIALIZATION_FAILED",
                "The external message could not be serialized.",
                ex);
        }

        if (payload.Length == 0 || payload.Length > maximumFrameBytes)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_FRAME_TOO_LARGE",
                "The external frame exceeds its bounded size.");
        }

        var header = new byte[ExternalProtocolConstants.HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(0, 4),
            ExternalProtocolConstants.FrameMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header.AsSpan(4, 2),
            ExternalProtocolConstants.WireVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(
            header.AsSpan(6, 2),
            0);
        BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(8, 4),
            payload.Length);

        await stream.WriteAsync(header, cancellationToken)
            .ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken)
            .ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public static async ValueTask<ExternalEnvelope?> ReadAsync(
        Stream stream,
        int maximumFrameBytes =
            ExternalProtocolConstants.DefaultMaximumFrameBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaximum(maximumFrameBytes);
        var header = new byte[ExternalProtocolConstants.HeaderBytes];
        if (!await TryReadExactAsync(
                stream,
                header,
                allowCleanEof: true,
                cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(
                header.AsSpan(0, 4))
            != ExternalProtocolConstants.FrameMagic)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_FRAME_MAGIC_INVALID",
                "The external frame magic is invalid.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(
                header.AsSpan(4, 2))
            != ExternalProtocolConstants.WireVersion)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_PROTOCOL_MISMATCH",
                "The external wire version is unsupported.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(
                header.AsSpan(6, 2)) != 0)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_FRAME_FLAGS_INVALID",
                "The external frame contains unsupported flags.");
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(
            header.AsSpan(8, 4));
        if (length <= 0 || length > maximumFrameBytes)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_FRAME_TOO_LARGE",
                "The external frame length is invalid or exceeds its bound.");
        }

        var payload = new byte[length];
        _ = await TryReadExactAsync(
            stream,
            payload,
            allowCleanEof: false,
            cancellationToken).ConfigureAwait(false);
        try
        {
            var envelope = JsonSerializer.Deserialize<ExternalEnvelope>(
                payload,
                ExternalJson.Options)
                ?? throw new ExternalProtocolException(
                    "EXTERNAL_MESSAGE_INVALID",
                    "The external message deserialized to null.");
            ExternalProtocolValidator.ValidateEnvelope(envelope);
            return envelope;
        }
        catch (ExternalProtocolException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_MESSAGE_INVALID",
                "The external message JSON is invalid.",
                ex);
        }
    }

    private static async ValueTask<bool> TryReadExactAsync(
        Stream stream,
        Memory<byte> buffer,
        bool allowCleanEof,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(
                buffer[offset..],
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0 && allowCleanEof)
                {
                    return false;
                }

                throw new ExternalProtocolException(
                    "EXTERNAL_FRAME_TRUNCATED",
                    "The external frame ended before its declared length.");
            }

            offset += read;
        }

        return true;
    }

    private static void ValidateMaximum(int maximumFrameBytes)
    {
        if (maximumFrameBytes is < 1024
            or > ExternalProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumFrameBytes));
        }
    }
}
