using System.Collections.Immutable;
using System.Text.Json;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using S100FC;
using S100FC.S840.FeatureTypes;

namespace DataCatalague.Api.Repositories;

public partial class PackageRepository
{
    private sealed record PreparedRow(string Table, EditShape Shape);
    private sealed class NativeEditAbortedException(Exception cause) : Exception("The native edit delegate aborted.", cause) { }

    internal GeometryEditResult PersistGeometryEdit(PackageState state, EditGeometry current, EditGeometry original,
        PackageGeometryOperation?[] operations, Action checkHead, CancellationToken token, Action<GeometryEditStage>? observe = null) {
        var requested = current.Groups.ToArray();
        for (var field = 0; field < requested.Length; field++) {
            requested[field] = operations[field]?.Mode switch {
                "clear" when current.Groups[field].Shapes.Length > 0 => EditGroup.Empty,
                "restoreOriginal" when current.Groups[field].SameContent(original.Groups[field]) == false => original.Groups[field],
                _ => requested[field],
            };
        }
        if (!ValidCoverage(requested[0])) { throw PackageGeometryEdit.InvalidGeometry(); }
        if (!operations.Any(operation => operation?.Mode is "replace" or "calculate")) {
            return Result([], nativeCommitted: false);
        }

        // Restrict staged writes to local geodatabases. The standard fixture is mobile.
        if (!IsLocalGeometryEditGeodatabase(this._options.Value.Geodatabase)) {
            throw new PackageGeometryEditException("geometryPersistenceFailed", 500);
        }
        var uri = state.AbsoluteUri?.AbsoluteUri ?? throw new PackageGeometryEditException("geometryPersistenceFailed", 500);
        var packageId = state.Id!.Value;
        using var connector = this.createGeodatabase();
        PreparedRow[]?[] prepared = new PreparedRow[requested.Length][];
        Envelope? calculationExtent = null;
        for (var field = 1; field < requested.Length; field++) { PrepareReplacement(field); }
        PrepareReplacement(0);
        if (operations[0]?.Mode == "calculate") { PrepareCalculation(); }
        CheckBounds(current.Groups, requested, operations);
        observe?.Invoke(GeometryEditStage.BeforeNativeWrite);
        checkHead();

        var allocated = new List<string>();
        var committed = new List<string>();
        GeometryEditResult? result = null;
        NativeEditAbortedException? aborted = null;
        try {
            connector.ApplyEdits(() => {
                try {
                    for (var field = 1; field < requested.Length; field++) { Stage(field); }
                    if (operations[0]?.Mode == "calculate") { PrepareCalculation(); }
                    Stage(0);
                    if (calculationExtent is not null &&
                        !Encloses(requested[0].Shapes.Single().Shape.Extent, calculationExtent)) {
                        throw PackageGeometryEdit.InvalidGeometry();
                    }
                    CheckBounds(current.Groups, requested, operations);
                    if (!ValidCoverage(requested[0])) { throw PackageGeometryEdit.InvalidGeometry(); }
                    result = Result(committed.ToArray(), nativeCommitted: false);
                    // Prove the stored Esri JSON and response tree are serializable before commit.
                    _ = result.Geometry.Response();
                    observe?.Invoke(GeometryEditStage.BeforeNativeCommit);
                    token.ThrowIfCancellationRequested();
                }
                catch (Exception exception) {
                    aborted = new NativeEditAbortedException(exception);
                    throw aborted;
                }
            });
            observe?.Invoke(GeometryEditStage.NativeCommitReturned);
        }
        catch (NativeEditAbortedException exception) when (ReferenceEquals(exception, aborted)) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException!).Throw();
            throw;
        }
        catch (Exception) {
            // If the provider does not propagate the delegate failure, or throws
            // during commit, its outcome requires reconciliation.
            throw new GeometryNativeOutcomeException(allocated.ToArray());
        }
        return result is null ? throw new GeometryNativeOutcomeException(allocated.ToArray()) :
            result with { NativeCommitted = true };

        void PrepareReplacement(int field) {
            if (operations[field] is not { Mode: "replace" } operation) { return; }
            var rows = new List<PreparedRow>();
            foreach (var json in operation.Shapes) {
                token.ThrowIfCancellationRequested();
                try {
                    Geometry shape = field switch {
                        1 when json.TryGetProperty("x", out _) => MapPointBuilderEx.FromJson(json.GetRawText()),
                        1 => MultipointBuilderEx.FromJson(json.GetRawText()),
                        2 => PolylineBuilderEx.FromJson(json.GetRawText()),
                        _ => PolygonBuilderEx.FromJson(json.GetRawText()),
                    };
                    if (!IsValidNative(shape) || !SameInputVertices(json, EditShape.From(shape).Json)) {
                        throw PackageGeometryEdit.InvalidGeometry();
                    }
                    var table = field switch {
                        1 when shape is Multipoint { PointCount: > 1 } => "pointset",
                        1 => "point",
                        2 => "curve",
                        _ => "surface",
                    };
                    using var featureClass = Open(table);
                    using var definition = featureClass.GetDefinition();
                    if (shape is Multipoint points && definition.GetShapeType() == GeometryType.Point) {
                        foreach (var point in points.Points) { Add(point); }
                    }
                    else if (shape is MapPoint && definition.GetShapeType() == GeometryType.Multipoint) {
                        Add(MultipointBuilderEx.FromJson(JsonSerializer.Serialize(new {
                            points = new[] { new[] { json.GetProperty("x").GetDouble(), json.GetProperty("y").GetDouble() } },
                            spatialReference = new { wkid = 4326 },
                        })));
                    }
                    else { Add(shape); }

                    void Add(Geometry geometry) {
                        if (rows.Count >= GeometryEditCount.MaximumUnits) { throw PackageGeometryEdit.LimitExceeded(); }
                        rows.Add(new(table, EditShape.From(Prepare(geometry, definition, field))));
                    }
                }
                catch (Exception exception) when (exception is InvalidDataException or ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) {
                    throw PackageGeometryEdit.InvalidGeometry();
                }
            }
            SetPrepared(field, rows.ToArray());
        }

        void PrepareCalculation() {
            using var featureClass = Open("surface");
            using var definition = featureClass.GetDefinition();
            var spatialReference = definition.GetSpatialReference();
            try {
                var minX = double.PositiveInfinity;
                var minY = double.PositiveInfinity;
                var maxX = double.NegativeInfinity;
                var maxY = double.NegativeInfinity;
                foreach (var group in requested.Skip(1)) {
                    for (var index = 0; index < group.Shapes.Length; index++) {
                        token.ThrowIfCancellationRequested();
                        var shape = group.Shapes[index];
                        var sourceDefinition = group.References.Length == 0 ? null :
                            this._featureClassDefinitions[TableName(group.References[index])];
                        if (!shape.Linear || shape.Positions is null ||
                            !this.HasNeutralDimensions(shape.Shape, sourceDefinition) ||
                            !IsValidNative(shape.Shape)) { throw PackageGeometryEdit.InvalidGeometry(); }
                        var extent = ProjectPackageGeometry(shape.Shape, spatialReference, Code(0)).Extent;
                        minX = Math.Min(minX, extent.XMin);
                        minY = Math.Min(minY, extent.YMin);
                        maxX = Math.Max(maxX, extent.XMax);
                        maxY = Math.Max(maxY, extent.YMax);
                    }
                }
                if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY)) {
                    throw PackageGeometryEdit.InvalidGeometry();
                }
                if (minX == maxX || minY == maxY) {
                    var fallback = ProjectPackageGeometry(current.Groups[0].Shapes.Single().Shape, spatialReference,
                        Code(0), validateCoverage: true).Extent;
                    if (minX == maxX) { minX = Math.Min(minX, fallback.XMin); maxX = Math.Max(maxX, fallback.XMax); }
                    if (minY == maxY) { minY = Math.Min(minY, fallback.YMin); maxY = Math.Max(maxY, fallback.YMax); }
                }
                if (minX >= maxX || minY >= maxY) { throw PackageGeometryEdit.InvalidGeometry(); }
                calculationExtent = EnvelopeBuilderEx.CreateEnvelope(minX, minY, maxX, maxY, spatialReference);
                var polygon = PolygonBuilderEx.CreatePolygon(calculationExtent);
                var shapeForStorage = Prepare(polygon, definition, 0);
                if (!Encloses(shapeForStorage.Extent, calculationExtent)) { throw PackageGeometryEdit.InvalidGeometry(); }
                SetPrepared(0, [new("surface", EditShape.From(shapeForStorage))]);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArcGIS.Core.Geometry.Exceptions.GeometryException or ArgumentException) {
                throw PackageGeometryEdit.InvalidGeometry();
            }
        }

        void SetPrepared(int field, PreparedRow[] rows) {
            prepared[field] = rows;
            // Preflight measures the expanded native rows without allocating row IDs.
            requested[field] = new(null, [], [], rows.Select(row => row.Shape).ToArray(), true);
        }

        void Stage(int field) {
            if (prepared[field] is not { } rows) { return; }
            var existing = current.Groups[field];
            var references = new string[rows.Length];
            var shapes = new EditShape[rows.Length];
            for (var index = 0; index < rows.Length; index++) {
                token.ThrowIfCancellationRequested();
                var row = rows[index];
                using var featureClass = Open(row.Table);
                using var definition = featureClass.GetDefinition();
                using var buffer = featureClass.CreateRowBuffer();
                buffer["ps"] = "S-840";
                buffer["code"] = Code(field);
                buffer["attributebindings"] = field == 0
                    ? new PackageCoverage { packageId = packageId, absoluteUri = uri }.Flatten()
                    : new PackageDetailedGeometry { packageId = packageId, absoluteUri = uri }.Flatten();
                buffer[definition.GetShapeField()] = row.Shape.Shape;
                using var feature = featureClass.CreateRow(buffer);
                references[index] = $"{featureClass.GetName().Split('.')[^1]}::{feature.GetGlobalID():B}";
                allocated.Add(references[index]);
                observe?.Invoke(GeometryEditStage.RowStaged);
                try {
                    shapes[index] = EditShape.From(this.ReadStoredShape(connector, references[index], Code(field), token, EditTables[field])!);
                }
                catch (Exception exception) when (exception is not OperationCanceledException) {
                    this._logger.LogWarning(GeometryReadbackDiagnostic,
                        "Geometry PATCH staged row read failed. Field: {Field}, Target: {Target}, ErrorType: {ErrorType}.",
                        PackageGeometryChange.Fields[field], row.Table, exception.GetType().Name);
                    throw;
                }
                this.ValidateStagedShape(field, row.Table, definition, row.Shape, shapes[index]);
            }
            var group = new EditGroup(references.Length == 1 ? references[0] : null, references,
                field == 1 ? references : [], shapes, true);
            if (group.SameContent(existing) == true) {
                foreach (var reference in references) { DeleteStaged(reference); }
                requested[field] = existing;
                return;
            }
            var editable = references.Select((reference, index) =>
                this.CanRoundTrip(TableName(reference), field, shapes[index])).All(supported => supported);
            requested[field] = group with { Replaceable = editable };
            committed.AddRange(references);
        }

        void DeleteStaged(string reference) {
            var table = TableName(reference);
            var id = Guid.Parse(reference[(table.Length + 2)..]);
            using var featureClass = Open(table);
            using var definition = featureClass.GetDefinition();
            using var cursor = featureClass.Search(new QueryFilter {
                WhereClause = $"{definition.GetGlobalIDField()} = '{id.ToString("B").ToUpperInvariant()}'",
            }, false);
            if (!cursor.MoveNext()) { throw new InvalidOperationException("The staged geometry row is missing."); }
            using var row = cursor.Current;
            row.Delete();
        }

        FeatureClass Open(string table) => connector.OpenDataset<FeatureClass>(this._featureClassDefinitions[table].GetName());

        GeometryEditResult Result(string[] newReferences, bool nativeCommitted) {
            var groups = ImmutableArray.CreateBuilder<PackageGeometryGroupChange>();
            for (var field = 0; field < requested.Length; field++) {
                var previous = current.Groups[field];
                if (ReferenceEquals(previous, requested[field])) { continue; }
                groups.Add(new(PackageGeometryChange.Fields[field], operations[field]!.Mode, previous.Summary, requested[field].Summary));
            }
            var change = groups.Count > 0 ? new PackageGeometryChange(groups.ToImmutable()) : null;
            if (change is not null && !change.IsValid()) { throw new InvalidOperationException("Geometry change evidence is invalid."); }
            return new(new(requested), change, newReferences, nativeCommitted);
        }
    }

    private static bool Encloses(Envelope coverage, Envelope required) =>
        coverage.XMin <= required.XMin && coverage.YMin <= required.YMin &&
        coverage.XMax >= required.XMax && coverage.YMax >= required.YMax;

    private static string ResolveGeodatabasePath(string configured) =>
        Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configured));

    internal static bool IsLocalGeometryEditGeodatabase(string configured) {
        // Connection URIs and enterprise connection files never opt in to staging.
        if (configured.Contains("://", StringComparison.Ordinal)) { return false; }
        var extension = Path.GetExtension(configured);
        if (string.Equals(extension, ".geodatabase", StringComparison.OrdinalIgnoreCase)) {
            return File.Exists(ResolveGeodatabasePath(configured));
        }
        return string.Equals(extension, ".gdb", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(ResolveGeodatabasePath(configured));
    }

    private static string TableName(string reference) => reference[..reference.IndexOf("::", StringComparison.Ordinal)].ToLowerInvariant();

    private static bool SameInputVertices(JsonElement input, JsonElement built) {
        foreach (var key in new[] { "x", "y", "points", "paths", "rings" }) {
            if (input.TryGetProperty(key, out var value) &&
                (!built.TryGetProperty(key, out var actual) || !SameInputCoordinate(value, actual))) { return false; }
        }
        return true;
    }

    private static bool SameInputCoordinate(JsonElement input, JsonElement built) {
        if (input.ValueKind == JsonValueKind.Number) {
            return built.ValueKind == JsonValueKind.Number && input.GetDouble() == built.GetDouble();
        }
        if (input.ValueKind != JsonValueKind.Array || built.ValueKind != JsonValueKind.Array ||
            input.GetArrayLength() != built.GetArrayLength()) { return false; }
        return input.EnumerateArray().Zip(built.EnumerateArray())
            .All(pair => SameInputCoordinate(pair.First, pair.Second));
    }

    private static void CheckBounds(EditGroup[] current, EditGroup[] requested, PackageGeometryOperation?[] operations) {
        Check(group => group.Summary.PositionCount, GeometryEditCount.MaximumPositions);
        Check(group => group.Units, GeometryEditCount.MaximumUnits);

        void Check(Func<EditGroup, int?> count, int maximum) {
            var total = SumKnown(requested.Select(count));
            var changed = SumKnown(requested.Where((_, field) => operations[field] is not null).Select(count));
            if (total is null || changed is null) { throw PackageGeometryEdit.InvalidGeometry(); }
            if (changed > maximum || total > maximum &&
                !(SumKnown(current.Select(count)) is { } previous && total <= previous)) {
                throw PackageGeometryEdit.LimitExceeded();
            }
        }
    }
}
