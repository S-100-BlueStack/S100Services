using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.Repositories;
using Eventuous;
using static DataCatalague.Api.Domain.Events.PackagesEvents.V1;

namespace DataCatalague.Api.Services;

/// <summary>Edits sparse Package geometry using the shared Package stream revision.</summary>
public sealed class PackageGeometryEditorService(InMemoryEventStore store, StreamNameMap streams,
    PackageRepository repository, ArcGisDispatcher dispatcher, ILogger<PackageGeometryEditorService> logger)
{
    internal async Task<PackageGeometryEditResponse?> ReadAsync(string id, bool includeOriginal, CancellationToken token) {
        var stream = streams.GetStreamName(new PackageId(id));
        var snapshot = PackageGeometryEditSnapshot.Read(store, stream, id, token);
        if (snapshot is null) { return null; }
        return await dispatcher.ExecuteAsync(() => {
            var (current, original) = repository.ReadGeometryEdit(snapshot.State, snapshot.Original, token);
            var response = BuildResponse(snapshot, current, original, includeOriginal);
            token.ThrowIfCancellationRequested();
            return response;
        });
    }

    internal async Task<PackageGeometryEditResponse?> EditAsync(string id, PackageGeometryEditRequest request, string actor,
        CancellationToken token, Action<GeometryEditStage>? observe = null) {
        var gate = PackageGeometryService.EditGate;
        await gate.WaitAsync(token);
        try {
            var stream = streams.GetStreamName(new PackageId(id));
            var snapshot = PackageGeometryEditSnapshot.Read(store, stream, id, token);
            if (snapshot is null) { return null; }

            var operationId = Guid.NewGuid();
            var operations = request.Operations;
            var phase = "preflight";
            string[] allocated = [];
            var nativeCommitted = false;
            try {
                return await dispatcher.ExecuteAsync(() => {
                    var (current, original) = repository.ReadGeometryEdit(snapshot.State, snapshot.Original, token);
                    var currentResponse = BuildResponse(snapshot, current, original, false);
                    var context = currentResponse.GeometryEditContext!;
                    if (context.ReadOnlyReason is { } reason) {
                        throw new PackageGeometryEditException(reason, 409);
                    }
                    if (!string.Equals(request.ExpectedRevision, snapshot.Revision, StringComparison.Ordinal)) { throw Stale(); }
                    for (var field = 0; field < operations.Length; field++) {
                        if (operations[field] is { } operation &&
                            !context.Fields[field].AllowedModes.Contains(operation.Mode)) {
                            throw new PackageGeometryEditException("geometryFieldReadOnly", 409, PackageGeometryChange.Fields[field]);
                        }
                    }

                    CheckHead(token);
                    var result = repository.PersistGeometryEdit(snapshot.State, current, original!, operations,
                        () => CheckHead(token), token, observe);
                    allocated = result.Allocated;
                    nativeCommitted = result.NativeCommitted;
                    // Identical staged rows may have been removed before commit
                    // while a different group still requires a reference-only event.
                    var completionToken = nativeCommitted ? CancellationToken.None : token;
                    if (result.Change is null) {
                        observe?.Invoke(GeometryEditStage.BeforeNoOpCheck);
                        CheckHead(completionToken);
                        return currentResponse;
                    }

                    phase = "receiptPreparation";
                    var eventId = Guid.NewGuid();
                    var changed = new GeometryReplaced(result.Geometry.Aoi, result.Geometry.Details,
                        DateTimeOffset.UtcNow, Actor: actor) { GeometryChange = result.Change };
                    var nextVersion = checked(snapshot.Version + 1);
                    var committed = snapshot with {
                        State = snapshot.State.When(changed),
                        Revision = PackageEditorService.Revision(id, nextVersion, eventId),
                    };
                    var receipt = BuildResponse(committed, result.Geometry, original, false);
                    phase = "beforeAppend";
                    observe?.Invoke(GeometryEditStage.BeforeAppend);
                    phase = "conditionalAppend";
                    try {
                        var version = store.AppendPackageEdit(stream, new ExpectedStreamVersion(snapshot.Version), snapshot.Head,
                            [new NewStreamEvent(eventId, changed, new())], completionToken);
                        if (version != nextVersion) { throw new InvalidOperationException("The acknowledged Package version is unexpected."); }
                    }
                    catch (Exception exception) when (exception is WrongVersion or StreamNotFound) {
                        LogOutcome("staleRevision", phase, allocated);
                        throw Stale();
                    }
                    observe?.Invoke(GeometryEditStage.AppendCommitted);
                    return receipt;
                });
            }
            catch (PackageRepository.GeometryNativeOutcomeException exception) {
                LogOutcome("outcomeUnknown", "nativeTransaction", exception.Allocated);
                throw new PackageGeometryEditException("geometryOutcomeUnknown", 500);
            }
            catch (PackageGeometryEditException) { throw; }
            catch (OperationCanceledException) when (!nativeCommitted) { throw; }
            catch (Exception exception) {
                var unknown = phase == "conditionalAppend";
                LogOutcome(unknown ? "outcomeUnknown" : "geometryPersistenceFailed", phase, allocated, exception.GetType().Name);
                throw new PackageGeometryEditException(unknown ? "geometryOutcomeUnknown" : "geometryPersistenceFailed", 500);
            }

            void CheckHead(CancellationToken checkToken) {
                if (!store.HasPackageGeometryHead(stream, snapshot.Version, snapshot.Head, checkToken)) { throw Stale(); }
            }

            void LogOutcome(string outcome, string at, string[] references, string? errorType = null) {
                logger.LogError("Package geometry edit {Outcome}. PackageId: {PackageId}, CorrelationId: {CorrelationId}, Phase: {Phase}, AllocatedCount: {Count}, ErrorType: {ErrorType}.",
                    outcome, id, operationId, at, references.Length, errorType);
                var index = 0;
                foreach (var chunk in references.Chunk(100)) {
                    logger.LogError("Package geometry edit allocated references. PackageId: {PackageId}, CorrelationId: {CorrelationId}, Phase: {Phase}, AllocatedCount: {Count}, Batch: {Batch}, References: {References}.",
                        id, operationId, at, references.Length, ++index, string.Join(",", chunk));
                }
            }
        }
        finally { gate.Release(); }
    }

    private static PackageGeometryEditException Stale() => new("staleRevision", 409);

    private static PackageGeometryEditResponse BuildResponse(PackageGeometryEditSnapshot snapshot,
        PackageRepository.EditGeometry current, PackageRepository.EditGeometry? original, bool includeOriginal) {
        var readOnly = snapshot.State.IsDiscarded ? "discarded" :
            snapshot.State.Category?.Value != "GeneralSubmission" ? "unsupportedCategory" :
            original is null || snapshot.Revision is null ? "originalUnavailable" : null;
        var fields = new PackageGeometryEditFieldResponse[PackageGeometryChange.Fields.Length];
        for (var index = 0; index < fields.Length; index++) {
            var group = current.Groups[index];
            var prior = original?.Groups[index];
            var summary = group.Summary;
            var same = prior is null ? null : group.SameContent(prior);
            var replacementReadOnly = readOnly;
            if (replacementReadOnly is null) {
                if (index == 0 && !PackageRepository.ValidCoverage(group)) { replacementReadOnly = "invalidCoverage"; }
                else if (summary.PositionCount > GeometryEditCount.MaximumPositions || group.Units > GeometryEditCount.MaximumUnits) {
                    replacementReadOnly = "geometryLimitExceeded";
                }
                else if (!group.Replaceable || summary.PositionCount is null || group.Units is null) {
                    replacementReadOnly = "unsupportedGeometry";
                }
                else if (same is null) { replacementReadOnly = "comparisonUnavailable"; }
            }

            var modes = new List<string>(3);
            if (readOnly is null) {
                if (replacementReadOnly is null) {
                    modes.Add("replace");
                    if (index == 0) { modes.Add("calculate"); }
                }
                if (index != 0) { modes.Add("clear"); }
                if (same.HasValue && (index != 0 || PackageRepository.ValidCoverage(prior!))) {
                    modes.Add("restoreOriginal");
                }
            }
            var comparison = same switch { true => "unchanged", false => "modified", _ => "unavailable" };
            fields[index] = new(PackageGeometryChange.Fields[index], modes, replacementReadOnly, comparison, summary, prior?.Summary);
        }
        var context = new PackageGeometryEditContextResponse(snapshot.State.Id!.Value, snapshot.Revision,
            snapshot.State.LastUpdatedUtc.UtcDateTime, readOnly, original is not null,
            fields.Where(field => field.AllowedModes.Count > 0).Select(field => field.Field).ToArray(),
            fields.Any(field => field.Comparison == "unavailable") ? null :
                fields.Where(field => field.Comparison == "modified").Select(field => field.Field).ToArray(),
            fields, current.Complexity());
        if (includeOriginal) {
            context = context with {
                OriginalGeometry = JsonSerializer.SerializeToElement(original?.Response(), JsonSerializerOptions.Web),
            };
        }
        var geometry = current.Response();
        return new(geometry.Aoi, geometry.DetailedGeometry, context);
    }
}
