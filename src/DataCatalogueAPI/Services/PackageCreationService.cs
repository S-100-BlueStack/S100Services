using ArcGIS.Core.Geometry;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Domain.Commands;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.PackageTypes;
using DataCatalague.Api.Repositories;
using Eventuous;
using System.ComponentModel.DataAnnotations;
using IO = System.IO;

namespace DataCatalague.Api.Services;

public enum PackageCreationError { Validation, Conflict, Persistence, NotFound }

public sealed class PackageCreationException(PackageCreationError error, string message, string? detail = null) : Exception(message)
{
    public PackageCreationError Error { get; } = error;
    public string? Detail { get; } = detail;
}

/// <summary>Coordinates package validation, identity reservation, geometry persistence and creation events.</summary>
public sealed class PackageCreationService(IEventStore eventStore, StreamNameMap streams, ICommandService<PackageState> commands, PackageRepository packages, PackageIdentityService identities, ArcGisDispatcher dispatcher, DispatcherResourceService resources, PipelineAssignmentIndex assignmentIndex, ILogger<PackageCreationService> logger)
{
    // Event and geometry writes cannot share a transaction; serialize reservations
    // across service instances until their persistence outcome is known.
    private static readonly SemaphoreSlim CreationGate = new(1, 1);

    public async Task<PackageState> CreateAsync(CreatePackageRequest request, CancellationToken cancellationToken, string? actor = null) {
        if (request is null) { throw new PackageCreationException(PackageCreationError.Validation, "Invalid package request.", "A category, absolute source URI and geometry are required."); }

        // Initialization calls controllers directly, so validation must also run here.
        var validationErrors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), validationErrors, validateAllProperties: true)
            || !Uri.TryCreate(request.AbsoluteUri, UriKind.Absolute, out var sourceUri)) {
            throw new PackageCreationException(PackageCreationError.Validation, "Invalid package request.", string.Join(" ", validationErrors.Select(error => error.ErrorMessage)));
        }

        var sourceFileName = PackageSourceReference.GetReferenceFileName(sourceUri);
        if (request.ImportFromArchive) {
            try {
                var id = Guid.Parse(sourceUri.Host);
                var maximumBytes = request.Category switch {
                    "WorkZone" => WorkZoneArchive.MaximumArchiveBytes,
                    "MarineAggregateExtraction" => MarineAggregateArchive.MaximumArchiveBytes,
                    _ => ChartSubmissionArchive.MaximumArchiveBytes,
                };
                var stored = await resources.ReadArchiveAsync(id, maximumBytes, cancellationToken);
                if (stored is null) { throw new PackageCreationException(PackageCreationError.NotFound, "Uploaded archive not found."); }
                using var input = new MemoryStream(stored.Value.Data, writable: false);
                PackageGeometry geometry;
                PackageMetaData metadata;
                PackageDescription[]? descriptions;
                if (request.Category == "WorkZone") {
                    var submission = await WorkZoneArchive.ReadAsync(input, cancellationToken);
                    (geometry, metadata, descriptions) = (submission.Geometry, submission.MetaData, submission.Descriptions);
                }
                else if (request.Category == "MarineAggregateExtraction") {
                    var archive = await MarineAggregateArchive.ReadAsync(input, cancellationToken);
                    (geometry, metadata, descriptions) = (archive.Site.Geometry, archive.Site.MetaData, archive.Site.Descriptions);
                }
                else {
                    var submission = await ChartSubmissionArchive.ReadAsync(request.Category, input, cancellationToken);
                    (geometry, metadata, descriptions) = (submission.Geometry, submission.MetaData, submission.Descriptions);
                }
                sourceFileName = stored.Value.FileName;
                request = new CreatePackageRequest {
                    Category = request.Category,
                    AbsoluteUri = request.AbsoluteUri,
                    Severity = request.Severity,
                    ReferencedPackageIds = request.ReferencedPackageIds,
                    DisplayScale = request.DisplayScale,
                    CalculateSimplifiedAoiIfMissing = true,
                    DetailedGeometry = geometry,
                    MetaData = metadata,
                    Descriptions = descriptions,
                };
            }
            catch (InvalidDataException exception) {
                throw new PackageCreationException(PackageCreationError.Validation, request.Category == "MarineAggregateExtraction" ? "Invalid MA archive." : $"Invalid {request.Category} archive.", exception.Message);
            }
        }

        // Validate retained targets before reservation, outside the geometry error handler and write gate.
        if (request.ReferencedPackageIds is { Count: > 0 } ids) {
            await this.ValidateReferencesAsync(ids, cancellationToken);
        }

        await CreationGate.WaitAsync(cancellationToken);
        (string Id, string ShortId)? identity = null;
        var geometryCommitted = false;
        try {
            var categoryId = new CategoryId(request.Category);
            var categoryStream = streams.GetStreamName(categoryId);

            if (!await eventStore.StreamExists(categoryStream, cancellationToken)) {
                throw new PackageCreationException(PackageCreationError.Validation, "Category does not exist.", $"No category exists with identifier '{request.Category}'.");
            }

            var category = await eventStore.LoadState<CategoryState, CategoryId>(streams, categoryId, true, cancellationToken);

            if (category.State.IsTerminated) {
                throw new PackageCreationException(PackageCreationError.Validation, "Category is terminated.", $"Category '{request.Category}' no longer accepts packages.");
            }

            if (string.IsNullOrEmpty(category.State.Prefix)) {
                throw new PackageCreationException(PackageCreationError.Validation, "Category has no identifier prefix.");
            }
            var sourceShortId = request.MetaData?.ShortId;
            if (sourceShortId is not null && !System.Text.RegularExpressions.Regex.IsMatch(sourceShortId, $@"\A{System.Text.RegularExpressions.Regex.Escape(category.State.Prefix)}-[0-9]{{3,}}-[0-9]{{2}}\z")) {
                throw new PackageCreationException(PackageCreationError.Validation, "Metadata shortId must match PREFIX-NNN-YY (with at least three sequence digits).");
            }
            identity = identities.Reserve(category.State.Prefix, sourceShortId, DateTimeOffset.UtcNow, request.ReferencedPackageIds);
            if (identity is null) {
                throw new PackageCreationException(PackageCreationError.Conflict, "Package short ID already exists.", $"Short ID '{sourceShortId}' is already reserved.");
            }
            var streamId = identity.Value.Id;
            var metadata = request.MetaData is { } supplied
                ? supplied with { ShortId = identity.Value.ShortId }
                : new PackageMetaData(identity.Value.ShortId, request.Category, null, null, null, DateTimeOffset.UtcNow);

            var references = await dispatcher.ExecuteAsync(() => {
                cancellationToken.ThrowIfCancellationRequested();

                if (request.DetailedGeometry is { } geometry) {
                    var supplied = request.EsriJSON is not null;
                    if (!supplied && !request.CalculateSimplifiedAoiIfMissing) {
                        throw new InvalidDataException("Simplified AOI calculation must be explicitly enabled.");
                    }
                    var aoi = PackageCreationGeometryValidation.Parse(supplied ? request.EsriJSON! : geometry.Aoi,
                        supplied ? "EsriJSON" : "DetailedGeometry.Aoi", json => PolygonBuilderEx.FromJson(json), "rings", "curveRings");
                    var points = geometry.Points is null ? null : PackageCreationGeometryValidation.Parse(geometry.Points, "DetailedGeometry.Points", json => MultipointBuilderEx.FromJson(json), "points");
                    var curves = geometry.Curves is null ? null : PackageCreationGeometryValidation.Parse(geometry.Curves, "DetailedGeometry.Curves", json => PolylineBuilderEx.FromJson(json), "paths", "curvePaths");
                    var surfaces = geometry.Surfaces is null ? null : PackageCreationGeometryValidation.Parse(geometry.Surfaces, "DetailedGeometry.Surfaces", json => PolygonBuilderEx.FromJson(json), "rings", "curveRings");

                    if ((points is null && curves is null && surfaces is null)
                        || points?.IsEmpty == true
                        || curves?.IsEmpty == true
                        || surfaces?.IsEmpty == true) {
                        throw new InvalidDataException("Detailed geometry must contain at least one group, and supplied groups must not be empty.");
                    }

                    return packages.AddPackageGeometries(aoi, points, curves, surfaces,
                        supplied ? SimplifiedAoiPolicy.PreserveSupplied : SimplifiedAoiPolicy.CalculateFromDetails,
                        streamId, request.AbsoluteUri, cancellationToken);
                }

                var polygon = PackageCreationGeometryValidation.Parse(request.EsriJSON!, "EsriJSON", json => PolygonBuilderEx.FromJson(json), "rings", "curveRings");
                return (Aoi: packages.AddPackageAOI(polygon, streamId, request.AbsoluteUri), Details: (DetailedGeometry?)null);
            });

            geometryCommitted = true;

            // Once geometry commits, finish recording its references even if the caller disconnects.
            var command = new PackagesCommands.CreatePackage(streamId, category.State.Id, sourceFileName, request.AbsoluteUri,
                references.Aoi, request.Severity, metadata, request.DisplayScale, references.Details, request.Descriptions,
                request.Charts, actor, request.ReferencedPackageIds);
            try {
                if (category.State.AutomaticPipelineIds.Count > 0) {
                    return await CreateWithBindingsAsync(command, category.State.AutomaticPipelineIds);
                }
                var result = await commands.Handle(command, CancellationToken.None);
                result.ThrowIfError();
                return result.Get()!.State;
            }
            catch (Exception exception) {
                logger.LogError(exception, "Package creation failed after geometry persistence. PackageId: {PackageId}, ShortId: {ShortId}, Aoi: {Aoi}, Details: {@Details}.", streamId, metadata.ShortId, references.Aoi, references.Details);
                throw new PackageCreationException(PackageCreationError.Persistence, "Could not record the package after storing its geometry.");
            }
        }
        catch (InvalidDataException exception) {
            throw new PackageCreationException(PackageCreationError.Validation, "Invalid package geometry.", exception.Message);
        }
        finally {
            if (!geometryCommitted && identity is { } reserved) { identities.Release(reserved.ShortId); }
            CreationGate.Release();
        }
    }

    private async Task ValidateReferencesAsync(IReadOnlyList<string> ids, CancellationToken token) {
        foreach (var id in ids) {
            token.ThrowIfCancellationRequested();
            PackageState? target;
            try {
                target = await PackageStateReader.ReadAsync(eventStore, streams, id, token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException) {
                token.ThrowIfCancellationRequested();
                logger.LogError("Package reference lookup failed. ErrorType: {ErrorType}.", exception.GetType().Name);
                throw new PackageCreationException(PackageCreationError.Persistence, "Could not verify Package references.");
            }
            token.ThrowIfCancellationRequested();
            if (target is null) {
                throw new PackageCreationException(PackageCreationError.Validation, "A referenced Package does not exist.");
            }
        }
    }

    private async Task<PackageState> CreateWithBindingsAsync(PackagesCommands.CreatePackage command, IReadOnlyList<string> pipelineIds) {
        var package = new Package();
        await package.CreatePackage(command.PackageId, command.Category, command.FileName, command.AbsoluteUri,
            command.GeometryRef, command.Severity, command.MetaData, command.DisplayScale, command.DetailedGeometry,
            command.Descriptions, command.Charts, command.Actor, command.ReferencedPackageIds);
        var appends = new List<NewStreamAppend>(pipelineIds.Count + 1);
        foreach (var pipelineId in pipelineIds) {
            var bindingId = new BindingId($"{command.PackageId}::{pipelineId}");
            var binding = new Binding();
            await binding.Create(bindingId.Value, command.PackageId, pipelineId, command.Actor);
            appends.Add(BuildAppend(streams.GetStreamName(bindingId), binding.Changes));
        }
        // Publish binding events before the package event so the list projection
        // cannot return a seeded package before its routing is projected.
        appends.Add(BuildAppend(streams.GetStreamName(new PackageId(command.PackageId)), package.Changes));

        var saved = await eventStore.AppendEvents(appends, CancellationToken.None);
        for (var i = 0; i < pipelineIds.Count; i++) {
            assignmentIndex.Update(command.PackageId, pipelineIds[i], true, saved[i].GlobalPosition);
        }
        return package.State;
    }

    private static NewStreamAppend BuildAppend(StreamName stream, IEnumerable<object> events) {
        return new NewStreamAppend(stream, ExpectedStreamVersion.NoStream, events.Select(payload => new NewStreamEvent(Guid.NewGuid(), payload, new())).ToArray());
    }
}
