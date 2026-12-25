using System.Security.Cryptography;
using System.Text;

namespace HVAKR.Api;

public sealed class CreateIdempotencyTracker
{
    private readonly Dictionary<string, (string PayloadHash, string Key)> _pendingKeys = new();

    public string GetOrCreateKey(string documentKey, string payloadJson)
    {
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
        if (_pendingKeys.TryGetValue(documentKey, out var pending) && pending.PayloadHash == payloadHash)
        {
            return pending.Key;
        }

        var key = Guid.NewGuid().ToString("D");
        _pendingKeys[documentKey] = (payloadHash, key);
        return key;
    }

    public void MarkSucceeded(string documentKey) => _pendingKeys.Remove(documentKey);
}
