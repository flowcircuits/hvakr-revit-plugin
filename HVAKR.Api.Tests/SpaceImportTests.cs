using System.Net;
using HVAKR.Api.Models;
using Xunit;

namespace HVAKR.Api.Tests;

public class SpaceImportTests
{
    private const string Project = """
        {
          "id": "p",
          "spaces": {
            "a": { "id": "a", "revitId": "uid-1" },
            "b": { "id": "b", "revitId": "uid-1" },
            "exhaustOnly": { "id": "exhaustOnly", "revitId": "uid-2" },
            "empty": { "id": "empty", "revitId": "uid-3" },
            "drawn": { "id": "drawn" }
          }
        }
        """;

    private const string Calculations = """
        {
          "errors": [{ "name": "Error", "message": "bad duct" }],
          "findings": [],
          "loads": {
            "spaces": {
              "a": { "area": 100, "occupancy": 1, "cooling": { "peak": { "withPlenum": { "loads": { "total": 1000.5 } }, "withoutPlenum": { "loads": { "total": 1 } } } } },
              "b": { "area": 100, "occupancy": 1, "cooling": { "peak": { "withPlenum": { "loads": { "total": 500 } } } } }
            },
            "spaceHeatingLoads": { "a": { "total": 700 }, "b": { "total": 300 } }
          },
          "airflows": {
            "spaces": {
              "a": { "max": { "design": { "supply": 200, "return": 180, "exhaust": 0, "outside": 20, "relief": 0 } } },
              "b": { "max": { "design": { "supply": 100, "return": 90, "exhaust": 0 } } },
              "exhaustOnly": { "max": { "design": { "supply": 0, "return": 0, "exhaust": 70 } } },
              "empty": { "max": { "design": { "supply": 0, "return": 0, "exhaust": 0 } } }
            }
          }
        }
        """;

    [Fact]
    public async Task Results_are_matched_by_revit_id_and_split_spaces_are_added_together()
    {
        var handler = new FakeApi(Project, Calculations);
        using var http = new HttpClient(handler);

        var data = await new Client(http, "key").GetSpaceImportDataAsync("p");

        Assert.Equal(
            ["/v0/projects/p?expand=spaces", "/v0/projects/p/calculations?include=loads,airflows"],
            handler.Requests);
        Assert.Equal(["uid-1", "uid-2"], data.SpacesByRevitId.Keys.Order());
        Assert.Equal(new SpaceResults(1500.5, 1000, 300, 270, 0), data.SpacesByRevitId["uid-1"].Results);
        Assert.Equal(["a", "b"], data.SpacesByRevitId["uid-1"].HvakrSpaceIds);
        Assert.Equal(new SpaceResults(null, null, 0, 0, 70), data.SpacesByRevitId["uid-2"].Results);
        Assert.Equal(1, data.UnlinkedSpaceCount);
        Assert.Equal(1, data.UncalculatedSpaceCount);
        Assert.Equal(1, data.CalculationErrorCount);
    }

    [Fact]
    public void A_split_space_keeps_the_values_that_only_some_parts_have()
    {
        var project = Deserialize<ProjectSpacesResponse>("""
            { "spaces": {
              "a": { "revitId": "uid-1" }, "noCooling": { "revitId": "uid-1" },
              "c": { "revitId": "uid-2" }, "nothing": { "revitId": "uid-2" }
            } }
            """);
        var calculations = Deserialize<CalculationsResponse>("""
            {
              "loads": {
                "spaces": {
                  "a": { "cooling": { "peak": { "withPlenum": { "loads": { "total": 1000 } } } } },
                  "c": { "cooling": { "peak": { "withPlenum": { "loads": { "total": 400 } } } } }
                },
                "spaceHeatingLoads": { "a": { "total": 700 }, "noCooling": { "total": 300 }, "c": { "total": 100 } }
              },
              "airflows": {
                "spaces": {
                  "a": { "max": { "design": { "supply": 200, "return": 180, "exhaust": 0 } } },
                  "noCooling": { "max": { "design": { "supply": 100, "return": 90, "exhaust": 0 } } },
                  "c": { "max": { "design": { "supply": 50, "return": 50, "exhaust": 0 } } },
                  "nothing": { "max": { "design": { "supply": 0, "return": 0, "exhaust": 0 } } }
                }
              }
            }
            """);

        var data = SpaceImportData.Create(project, calculations);

        Assert.Equal(new SpaceResults(null, 1000, 300, 270, 0), data.SpacesByRevitId["uid-1"].Results);
        Assert.Equal(ValueSkip.PartialSplit, Assert.Single(data.SpacesByRevitId["uid-1"].Skipped).Value);
        Assert.Equal(SpaceResults.None, data.SpacesByRevitId["uid-2"].Results);
        Assert.Equal(
            SpaceImportData.Parameters,
            data.SpacesByRevitId["uid-2"].Skipped.Keys.Order());
        Assert.All(data.SpacesByRevitId["uid-2"].Skipped.Values, skip => Assert.Equal(ValueSkip.PartialSplit, skip));
        Assert.Equal(2, data.PartialSpaceCount);
        Assert.Equal(0, data.UncalculatedSpaceCount);
        Assert.Contains("Kept existing values on 2 spaces split in HVAKR, where not every part has results.", data.Notes(0));
    }

    [Fact]
    public void A_load_flagged_as_incomplete_is_not_written()
    {
        var project = Deserialize<ProjectSpacesResponse>("""
            { "spaces": { "noSetpoint": { "revitId": "uid-1" }, "ok": { "revitId": "uid-2" } } }
            """);
        var calculations = Deserialize<CalculationsResponse>("""
            {
              "findings": [
                { "check": "coolingLoadComplete", "entityType": "space", "entityId": "noSetpoint", "severity": "error" }
              ],
              "loads": {
                "spaces": {
                  "noSetpoint": { "cooling": { "peak": { "withPlenum": { "loads": { "total": 250 } } } } },
                  "ok": { "cooling": { "peak": { "withPlenum": { "loads": { "total": 900 } } } } }
                },
                "spaceHeatingLoads": { "noSetpoint": { "total": 700 }, "ok": { "total": 300 } }
              },
              "airflows": {
                "spaces": {
                  "noSetpoint": { "max": { "design": { "supply": 40, "return": 40, "exhaust": 60 } } },
                  "ok": { "max": { "design": { "supply": 100, "return": 90, "exhaust": 0 } } }
                }
              }
            }
            """);

        var data = SpaceImportData.Create(project, calculations);

        Assert.Equal(new SpaceResults(null, 700, null, null, 60), data.SpacesByRevitId["uid-1"].Results);
        Assert.Equal(
            [SpaceParameter.CoolingLoad, SpaceParameter.SupplyAirflow, SpaceParameter.ReturnAirflow],
            data.SpacesByRevitId["uid-1"].Skipped.Keys.Order());
        Assert.All(data.SpacesByRevitId["uid-1"].Skipped.Values, skip => Assert.Equal(ValueSkip.IncompleteLoad, skip));
        Assert.Equal(new SpaceResults(900, 300, 100, 90, 0), data.SpacesByRevitId["uid-2"].Results);
        Assert.Empty(data.SpacesByRevitId["uid-2"].Skipped);
        Assert.Equal(1, data.IncompleteLoadSpaceCount);
        Assert.Equal(0, data.PartialSpaceCount);
        Assert.Contains("Skipped incomplete HVAKR loads and their airflows on 1 space.", data.Notes(0));
    }

    [Fact]
    public void A_space_type_without_a_cooling_setpoint_keeps_the_cooling_load()
    {
        var project = Deserialize<ProjectSpacesResponse>("""
            { "spaces": { "a": { "revitId": "uid-1", "spaceTypeId": "office" } } }
            """);
        var calculations = Deserialize<CalculationsResponse>("""
            {
              "findings": [
                { "check": "spaceTypeSetpoints", "entityType": "spaceType", "entityId": "office", "field": "coolingTemp", "severity": "error" }
              ],
              "loads": {
                "spaces": { "a": { "cooling": { "peak": { "withPlenum": { "loads": { "total": 250 } } } } } },
                "spaceHeatingLoads": { "a": { "total": 700 } }
              },
              "airflows": { "spaces": { "a": { "max": { "design": { "supply": 40, "return": 40, "exhaust": 60 } } } } }
            }
            """);

        var data = SpaceImportData.Create(project, calculations);

        Assert.Equal(new SpaceResults(null, 700, null, null, 60), data.SpacesByRevitId["uid-1"].Results);
        var notes = data.Notes(0);
        Assert.Contains("Skipped incomplete HVAKR loads and their airflows on 1 space.", notes);
        Assert.Contains(notes, note => note.StartsWith("HVAKR has errors in its load inputs"));
    }

    private static T Deserialize<T>(string json) => Newtonsoft.Json.JsonConvert.DeserializeObject<T>(json)!;

    [Fact]
    public async Task A_response_without_the_requested_sections_is_an_error()
    {
        using var http = new HttpClient(new FakeApi(Project, """{ "errors": [], "findings": [] }"""));

        await Assert.ThrowsAsync<Newtonsoft.Json.JsonSerializationException>(
            () => new Client(http, "key").GetSpaceImportDataAsync("p"));
    }

    [Fact]
    public void A_complete_import_has_no_notes()
    {
        var data = new SpaceImportData(new Dictionary<string, LinkedRevitSpace> { ["uid"] = Linked(new(1, 1, 1, 1, 1)) }, 0, 0, 0);

        Assert.Empty(data.Notes(0));
    }

    [Fact]
    public void A_partial_import_explains_what_was_left_out()
    {
        var data = new SpaceImportData(new Dictionary<string, LinkedRevitSpace> { ["uid"] = Linked(new(1, 1, 1, 1, 1)) }, 2, 1, 1);

        Assert.Equal(
            [
                "Not linked to Revit: 2 HVAKR spaces.",
                "No MEP space in this model for 4 linked spaces. Rooms and linked-model spaces can't be written.",
                "No calculated results yet for 1 space.",
                "HVAKR reported 1 calculation error. Check the project before using these values.",
            ],
            data.Notes(4));
    }

    [Fact]
    public void A_project_without_linked_spaces_says_to_send_the_model_first()
    {
        var data = new SpaceImportData(new Dictionary<string, LinkedRevitSpace>(), 5, 0, 0);

        Assert.Equal(["No spaces in this HVAKR project are linked to Revit. Send this model to HVAKR first."], data.Notes(0));
    }

    internal static LinkedRevitSpace Linked(SpaceResults results, params string[] hvakrSpaceIds) =>
        new(hvakrSpaceIds.Length > 0 ? hvakrSpaceIds : ["hvakr"], results, new Dictionary<SpaceParameter, ValueSkip>());

    private sealed class FakeApi(string project, string calculations) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            var body = request.RequestUri.AbsolutePath.EndsWith("/calculations") ? calculations : project;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
