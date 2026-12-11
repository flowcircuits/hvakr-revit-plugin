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

        Assert.False(string.IsNullOrWhiteSpace(me.Id));
        Assert.False(string.IsNullOrWhiteSpace(me.Email));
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
        var handler = new StubHttpMessageHandler("""{"id":"created"}""", """{"id":"project-a"}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var created = await client.CreateProjectFromRevitAsync("{}");
        await client.UpdateProjectFromRevitAsync("project-a", "{}");

        // The pane reads the new project's id from this body to select it after a create.
        Assert.Equal("""{"id":"created"}""", created);

        Assert.Collection(
            handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://api.hvakr.com/revit/v0/projects", request.RequestUri!.ToString());
            },
            request =>
            {
                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal("https://api.hvakr.com/revit/v0/projects/project-a?commit=true", request.RequestUri!.ToString());
            });
    }

    [Fact]
    public async Task GetMeAsync_reads_the_user_from_the_me_response()
    {
        var handler = new StubHttpMessageHandler(
            """{"user":{"id":"user-a","email":"a@example.com","firstName":"Ada","lastName":"Lovelace"},"organizations":[]}""");
        using var http = new HttpClient(handler);
        var client = new Client(http, "test-token");

        var me = await client.GetMeAsync();

        Assert.Equal("/v0/me", handler.Requests.Single().RequestUri!.AbsolutePath);
        Assert.Equal("user-a", me.Id);
        Assert.Equal("a@example.com", me.Email);
        Assert.Equal("Ada", me.FirstName);
        Assert.Equal("Lovelace", me.LastName);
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

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new HttpRequestMessage(request.Method, request.RequestUri));
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(_responseBodies.Dequeue()),
            });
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
