using ArcGIS.Core.Data;
using ArcGIS.Core.Data.DDL;
using DataCatalague.Api.Domain;
using S100FC;
using S100FC.S840.FeatureTypes;

namespace DataCatalague.Api.Repositories;

public partial class DispatchRepository
{
    internal const string WorkspaceOwnerField = "locked_by";

    private void PrepareWorkspaceLockSchema(bool isMobile) {
        using var connector = this.createGeodatabase();
        var syntax = connector.GetSQLSyntax();
        FeatureClassDescription update;
        var definitions = connector.GetDefinitions<FeatureClassDefinition>();
        try {
            var surface = definitions.SingleOrDefault(d => string.Equals(syntax.ParseTableName(d.GetName()).Item3, "surface", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Workspace lock schema requires the surface feature class.");
            if (ValidateWorkspaceOwnerField(surface)) { return; }
            if (!isMobile) {
                throw new InvalidOperationException("Prepare the nullable locked_by text field on surface before starting the API.");
            }
            var current = new FeatureClassDescription(surface);
            var fields = current.FieldDescriptions.ToList();
            fields.Add(new FieldDescription(WorkspaceOwnerField, FieldType.String) {
                Length = WorkspaceAccount.MaximumLength,
                IsNullable = true,
            });
            update = new FeatureClassDescription(current.Name, fields, current.ShapeDescription);
        }
        finally {
            // Release native definition handles before requesting the exclusive schema lock.
            foreach (var definition in definitions) { definition.Dispose(); }
        }

        var schema = new SchemaBuilder(connector);
        schema.Modify(update);
        if (!schema.Build()) {
            this._logger.LogError("Could not add Workspace lock field. ArcGIS schema errors: {SchemaErrors}.", string.Join("; ", schema.ErrorMessages));
            throw new InvalidOperationException("Could not add the Workspace lock field. Check schema write access and exclusive geodatabase access.");
        }
    }

    private static bool ValidateWorkspaceOwnerField(FeatureClassDefinition definition) {
        var fields = definition.GetFields();
        try {
            var field = fields.SingleOrDefault(f => string.Equals(f.Name, WorkspaceOwnerField, StringComparison.OrdinalIgnoreCase));
            if (field is null) { return false; }
            if (field.FieldType != FieldType.String || !field.IsNullable || !field.IsEditable || field.Length < WorkspaceAccount.MaximumLength
                || field.GetDefaultValue() is not (null or DBNull)) {
                throw new InvalidOperationException("The locked_by field on surface must be editable nullable text with length at least 16 and no non-null default.");
            }
            var subtypes = definition.GetSubtypes();
            try {
                foreach (var subtype in subtypes) {
                    using var domain = field.GetDomain(subtype);
                    if (domain is not null || field.GetDefaultValue(subtype) is not (null or DBNull)) {
                        throw new InvalidOperationException("The locked_by field must have no subtype domain or non-null default.");
                    }
                }
            }
            finally {
                foreach (var subtype in subtypes) { subtype.Dispose(); }
            }
            using var tableDomain = field.GetDomain();
            if (tableDomain is not null) { throw new InvalidOperationException("The locked_by field must have no domain."); }
            return true;
        }
        finally {
            foreach (var field in fields) { field.Dispose(); }
        }
    }

    // The dispatcher executes this batch in one feature-class scope. Each query
    // uses an existing Workspace GlobalID and requests only ownership attributes.
    internal string?[] ReadWorkspaceOwners(IReadOnlyList<(string PipelineId, string Reference)> workspaces, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var owners = new string?[workspaces.Count];
        if (workspaces.Count == 0) { return owners; }
        using var connector = this.createGeodatabase();
        using var surface = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = surface.GetDefinition();
        var globalId = definition.GetGlobalIDField();
        for (var index = 0; index < workspaces.Count; index++) {
            var (pipelineId, reference) = workspaces[index];
            owners[index] = ReadWorkspaceOwner(surface, globalId, pipelineId, reference, cancellationToken);
        }
        return owners;
    }

    internal string?[] SetWorkspaceOwner(string pipelineId, Workspace[] workspaces, Workspace target, string caller, bool claim,
        WorkspaceLockExpectation expectation, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        using var connector = this.createGeodatabase();
        using var surface = connector.OpenDataset<FeatureClass>(this._featureClassDefinitions["surface"].GetName());
        using var definition = surface.GetDefinition();
        var globalId = definition.GetGlobalIDField();
        var owners = new string?[workspaces.Length];
        // Keep the response snapshot, precondition and edit together on the STA
        // dispatcher. ApplyEdits rolls back when validation, Store or cancellation throws.
        connector.ApplyEdits(() => {
            for (var index = 0; index < workspaces.Length; index++) {
                var workspace = workspaces[index];
                if (workspace.GeometryRef == target.GeometryRef) {
                    owners[index] = WithWorkspaceOwnerRow(surface, globalId, pipelineId, workspace.GeometryRef, forUpdate: true, cancellationToken, row => {
                        var current = GetStoredOwner(row);
                        var next = expectation.Resolve(current, caller, claim);
                        if (next != current) {
                            cancellationToken.ThrowIfCancellationRequested();
                            row[WorkspaceOwnerField] = (object?)next ?? DBNull.Value;
                            row.Store();
                        }
                        return next;
                    });
                }
                else {
                    owners[index] = ReadWorkspaceOwner(surface, globalId, pipelineId, workspace.GeometryRef, cancellationToken);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
        });
        return owners;
    }

    private static string? ReadWorkspaceOwner(FeatureClass surface, string globalId, string pipelineId, string reference, CancellationToken cancellationToken) =>
        WithWorkspaceOwnerRow(surface, globalId, pipelineId, reference, forUpdate: false, cancellationToken, GetStoredOwner);

    private static string? WithWorkspaceOwnerRow(FeatureClass surface, string globalId, string pipelineId, string reference,
        bool forUpdate, CancellationToken cancellationToken, Func<Row, string?> action) {
        cancellationToken.ThrowIfCancellationRequested();
        var id = ParseWorkspaceReference(reference);
        var filter = new QueryFilter {
            WhereClause = $"{globalId} = '{id.ToString("B").ToUpperInvariant()}' AND code = '{nameof(WorkspaceCoverage)}'",
        };
        // ArcGIS requires all fields for Row.Store. Owner-only reads leave the polygon unhydrated.
        if (!forUpdate) { filter.SubFields = $"{globalId},code,attributebindings,{WorkspaceOwnerField}"; }
        using var cursor = surface.Search(filter, false);
        if (!cursor.MoveNext()) { throw new InvalidOperationException("Workspace lock coverage is missing."); }
        using var row = cursor.Current;
        if (cursor.MoveNext()) {
            using var duplicate = cursor.Current;
            throw new InvalidOperationException("Duplicate Workspace lock coverage.");
        }
        ValidateWorkspaceOwnerRow(row, id, pipelineId);
        cancellationToken.ThrowIfCancellationRequested();
        return action(row);
    }

    private static void ValidateWorkspaceOwnerRow(Row row, Guid id, string pipelineId) {
        if (row.GetGlobalID() != id || row["code"] is not nameof(WorkspaceCoverage) || row["attributebindings"] is not string bindings ||
            AttributeFlattenExtensions.UnflattenFeatureType<WorkspaceCoverage>(bindings)?.pipelineId != pipelineId) {
            throw new InvalidOperationException("Workspace lock coverage does not match the requested Pipeline and Workspace.");
        }
    }

    private static string? GetStoredOwner(Row row) => row[WorkspaceOwnerField] switch {
        null or DBNull => null,
        string owner when WorkspaceAccount.Normalize(owner) == owner => owner,
        _ => throw new InvalidOperationException("Workspace lock coverage contains an invalid owner."),
    };
}
