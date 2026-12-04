using System.Buffers.Binary;
using System.Security.Cryptography;
using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Infrastructure.Tickets;

/// <summary>
/// 16 bytes from <see cref="RandomNumberGenerator"/>, written as 26 characters of Crockford Base32 without padding
/// (research R61; data-model.md <c>Ticket.Code</c>). Unguessable, carries no personal data, and reads well on a QR code and
/// at the door. Thread-safe.
/// </summary>
public sealed class RandomTicketCodeGenerator : ITicketCodeGenerator
{
    public const string Alphabet = Domain.CheckIns.TicketCodeFormat.Alphabet;

    public const int Length = 26;

    public string NewCode()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var value = BinaryPrimitives.ReadUInt128BigEndian(bytes);

        Span<char> chars = stackalloc char[Length];
        for (var i = Length - 1; i >= 0; i--)
        {
            chars[i] = Alphabet[(int)(value & 31)];
            value >>= 5;
        }

        return new string(chars);
    }
}
