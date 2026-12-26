using HVAKR.Api.Models;
using Newtonsoft.Json;
using Xunit;

namespace HVAKR.Api.Tests;

public class ProjectFilterTests
{
    [Theory]
    [InlineData("""{"organizationName":" Linden ","folderName":"Office","folderPath":"Active / Commercial"}""", "Linden / Active / Commercial")]
    [InlineData("""{"organization":{"name":"Linden"},"folder":{"name":"Office"}}""", "Linden / Office")]
    [InlineData("""{"organization":"Linden","folder":{"path":"Active / Commercial","name":"Office"}}""", "Linden / Active / Commercial")]
    [InlineData("""{"folder":"Office"}""", "Office")]
    [InlineData("""{"organizationName":"Linden"}""", "Linden")]
    [InlineData("""{"organizationName":" ","folder":null}""", null)]
    [InlineData("""{"organization":{},"folder":5}""", null)]
    [InlineData("{}", null)]
    public void Context_uses_available_labels(string json, string? expected)
    {
        var project = JsonConvert.DeserializeObject<ProjectSummary>(json);

        Assert.NotNull(project);
        Assert.Equal(expected, project.ContextLabel);
    }

    [Theory]
    [InlineData("  OFFICE ")]
    [InlineData("24-17")]
    [InlineData("Linden Avenue")]
    [InlineData("project-a")]
    [InlineData("engineering")]
    [InlineData("commercial")]
    public void Filter_matches_each_searchable_field(string query)
    {
        ProjectSummary[] projects =
        [
            new() { Id = "project-b" },
            new()
            {
                Id = "project-a", Number = "24-17", Name = "Office", Address = "410 Linden Avenue",
                OrganizationName = "Linden Engineering", FolderPath = "Active / Commercial",
            },
        ];

        Assert.Same(projects[1], Assert.Single(ProjectFilter.Filter(projects, query)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_filter_keeps_original_order(string? query)
    {
        ProjectSummary[] projects = [new() { Id = "b" }, new() { Id = "a" }];

        Assert.Equal(projects, ProjectFilter.Filter(projects, query));
    }

    [Fact]
    public void Filter_returns_no_matches_for_empty_or_unrelated_projects()
    {
        Assert.Empty(ProjectFilter.Filter([], "office"));
        Assert.Empty(ProjectFilter.Filter([new() { Id = "linden" }], "office"));
    }
}
