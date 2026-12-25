using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using HVAKR.Api;

namespace HVAKR.Revit.UI;

public static class DocumentProjectLink
{
    // Do not change: saved RVT files identify their project link by this GUID.
    private static readonly Guid _schemaGuid = new("33daaaf2-ce9a-4a75-b18a-70be2cdafb78");
    private const string _projectIdField = "ProjectId";

    public static string? Read(Document? document)
    {
        if (document is null || document.IsFamilyDocument || document.ProjectInformation is not { } projectInformation ||
            Schema.Lookup(_schemaGuid) is not { } schema)
            return null;

        var entity = projectInformation.GetEntity(schema);
        return entity.IsValid() ? ProjectLinkSelection.Normalize(entity.Get<string>(_projectIdField)) : null;
    }

    public static bool Write(Document document, string? projectId)
    {
        if (document.IsFamilyDocument || document.IsReadOnly || document.ProjectInformation is not { } projectInformation)
            return false;

        projectId = ProjectLinkSelection.Normalize(projectId);
        var schema = Schema.Lookup(_schemaGuid);
        if (schema is null && projectId is null) return true;

        using var transaction = new Transaction(document, projectId is null ? "Unlink HVAKR project" : "Link HVAKR project");
        if (transaction.Start() != TransactionStatus.Started) return false;

        if (projectId is null)
        {
            if (schema is not null) projectInformation.DeleteEntity(schema);
        }
        else
        {
            if (schema is null)
            {
                using var builder = new SchemaBuilder(_schemaGuid);
                builder.SetSchemaName("HVAKRProjectLink");
                builder.SetVendorId("HVAKR");
                builder.SetReadAccessLevel(AccessLevel.Public);
                builder.SetWriteAccessLevel(AccessLevel.Public);
                builder.AddSimpleField(_projectIdField, typeof(string));
                schema = builder.Finish();
            }

            var entity = new Entity(schema);
            entity.Set(_projectIdField, projectId);
            projectInformation.SetEntity(entity);
        }

        return transaction.Commit() == TransactionStatus.Committed;
    }
}
