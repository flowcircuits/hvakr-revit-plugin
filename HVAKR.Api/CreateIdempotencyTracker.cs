using System.Security.Cryptography;
using System.Text;

namespace HVAKR.Api;

public sealed class CreateIdempotencyTracker
{
    private string? _pendingPayloadHash;
    private string? _pendingKey;

    public string GetOrCreateKey(string payloadJson)
    {
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
        if (payloadHash == _pendingPayloadHash && _pendingKey is not null)
        {
            return _pendingKey;
        }

        _pendingPayloadHash = payloadHash;
        _pendingKey = Guid.NewGuid().ToString("D");
        return _pendingKey;
    }

    public void MarkSucceeded()
    {
        _pendingPayloadHash = null;
        _pendingKey = null;
    }
}
