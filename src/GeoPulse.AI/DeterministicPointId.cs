using System.Security.Cryptography;
using System.Text;

namespace GeoPulse.AI
{
    /// <summary>
    /// Детерминированный UUID для идентификатора точки Qdrant. Qdrant PointId — это
    /// UUID или uint64, поэтому читаемый <c>source_ref</c> хэшируется (SHA-256) в
    /// стабильный Guid: повторная индексация того же чанка перезаписывает ту же точку.
    /// </summary>
    public static class DeterministicPointId
    {
        /// <summary>Возвращает стабильный UUID из строкового ключа.</summary>
        public static Guid FromString(string value)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));

            // Берём первые 16 байт и выставляем version/variant (RFC 4122, v5-like),
            // чтобы значение было валидным UUID.
            Span<byte> bytes = stackalloc byte[16];
            hash.AsSpan(0, 16).CopyTo(bytes);
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variant RFC 4122

            return new Guid(bytes);
        }
    }
}
