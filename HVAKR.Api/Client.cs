using System.Net.Http.Headers;
using System.Text;
using HVAKR.Api.Models;
using Newtonsoft.Json;

namespace HVAKR.Api;

/// <summary>
/// Thin wrapper around the HVAKR REST API.
/// One instance per logged-in user — the API key is captured at construction.
/// </summary>
public sealed class Client(HttpClient httpClient, string apiKey)
{
    private const string ApiRoot = "https://api.hvakr.com";

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly string _apiKey = !string.IsNullOrWhiteSpace(apiKey)
        ? apiKey
        : throw new ArgumentException("API key is required.", nameof(apiKey));

    public async Task<List<ProjectSummary>> GetProjectsAsync()
    {
        var projects = new List<ProjectSummary>();
        string? cursor = null;

        do
        {
            var path = "/v0/projects?limit=100";
            if (cursor is not null)
            {
                path += $"&cursor={Uri.EscapeDataString(cursor)}";
            }

            using var response = await SendAsync(HttpMethod.Get, path).ConfigureAwait(false);
            var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var page = JsonConvert.DeserializeObject<ProjectListResponse>(content)
                ?? throw new JsonSerializationException("The project list response was empty.");
            if (page.Projects.Any(project => string.IsNullOrWhiteSpace(project.Id)))
            {
                throw new JsonSerializationException("A project list item is missing its id.");
            }

            projects.AddRange(page.Projects);
            if (!page.HasMore)
            {
                break;
            }

            cursor = !string.IsNullOrWhiteSpace(page.NextCursor)
                ? page.NextCursor
                : throw new JsonSerializationException("The project list response hasMore=true but no nextCursor.");
        }
        while (true);

        return projects;
    }

    public async Task<MeResponse> GetMeAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/v0/me").ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var me = JsonConvert.DeserializeObject<MeResponse>(content);
        return me?.User is not null
            ? me
            : throw new JsonSerializationException("The /me response was empty.");
    }

    public async Task<ProjectDetails?> GetProjectDetailsAsync(string projectId, bool expand = false)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("Project ID is required.", nameof(projectId));

        var path = expand ? $"/v0/projects/{projectId}?expand=true" : $"/v0/projects/{projectId}";
        using var response = await SendAsync(HttpMethod.Get, path).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        return JsonConvert.DeserializeObject<ProjectDetails>(content);
    }

    /// <summary>Calculated loads and airflows of a project, matched to Revit elements.</summary>
    public async Task<SpaceImportData> GetSpaceImportDataAsync(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("Project ID is required.", nameof(projectId));

        var path = $"/v0/projects/{Uri.EscapeDataString(projectId)}";
        var project = await GetAsync<ProjectSpacesResponse>($"{path}?expand=spaces").ConfigureAwait(false);
        var calculations = await GetAsync<CalculationsResponse>($"{path}/calculations?include=loads,airflows").ConfigureAwait(false);
        if (calculations.Loads is null || calculations.Airflows is null)
            throw new JsonSerializationException("The calculations response is missing loads or airflows.");

        return SpaceImportData.Create(project, calculations);
    }

    private async Task<T> GetAsync<T>(string path)
        where T : class
    {
        using var response = await SendAsync(HttpMethod.Get, path).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonConvert.DeserializeObject<T>(content)
            ?? throw new JsonSerializationException($"The response to {path} was empty.");
    }

    public Task<RevitCreateResponse> CreateProjectFromRevitAsync(string revitPayloadJson, string? idempotencyKey = null) =>
        SendRevitPayloadAsync<RevitCreateResponse>(HttpMethod.Post, "/revit/v0/projects", revitPayloadJson,
            string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("D") : idempotencyKey);

    public Task<RevitSyncResponse> PreviewUpdateProjectFromRevitAsync(string projectId, string revitPayloadJson) =>
        SyncProjectFromRevitAsync(projectId, revitPayloadJson, commit: false);

    public Task<RevitSyncResponse> UpdateProjectFromRevitAsync(string projectId, string revitPayloadJson) =>
        SyncProjectFromRevitAsync(projectId, revitPayloadJson, commit: true);

    private Task<RevitSyncResponse> SyncProjectFromRevitAsync(string projectId, string revitPayloadJson, bool commit)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("Project ID is required.", nameof(projectId));

        return SendRevitPayloadAsync<RevitSyncResponse>(HttpMethod.Patch,
            $"/revit/v0/projects/{Uri.EscapeDataString(projectId)}?commit={(commit ? "true" : "false")}", revitPayloadJson);
    }

    private async Task<T> SendRevitPayloadAsync<T>(HttpMethod method, string path, string payloadJson, string? idempotencyKey = null)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            throw new ArgumentException("Payload is required.", nameof(payloadJson));

        using var response = await SendAsync(method, path, new StringContent(payloadJson, Encoding.UTF8, "application/json"), idempotencyKey)
            .ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonConvert.DeserializeObject<T>(content)
            ?? throw new JsonSerializationException("The Revit API response was empty.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, ApiRoot + path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (content is not null)
        {
            request.Content = content;
        }

        var response = await _httpClient.SendAsync(request).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        // The HVAKR API holds the real logic, so its error body is the useful diagnostic
        // (validation messages, permission reasons). EnsureSuccessStatusCode would throw it away.
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var detail = string.IsNullOrWhiteSpace(body) ? response.ReasonPhrase : body.Trim();
            throw new HttpRequestException(
                $"HVAKR API {method} {path} failed: {(int)response.StatusCode} {response.ReasonPhrase}. {detail}",
                null,
                response.StatusCode);
        }
    }
}
