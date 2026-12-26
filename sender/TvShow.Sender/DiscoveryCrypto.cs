using System.Security.Cryptography;
using System.Text;

namespace TvShow.Sender;

/// <summary>
/// Authenticated encryption for discovery datagrams:
///   "TVS1" | 12-byte GCM nonce | ciphertext | 16-byte GCM tag
/// The key is embedded in both apps; this protects discovery from passive LAN
/// sniffing and packet forgery, but is not a substitute for per-user pairing.
/// </summary>
internal static class DiscoveryCrypto
{
    private static readonly byte[] Magic = { 0x54, 0x56, 0x53, 0x31 }; // TVS1
    private static readonly byte[] Key = Convert.FromHexString(
        "08eb5a5139c8c3e66d0c00f0e7f94be6c67d0efda60120ef11940976269b2e03");
    private static readonly byte[] Aad = Encoding.ASCII.GetBytes("TVSHOW-DISC-AESGCM-V1");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 16;

    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        var packet = new byte[HeaderSize + plaintext.Length + TagSize];
        Magic.CopyTo(packet, 0);
        RandomNumberGenerator.Fill(packet.AsSpan(4, NonceSize));
        using var aes = new AesGcm(Key, TagSize);
        aes.Encrypt(packet.AsSpan(4, NonceSize), plaintext,
            packet.AsSpan(HeaderSize, plaintext.Length),
            packet.AsSpan(HeaderSize + plaintext.Length, TagSize), Aad);
        return packet;
    }

    public static bool TryDecrypt(byte[] packet, int offset, int length, out string plaintext)
    {
        plaintext = "";
        if (length < HeaderSize + TagSize) return false;
        if (packet[offset] != Magic[0] || packet[offset + 1] != Magic[1] ||
            packet[offset + 2] != Magic[2] || packet[offset + 3] != Magic[3]) return false;
        int cipherLength = length - HeaderSize - TagSize;
        byte[] clear = new byte[cipherLength];
        try
        {
            using var aes = new AesGcm(Key, TagSize);
            aes.Decrypt(packet.AsSpan(offset + 4, NonceSize),
                packet.AsSpan(offset + HeaderSize, cipherLength),
                packet.AsSpan(offset + HeaderSize + cipherLength, TagSize),
                clear, Aad);
            plaintext = Encoding.UTF8.GetString(clear);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
