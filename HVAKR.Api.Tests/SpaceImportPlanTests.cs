using Xunit;
using static HVAKR.Api.Tests.SpaceImportTests;

namespace HVAKR.Api.Tests;

public class SpaceImportPlanTests
{
    private static readonly string[] Names =
        ["Design Cooling Load", "Design Heating Load", "Specified Supply Airflow", "Specified Return Airflow", "Specified Exhaust Airflow"];

    private static string Imperial(SpaceParameter parameter, double value, bool precise) =>
        $"{value.ToString(precise ? "0.000" : "0", System.Globalization.CultureInfo.InvariantCulture)} {(parameter is SpaceParameter.CoolingLoad or SpaceParameter.HeatingLoad ? "Btu/h" : "CFM")}";

    private static ModelSpace Space(
        string label, double?[] values, string? lockedReason = null, SpaceParameter? readOnly = null, string elementId = "1") =>
        new(label, elementId, lockedReason, SpaceImportData.Parameters.ToDictionary(
            parameter => parameter,
            parameter => new ModelParameter(Names[(int)parameter], values[(int)parameter], parameter == readOnly)));

    private static SpaceImportData Data(Dictionary<string, LinkedRevitSpace> spaces) => new(spaces, 0, 0, 0);

    [Fact]
    public void The_plan_lists_existing_and_proposed_values_and_leaves_matching_values_out()
    {
        var data = Data(new() { ["uid-1"] = Linked(new(1500, 1000, 300, 270, 0)) });
        var model = new Dictionary<string, ModelSpace> { ["uid-1"] = Space("101 — Office", [1200, 1000, null, 270, 0]) };

        var plan = SpaceImportPlan.Create(data, model, Imperial);

        var space = Assert.Single(plan.Spaces);
        Assert.Equal("101 — Office", space.Label);
        Assert.Null(space.SplitNote);
        Assert.Equal(
            ["Design Cooling Load: 1200 Btu/h → 1500 Btu/h", "Specified Supply Airflow: Not set → 300 CFM"],
            space.Values.Select(value => $"{value.Name}: {value.Change}"));
        Assert.Equal(
            [
                new PlannedWrite("uid-1", "101 — Office", "Design Cooling Load", SpaceParameter.CoolingLoad, 1500),
                new PlannedWrite("uid-1", "101 — Office", "Specified Supply Airflow", SpaceParameter.SupplyAirflow, 300),
            ],
            plan.Writes);
        Assert.Equal(3, plan.UnchangedCount);
        Assert.Equal("2 values will change on 1 MEP space. 3 values already match.", plan.Summary);
        Assert.Equal("Updated 2 values on 1 MEP space. Use Undo in Revit to revert.", plan.AppliedMessage);
    }

    [Fact]
    public void A_split_space_shows_the_total_of_its_parts()
    {
        var data = Data(new() { ["uid-1"] = Linked(new(1500, null, null, null, null), "a", "b", "c") });
        var model = new Dictionary<string, ModelSpace> { ["uid-1"] = Space("204 — Conference", [0, 0, 0, 0, 0]) };

        var plan = SpaceImportPlan.Create(data, model, Imperial);

        var space = Assert.Single(plan.Spaces);
        Assert.Equal("Totals of the 3 HVAKR spaces it is split into", space.SplitNote);
        Assert.Equal("0 Btu/h → 1500 Btu/h", Assert.Single(space.Values).Change);
    }

    [Fact]
    public void Skipped_values_show_why_they_are_kept()
    {
        var data = Data(new()
        {
            ["split"] = new(["a", "b"], new(null, 900, null, null, null),
                new Dictionary<SpaceParameter, ValueSkip> { [SpaceParameter.CoolingLoad] = ValueSkip.PartialSplit }),
            ["incomplete"] = new(["c"], new(null, null, null, null, 60), new Dictionary<SpaceParameter, ValueSkip>
            {
                [SpaceParameter.CoolingLoad] = ValueSkip.IncompleteLoad,
                [SpaceParameter.SupplyAirflow] = ValueSkip.IncompleteLoad,
            }),
            ["readOnly"] = Linked(new(null, null, 120, null, null)),
            ["borrowed"] = Linked(new(800, null, null, null, null)),
        });
        var model = new Dictionary<string, ModelSpace>
        {
            ["split"] = Space("A", [500, 900, 0, 0, 0]),
            ["incomplete"] = Space("B", [0, 0, 0, 0, 0]),
            ["readOnly"] = Space("C", [0, 0, 100, 0, 0], readOnly: SpaceParameter.SupplyAirflow),
            ["borrowed"] = Space("D", [700, 0, 0, 0, 0], lockedReason: "Borrowed by Jordan in the central model."),
        };

        var plan = SpaceImportPlan.Create(data, model, Imperial);

        Assert.Equal(
            [
                "A: Keeps 500 Btu/h | Not every HVAKR part of this split space has a result.",
                "B: Keeps 0 Btu/h | Incomplete in HVAKR.",
                "B: Keeps 0 CFM | Its load is incomplete in HVAKR.",
                "B: 0 CFM → 60 CFM | ",
                "C: Keeps 100 CFM (HVAKR: 120 CFM) | Read-only in Revit.",
                "D: Keeps 700 Btu/h (HVAKR: 800 Btu/h) | Borrowed by Jordan in the central model.",
            ],
            plan.Spaces.SelectMany(space => space.Values.Select(value => $"{space.Label}: {value.Change} | {value.SkipReason}")));
        Assert.Equal(["incomplete"], plan.Writes.Select(write => write.RevitId));
        Assert.Equal("1 value will change on 1 MEP space. 5 values will be kept. 1 value already matches.", plan.Summary);
    }

    [Fact]
    public void Values_are_compared_and_written_in_data_units()
    {
        var data = Data(new() { ["uid-1"] = Linked(new(3412.14, 1000, 211.888, null, null)) });
        var model = new Dictionary<string, ModelSpace>
        {
            ["uid-1"] = Space("101", [3412.1400000001, 999.0, 211.88799999999, null, null]),
        };
        var formatted = new List<(SpaceParameter, double)>();

        var plan = SpaceImportPlan.Create(data, model, (parameter, value, precise) =>
        {
            formatted.Add((parameter, value));
            return Imperial(parameter, value, precise);
        });

        var write = Assert.Single(plan.Writes);
        Assert.Equal((SpaceParameter.HeatingLoad, 1000.0), (write.Parameter, write.Value));
        Assert.Equal(SpaceParameter.HeatingLoad, Assert.Single(formatted.Select(value => value.Item1).Distinct()));
        Assert.Equal([999.0, 1000.0], formatted.Select(value => value.Item2).Distinct());
        Assert.Equal(2, plan.UnchangedCount);
    }

    [Fact]
    public void A_change_smaller_than_the_display_accuracy_is_shown_precisely()
    {
        var data = Data(new() { ["uid-1"] = Linked(new(null, null, 300.4, 120, null)) });
        var model = new Dictionary<string, ModelSpace> { ["uid-1"] = Space("101", [0, 0, 300, 100, 0]) };

        var plan = SpaceImportPlan.Create(data, model, Imperial);

        Assert.Equal(["300.000 CFM → 300.400 CFM", "100 CFM → 120 CFM"], Assert.Single(plan.Spaces).Values.Select(value => value.Change));
        Assert.Equal(2, plan.Writes.Count);
    }

    [Fact]
    public void Spaces_with_the_same_label_show_their_element_id()
    {
        var data = Data(new()
        {
            ["a"] = Linked(new(100, null, null, null, null)),
            ["b"] = Linked(new(200, null, null, null, null)),
            ["c"] = Linked(new(300, null, null, null, null)),
        });
        var model = new Dictionary<string, ModelSpace>
        {
            ["a"] = Space("101 — Electrical · Level 1", [0, 0, 0, 0, 0], elementId: "3101"),
            ["b"] = Space("101 — Electrical · Level 1", [0, 0, 0, 0, 0], elementId: "3102"),
            ["c"] = Space("101 — Electrical · Level 2", [0, 0, 0, 0, 0], elementId: "3201"),
        };

        var plan = SpaceImportPlan.Create(data, model, Imperial);

        Assert.Equal(
            ["101 — Electrical · Level 1 · ID 3101", "101 — Electrical · Level 1 · ID 3102", "101 — Electrical · Level 2"],
            plan.Spaces.Select(space => space.Label));
        Assert.Equal(
            ["101 — Electrical · Level 1 · ID 3101", "101 — Electrical · Level 1 · ID 3102", "101 — Electrical · Level 2"],
            plan.Writes.Select(write => write.SpaceLabel));
    }

    [Fact]
    public void Spaces_missing_from_the_model_become_a_note()
    {
        var data = Data(new() { ["room"] = Linked(new(1, 1, 1, 1, 1)) });

        var plan = SpaceImportPlan.Create(data, new Dictionary<string, ModelSpace>(), Imperial);

        Assert.Empty(plan.Spaces);
        Assert.Empty(plan.Writes);
        Assert.Equal("No values will change.", plan.Summary);
        Assert.Equal(
            ["No MEP space in this model for 1 linked space. Rooms and linked-model spaces can't be written."],
            plan.Notes);
    }

    [Fact]
    public void An_identical_plan_matches_the_reviewed_one()
    {
        var data = Data(new() { ["uid-1"] = Linked(new(1500, 1000, 300, 270, 0), "a", "b") });
        var model = new Dictionary<string, ModelSpace> { ["uid-1"] = Space("101", [0, 0, 0, 0, 0]) };

        var reviewed = SpaceImportPlan.Create(data, model, Imperial);
        var current = SpaceImportPlan.Create(
            Data(new() { ["uid-1"] = Linked(new(1500, 1000, 300, 270, 0), "b", "a") }),
            new Dictionary<string, ModelSpace> { ["uid-1"] = Space("101", [0, 0, 0, 0, 0]) },
            Imperial);

        Assert.True(current.Matches(reviewed));
    }

    [Theory]
    [InlineData("model value")]
    [InlineData("already matching model value")]
    [InlineData("HVAKR result")]
    [InlineData("split membership")]
    [InlineData("borrowed")]
    [InlineData("read-only")]
    [InlineData("space removed")]
    public void A_change_after_the_preview_invalidates_it(string change)
    {
        var reviewed = SpaceImportPlan.Create(
            Data(new() { ["uid-1"] = Linked(new(1500, 1000, 300, 270, 0), "a", "b") }),
            new Dictionary<string, ModelSpace> { ["uid-1"] = Space("101", [0, 1000, 0, 0, 0]) },
            Imperial);

        var results = change == "HVAKR result" ? new SpaceResults(1600, 1000, 300, 270, 0) : new SpaceResults(1500, 1000, 300, 270, 0);
        var parts = change == "split membership" ? new[] { "a", "c" } : ["a", "b"];
        var values = change switch
        {
            "model value" => new double?[] { 100, 1000, 0, 0, 0 },
            "already matching model value" => [0, 900, 0, 0, 0],
            _ => [0, 1000, 0, 0, 0],
        };
        var model = change == "space removed"
            ? new Dictionary<string, ModelSpace>()
            : new Dictionary<string, ModelSpace>
            {
                ["uid-1"] = Space("101", values,
                    lockedReason: change == "borrowed" ? "Borrowed by Jordan in the central model." : null,
                    readOnly: change == "read-only" ? SpaceParameter.ReturnAirflow : null),
            };

        var current = SpaceImportPlan.Create(Data(new() { ["uid-1"] = Linked(results, parts) }), model, Imperial);

        Assert.False(current.Matches(reviewed));
    }
}
