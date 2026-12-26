using Newtonsoft.Json;
using Xunit;
using Xunit.Sdk;

namespace HVAKR.Api.Tests;

/// <summary>
/// Integration tests — these hit the real HVAKR API.
/// Set HVAKR_ACCESS_TOKEN (and optionally HVAKR_TEST_PROJECT_ID) to run them.
/// Without the env vars the tests no-op so CI stays green.
/// </summary>
public class ClientTests
{
    private static string? ApiKey => Environment.GetEnvironmentVariable("HVAKR_ACCESS_TOKEN");
    private static string? KnownProjectId => Environment.GetEnvironmentVariable("HVAKR_TEST_PROJECT_ID");

    [Fact]
    public async Task GetProjectsAsync_returns_at_least_one_project()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
            return; // env var not set; skip silently

        using var http = new HttpClient();
        var client = new Client(http, ApiKey);

        var projects = await client.GetProjectsAsync();

        Assert.NotNull(projects);
        Assert.NotEmpty(projects);
    }

    [Fact]
    public async Task GetMeAsync_returns_the_token_owner()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
            return; // env var not set; skip silently

        using var http = new HttpClient();
        var client = new Client(http, ApiKey);

        var me = await client.GetMeAsync();

        Assert.NotNull(me.User);
        Assert.False(string.IsNullOrWhiteSpace(me.User.Id));
        Assert.False(string.IsNullOrWhiteSpace(me.User.Email));
    }

    [Fact]
    public async Task GetProjectDetailsAsync_returns_expected_project()
    {
        if (string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(KnownProjectId))
            return;

        using var http = new HttpClient();
        var client = new Client(http, ApiKey);

        var project = await client.GetProjectDetailsAsync(KnownProjectId);

        Assert.NotNull(project);
        Assert.Equal(KnownProjectId, project!.Id);
        Assert.False(string.IsNullOrWhiteSpace(project.Name), "Project name should not be empty.");
        Assert.NotEqual(0, project.Latitude);
        Assert.NotEqual(0, project.Longitude);
    }

    [Fact]
    public async Task GetProjectsAsync_follows_the_paginated_project_summary_contract()
    {
        var handler = new StubHttpMessageHandler(
            """{"projects":[{"id":"project-a","name":"Alpha","address":"123 Main St"}],"hasMore":true,"nextCursor":"project-a"}""",
            """{"projects":[{"id":"project-b","name":"Beta"}],"hasMore":false,"nextCursor":null}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var projects = await client.GetProjectsAsync();

        Assert.Equal(new[] { "project-a", "project-b" }, projects.Select(project => project.Id));
        Assert.Equal("123 Main St", projects[0].Address);
        Assert.Equal(
            new[]
            {
                "https://api.hvakr.com/v0/projects?limit=100",
                "https://api.hvakr.com/v0/projects?limit=100&cursor=project-a",
            },
            handler.Requests.Select(request => request.RequestUri!.ToString()));
    }

    [Fact]
    public async Task GetProjectsAsync_marks_archived_projects()
    {
        var handler = new StubHttpMessageHandler(
            """{"projects":[{"id":"active","status":"inProgress"},{"id":"archived","status":"archived"},{"id":"no-status"}],"hasMore":false}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var projects = await client.GetProjectsAsync();

        Assert.Equal(new[] { "archived" }, projects.Where(project => project.IsArchived).Select(project => project.Id));
    }

    [Fact]
    public async Task Failed_requests_carry_the_HTTP_status_code()
    {
        var handler = new StubHttpMessageHandler(System.Net.HttpStatusCode.Unauthorized, """{"message":"Invalid API key"}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "expired-token");

        var error = await Assert.ThrowsAsync<HttpRequestException>(client.GetProjectsAsync);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Contains("Invalid API key", error.Message);
    }

    [Fact]
    public async Task A_license_or_plan_rejection_is_classified_as_no_API_access_not_an_invalid_key()
    {
        var handler = new StubHttpMessageHandler(
            System.Net.HttpStatusCode.Forbidden,
            """{"error":{"code":"permission_denied","message":"API access is not included in your plan"}}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "valid-token");

        var error = await Assert.ThrowsAsync<HttpRequestException>(client.GetProjectsAsync);

        Assert.Equal(LoginFailure.NoApiAccess, LoginFailures.Classify(error));
    }

    [Fact]
    public async Task GetProjectDetailsAsync_reads_modular_equipment_mode_metadata()
    {
        var handler = new StubHttpMessageHandler(
            """
            {
              "id": "project-a",
              "name": "Alpha",
              "airflowIncrement": 5,
              "equipmentModes": {
                "cooling_mode": {
                  "id": "cooling_mode",
                  "loadCondition": "COOLING",
                  "name": "Cooling",
                  "description": "Primary cooling mode"
                }
              }
            }
            """);
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var project = await client.GetProjectDetailsAsync("project-a", expand: true)
            ?? throw new XunitException("The stub project response was empty.");

        Assert.Equal(5, project.AirflowIncrement);
        var modes = project.EquipmentModes
            ?? throw new XunitException("The project response had no equipment modes.");
        if (!modes.TryGetValue("cooling_mode", out var mode))
            throw new XunitException("The project response had no cooling mode.");
        Assert.Equal("COOLING", mode.LoadCondition);
        Assert.Equal("Cooling", mode.Name);
        Assert.Equal(
            "https://api.hvakr.com/v0/projects/project-a?expand=true",
            handler.Requests.Single().RequestUri!.ToString());
    }

    [Fact]
    public async Task Revit_writes_use_the_versioned_ingestion_namespace()
    {
        var handler = new StubHttpMessageHandler(
            """{"id":"created","skippedRevitSpaces":[{"uniqueId":"room-1","name":"Lobby","number":"101","reason":"TOO_FEW_BOUNDARY_SEGMENTS"}]}""",
            """
            {
              "id":"project-a",
              "changes":{
                "spaces":{"created":[],"updated":[],"deleted":[]},
                "levels":{"created":[],"updated":[],"deleted":[]}
              },
              "skippedRevitSpaces":[]
            }
            """);
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var created = await client.CreateProjectFromRevitAsync("{}", "create-retry-key");
        var updated = await client.UpdateProjectFromRevitAsync("project-a", "{}");

        Assert.Equal("created", created.Id);
        var skipped = Assert.Single(created.SkippedRevitSpaces);
        Assert.Equal("room-1", skipped.UniqueId);
        Assert.Equal("TOO_FEW_BOUNDARY_SEGMENTS", skipped.Reason);
        Assert.Equal("project-a", updated.Id);
        Assert.False(updated.HasChanges);
        Assert.False(updated.DeletesSpaces);

        Assert.Collection(
            handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://api.hvakr.com/revit/v0/projects", request.RequestUri!.ToString());
                Assert.Equal("create-retry-key", Assert.Single(request.Headers.GetValues("Idempotency-Key")));
            },
            request =>
            {
                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal("https://api.hvakr.com/revit/v0/projects/project-a?commit=true", request.RequestUri!.ToString());
            });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Revit_create_generates_a_key_when_none_is_provided(string? key)
    {
        var handler = new StubHttpMessageHandler("""{"id":"created","skippedRevitSpaces":[]}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var response = key is null
            ? await client.CreateProjectFromRevitAsync("{}")
            : await client.CreateProjectFromRevitAsync("{}", key);

        Assert.Empty(response.SkippedRevitSpaces);
        var request = Assert.Single(handler.Requests);
        Assert.True(Guid.TryParseExact(Assert.Single(request.Headers.GetValues("Idempotency-Key")), "D", out _));
    }

    [Fact]
    public async Task Revit_preview_returns_the_diffs_without_committing()
    {
        var handler = new StubHttpMessageHandler(
            """
            {
              "id":"project-a",
              "changes":{
                "spaces":{
                  "created":[{"after":{"name":"Open Office","number":"201","level":2,"area":300}}],
                  "updated":[{"id":"space-1","before":{"area":120},"after":{"area":150}}],
                  "deleted":[{"id":"space-2","before":{"name":"Storage","number":"110","level":1,"area":80}}]
                },
                "levels":{
                  "created":[{"level":2,"after":{"name":"Second Floor","siteRelativeElevation":144}}],
                  "updated":[{"level":1,"before":{"name":"Entry"},"after":{"name":"Lobby"}}],
                  "deleted":[{"level":-1,"before":{"name":"Basement","siteRelativeElevation":-120}}]
                }
              },
              "skippedRevitSpaces":[{"uniqueId":"room-1","name":"Lobby","number":"101","reason":"TOO_FEW_BOUNDARY_SEGMENTS"}]
            }
            """);
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var preview = await client.PreviewUpdateProjectFromRevitAsync("project-a", """{"revitSpaces":[]}""");

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("https://api.hvakr.com/revit/v0/projects/project-a?commit=false", request.RequestUri!.ToString());
        Assert.Equal("""{"revitSpaces":[]}""", await request.Content!.ReadAsStringAsync());
        Assert.Equal("project-a", preview.Id);
        Assert.True(preview.HasChanges);
        Assert.True(preview.DeletesSpaces);
        Assert.Equal("Open Office", Assert.Single(preview.Changes.Spaces.Created).After.Name);
        Assert.Equal(150d, Assert.Single(preview.Changes.Spaces.Updated).After.Area);
        Assert.Equal("110", Assert.Single(preview.Changes.Spaces.Deleted).Before.Number);
        Assert.Equal(144d, Assert.Single(preview.Changes.Levels.Created).After.SiteRelativeElevation);
        Assert.Equal("Entry", Assert.Single(preview.Changes.Levels.Updated).Before.Name);
        Assert.Equal(-1, Assert.Single(preview.Changes.Levels.Deleted).Level);
        Assert.Equal("Lobby", Assert.Single(preview.SkippedRevitSpaces).Name);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"id":"project-a","changes":{"spaces":{"created":[],"updated":[]},"levels":{"created":[],"updated":[],"deleted":[]}},"skippedRevitSpaces":[]}""")]
    public async Task Revit_preview_rejects_a_missing_diff(string responseBody)
    {
        var handler = new StubHttpMessageHandler(responseBody);
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        await Assert.ThrowsAsync<JsonSerializationException>(() => client.PreviewUpdateProjectFromRevitAsync("project-a", "{}"));
    }

    [Fact]
    public async Task GetMeAsync_reads_the_user_memberships_and_plan()
    {
        var handler = new StubHttpMessageHandler(
            """
            {
              "user":{"id":"user-a","email":"a@example.com","firstName":"Ada","lastName":"Lovelace","license":"team"},
              "organizations":[{"id":"org-a","name":"Linden Engineering","domain":"linden.example","role":7}],
              "plan":{"license":"team","apiAccess":true}
            }
            """);
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var me = await client.GetMeAsync();

        Assert.Equal("/v0/me", handler.Requests.Single().RequestUri!.AbsolutePath);
        Assert.NotNull(me.User);
        Assert.Equal("user-a", me.User.Id);
        Assert.Equal("a@example.com", me.User.Email);
        Assert.Equal("Ada", me.User.FirstName);
        Assert.Equal("Lovelace", me.User.LastName);
        Assert.Equal("team", me.User.License);
        var organization = Assert.Single(me.Organizations);
        Assert.Equal("org-a", organization.Id);
        Assert.Equal("Linden Engineering", organization.Name);
        Assert.Equal("linden.example", organization.Domain);
        Assert.Equal(7, organization.Role);
        Assert.NotNull(me.Plan);
        Assert.Equal("team", me.Plan.License);
        Assert.True(me.Plan.ApiAccess);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"user":null}""")]
    public async Task GetMeAsync_rejects_responses_without_a_user(string body)
    {
        using var http = new HttpClient(new StubHttpMessageHandler(body));
        var client = new Client(http, "test-token");

        await Assert.ThrowsAsync<JsonSerializationException>(client.GetMeAsync);
    }

    private sealed class StubHttpMessageHandler(System.Net.HttpStatusCode statusCode, params string[] responseBodies)
        : HttpMessageHandler
    {
        private readonly Queue<string> _responseBodies = new(responseBodies);

        public StubHttpMessageHandler(params string[] responseBodies)
            : this(System.Net.HttpStatusCode.OK, responseBodies)
        {
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var captured = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
            {
                captured.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (request.Content is { } content)
            {
                captured.Content = new StringContent(await content.ReadAsStringAsync(cancellationToken));
            }

            Requests.Add(captured);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(_responseBodies.Dequeue()),
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var request in Requests)
                {
                    request.Dispose();
                }
            }

            base.Dispose(disposing);
        }
    }
}
