using HVAKR.Api.Models;

namespace HVAKR.Revit.UI;

public sealed record PendingUpdate(
    string ProjectId, string ProjectName, string PayloadJson, int ExportedSpaceCount, string ExportedSummary, RevitSyncResponse Preview);
