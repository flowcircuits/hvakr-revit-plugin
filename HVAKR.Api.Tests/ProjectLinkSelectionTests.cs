using Xunit;

namespace HVAKR.Api.Tests;

public class ProjectLinkSelectionTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t\r\n", null)]
    [InlineData("  Project-A  ", "Project-A")]
    public void NormalizeTrimsIdsAndTreatsBlankAsUnlinked(string? input, string? expected) =>
        Assert.Equal(expected, ProjectLinkSelection.Normalize(input));

    [Theory]
    [InlineData(" B ", "A", ProjectLinkState.Linked, "B")]
    [InlineData("B", null, ProjectLinkState.Linked, "B")]
    [InlineData(null, "B", ProjectLinkState.Unlinked, "B")]
    [InlineData(" ", "stale", ProjectLinkState.Unlinked, "A")]
    [InlineData(null, null, ProjectLinkState.Unlinked, "A")]
    [InlineData("missing", "B", ProjectLinkState.Missing, "B")]
    [InlineData("b", null, ProjectLinkState.Missing, "A")]
    [InlineData("missing", "stale", ProjectLinkState.Missing, "A")]
    public void ResolvePrefersTheLinkThenTheCurrentSelectionThenTheFirstProject(
        string? linkedId, string? currentId, ProjectLinkState state, string selectedId) =>
        Assert.Equal((state, selectedId), ProjectLinkSelection.Resolve(linkedId, ["A", "B"], currentId));

    [Theory]
    [InlineData("B", "B")]
    [InlineData("unavailable", "A")]
    [InlineData(null, "A")]
    public void ResolveCanPreferAnAvailableSelectionWithoutChangingTheLink(string? preferredId, string selectedId) =>
        Assert.Equal((ProjectLinkState.Linked, selectedId),
            ProjectLinkSelection.Resolve("A", ["A", "B"], preferredId, preferSelectedId: true));

    [Theory]
    [InlineData(null, ProjectLinkState.Unlinked)]
    [InlineData("missing", ProjectLinkState.Missing)]
    public void ResolveSelectsNothingWhenTheAccountHasNoProjects(string? linkedId, ProjectLinkState state) =>
        Assert.Equal((state, (string?)null), ProjectLinkSelection.Resolve(linkedId, [], "stale"));
}
