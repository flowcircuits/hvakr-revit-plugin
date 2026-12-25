using HVAKR.Api.Models;
using Xunit;

namespace HVAKR.Api.Tests;

public class RevitSyncResponseTests
{
    [Fact]
    public void Skipped_spaces_alone_are_not_changes()
    {
        var response = new RevitSyncResponse { SkippedRevitSpaces = [new()] };

        Assert.False(response.HasChanges);
        Assert.False(response.DeletesSpaces);
    }

    [Fact]
    public void Level_deletion_is_a_change_but_not_a_space_deletion()
    {
        var response = new RevitSyncResponse();
        response.Changes.Levels.Deleted.Add(new());

        Assert.True(response.HasChanges);
        Assert.False(response.DeletesSpaces);
    }

    [Fact]
    public void Space_deletion_is_a_change()
    {
        var response = new RevitSyncResponse();
        response.Changes.Spaces.Deleted.Add(new());

        Assert.True(response.HasChanges);
        Assert.True(response.DeletesSpaces);
    }

    [Theory]
    [InlineData("101", "Lobby", "101 — Lobby")]
    [InlineData("101", " ", "101")]
    [InlineData(" ", "Lobby", "Lobby")]
    [InlineData(null, null, "Unnamed space")]
    [InlineData(" ", " ", "Unnamed space")]
    public void Space_labels_use_the_available_fields(string? number, string? name, string label) =>
        Assert.Equal(label, RevitSyncFormatting.FormatSpaceLabel(number, name));
}
