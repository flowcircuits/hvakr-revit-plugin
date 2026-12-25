using Xunit;

namespace HVAKR.Api.Tests;

public class CreateIdempotencyTrackerTests
{
    [Fact]
    public void An_unconfirmed_create_reuses_its_key_for_an_identical_payload()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("""{"revitSpaces":[]}""");

        Assert.Equal(key, tracker.GetOrCreateKey("""{"revitSpaces":[]}"""));
    }

    [Fact]
    public void A_confirmed_create_releases_its_key()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("{}");

        tracker.MarkSucceeded();

        Assert.NotEqual(key, tracker.GetOrCreateKey("{}"));
    }

    [Fact]
    public void A_changed_payload_gets_a_new_key()
    {
        var tracker = new CreateIdempotencyTracker();
        var key = tracker.GetOrCreateKey("""{"projectName":"Office"}""");

        Assert.NotEqual(key, tracker.GetOrCreateKey("""{"projectName":"School"}"""));
    }
}
