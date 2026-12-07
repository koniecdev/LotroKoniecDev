using System.Buffers.Binary;

namespace LotroKoniecDev.Application.Features.AppUpdating;

/// <summary>
/// Reads the SSH wire format (RFC 4251 §5) that OpenSSH signatures and public keys use. Every read
/// fails instead of throwing, because the bytes come from a release on GitHub.
/// </summary>
internal ref struct SshWireReader
{
    private ReadOnlySpan<byte> _remaining;

    public readonly bool IsAtEnd => _remaining.IsEmpty;

    public bool TryReadBytes(int count, out ReadOnlySpan<byte> bytes)
    {
        if (count < 0 || count > _remaining.Length)
        {
            bytes = default;
            return false;
        }

        bytes = _remaining[..count];
        _remaining = _remaining[count..];
        return true;
    }

    public bool TryReadByte(out byte value)
    {
        value = 0;
        if (!TryReadBytes(1, out ReadOnlySpan<byte> bytes))
        {
            return false;
        }

        value = bytes[0];
        return true;
    }

    public bool TryReadUInt32(out uint value)
    {
        value = 0;
        if (!TryReadBytes(sizeof(uint), out ReadOnlySpan<byte> bytes))
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        return true;
    }

    /// <summary>A <c>string</c>: a 32-bit length, then that many bytes.</summary>
    public bool TryReadString(out ReadOnlySpan<byte> value)
    {
        value = default;
        return TryReadUInt32(out uint length)
               && length <= int.MaxValue
               && TryReadBytes((int)length, out value);
    }

    public SshWireReader(ReadOnlySpan<byte> data)
    {
        _remaining = data;
    }
}
