using HVAKR.Api.Models;
using Xunit;

namespace HVAKR.Api.Tests;

public class MeResponseTests
{
    [Theory]
    [InlineData("team", null, true, true)]
    [InlineData(null, "solo", true, true)]
    [InlineData(null, "solo", null, true)]
    [InlineData(null, null, true, false)]
    [InlineData(" ", " ", true, false)]
    [InlineData(null, null, null, false)]
    [InlineData("team", "solo", false, false)]
    public void Write_access_requires_a_seat_and_no_explicit_api_access_denial(
        string? planLicense, string? userLicense, bool? apiAccess, bool canWrite)
    {
        var me = new MeResponse
        {
            User = new() { License = userLicense },
            Plan = apiAccess is { } access ? new() { License = planLicense, ApiAccess = access } : null,
        };

        Assert.Equal(canWrite, me.CanWriteProjects);
        if (canWrite)
            Assert.Null(me.WriteAccessNotice);
        else if (apiAccess == false)
            Assert.Contains("API access", me.WriteAccessNotice);
        else
            Assert.Contains("active HVAKR seat", me.WriteAccessNotice);
    }

    [Fact]
    public void Organization_summary_prefers_names_and_falls_back_to_domains()
    {
        var me = new MeResponse
        {
            Organizations =
            [
                new() { Name = " Linden Engineering ", Domain = "unused.example" },
                new() { Name = " ", Domain = "oak.example" },
                new(),
            ],
        };

        Assert.Equal("Linden Engineering, oak.example", me.OrganizationSummary);
        Assert.Null(new MeResponse().OrganizationSummary);
    }
}
