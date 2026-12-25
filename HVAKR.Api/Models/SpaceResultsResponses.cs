using Newtonsoft.Json.Linq;

namespace HVAKR.Api.Models;

/// <summary><c>GET /v0/projects/{id}?expand=spaces</c>, reduced to what the import needs.</summary>
public class ProjectSpacesResponse
{
    public Dictionary<string, LinkedSpace> Spaces { get; set; } = new();
}

public class LinkedSpace
{
    public string? RevitId { get; set; }
    public string? SpaceTypeId { get; set; }
}

/// <summary>
/// <c>GET /v0/projects/{id}/calculations?include=loads,airflows</c>, keyed by HVAKR space id.
/// Loads are BTU/h and airflows are cfm. The calculator leaves out what it could not evaluate.
/// </summary>
public class CalculationsResponse
{
    public List<JToken> Errors { get; set; } = [];
    public List<CalculationFinding> Findings { get; set; } = [];
    public LoadsSection? Loads { get; set; }
    public AirflowsSection? Airflows { get; set; }
}

/// <summary>A HVAKR Diagnostics finding. <c>EntityId</c> is a space or space type id, depending on the check.</summary>
public class CalculationFinding
{
    public string Check { get; set; } = "";
    public string? EntityId { get; set; }
    public string? Field { get; set; }
}

public class LoadsSection
{
    public Dictionary<string, SpaceLoads> Spaces { get; set; } = new();
    public Dictionary<string, LoadTotal> SpaceHeatingLoads { get; set; } = new();
}

public class SpaceLoads
{
    public CoolingLoads? Cooling { get; set; }
}

public class CoolingLoads
{
    public CoolingPeak Peak { get; set; } = new();
}

public class CoolingPeak
{
    public CoolingPeakCase WithPlenum { get; set; } = new();
}

public class CoolingPeakCase
{
    public LoadTotal Loads { get; set; } = new();
}

public class LoadTotal
{
    public double Total { get; set; }
}

public class AirflowsSection
{
    public Dictionary<string, SpaceAirflows> Spaces { get; set; } = new();
}

public class SpaceAirflows
{
    public MaxAirflows Max { get; set; } = new();
}

public class MaxAirflows
{
    public DesignAirflows Design { get; set; } = new();
}

public class DesignAirflows
{
    public double Supply { get; set; }
    public double Return { get; set; }
    public double Exhaust { get; set; }
}
