using System.Security.Cryptography;
using System.Text;

namespace Medinilla.Transport.Webhooks.Delivery;

public static class WebhookHeaders
{
    // Stable event UUID in canonical D format, for consumer deduplication.
    public const string EventId = "X-Medinilla-Event-Id";

    // The wrapper's EventType discriminator.
    public const string EventType = "X-Medinilla-Event-Type";

    // Unix epoch seconds used in the signed input.
    public const string Timestamp = "X-Medinilla-Timestamp";

    // v1=<lowercase hex HMAC-SHA256> over UTF8(timestamp + ".") || exact body bytes.
    public const string Signature = "X-Medinilla-Signature";
}

public static class WebhookSigner
{
    public const string SignatureScheme = "v1";

    public static string ComputeSignature(
        string signingSecret,
        string timestamp,
        ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signedInput = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signedInput, 0);
        body.CopyTo(signedInput.AsSpan(prefix.Length));

        var key = Encoding.UTF8.GetBytes(signingSecret);
        var hash = HMACSHA256.HashData(key, signedInput);

        return $"{SignatureScheme}={Convert.ToHexString(hash).ToLowerInvariant()}";
    }
}