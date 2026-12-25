using Xunit;

namespace HVAKR.Api.Tests;

public class CreateIdempotencyTrackerTests
{
    [Fact]
    public void An_unconfirmed_create_reuses_its_key_for_an_identical_payload()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("model-a", """{"revitSpaces":[]}""");

        Assert.Equal(key, tracker.GetOrCreateKey("model-a", """{"revitSpaces":[]}"""));
    }

    [Fact]
    public void A_confirmed_create_releases_its_key()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("model-a", "{}");

        tracker.MarkSucceeded("model-a");

        Assert.NotEqual(key, tracker.GetOrCreateKey("model-a", "{}"));
    }

    [Fact]
    public void A_changed_payload_gets_a_new_key()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("model-a", """{"projectName":"Office"}""");

        Assert.NotEqual(key, tracker.GetOrCreateKey("model-a", """{"projectName":"School"}"""));
    }

    [Fact]
    public void Documents_with_identical_payloads_keep_independent_pending_keys()
    {
        var tracker = new CreateIdempotencyTracker();
        var firstKey = tracker.GetOrCreateKey("model-a", "{}");
        var secondKey = tracker.GetOrCreateKey("model-b", "{}");

        Assert.NotEqual(firstKey, secondKey);
        Assert.Equal(firstKey, tracker.GetOrCreateKey("model-a", "{}"));
        tracker.MarkSucceeded("model-b");
        Assert.Equal(firstKey, tracker.GetOrCreateKey("model-a", "{}"));
        Assert.NotEqual(secondKey, tracker.GetOrCreateKey("model-b", "{}"));
    }
}
