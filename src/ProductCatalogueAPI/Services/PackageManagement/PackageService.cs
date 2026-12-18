using Microsoft.Extensions.Options;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Models;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using static ProductCatalogueAPI.WorkflowConflict;

namespace ProductCatalogueAPI.Services.PackageManagement;

/// <summary>Serves package and product views and admits operator commands against current persisted state.</summary>
public sealed class PackageService(WorkflowDatabase database, IS128Catalogue catalogue, IOptionsMonitor<SendToIcEncOptions> profiles, IHostEnvironment environment,
    ExportService exports, DistributionService distribution, RegistrationService registration)
{
    internal Task<Package[]> ListAsync(string? name, CancellationToken token) => database.Read(token, async tx =>
        (await tx.Packages.List(name)).Select(Project).ToArray());

    internal async Task<PackageMap[]> MapAsync(string specification, CancellationToken token) {
        var observation = catalogue.MapMembers(token);
        var snapshots = await database.Read(token, tx => tx.Packages.List());
        token.ThrowIfCancellationRequested();
        return PackageMapProjector.Project(snapshots, observation, specification);
    }

    internal Task<Product?> GetProductAsync(string name, CancellationToken token) => database.Read(token, async tx =>
        await tx.Packages.PackageFor(name) is Guid id && await tx.Packages.Load(id) is { } package
            ? Project(package).Products.Single(x => x.DatasetName.Equals(name, StringComparison.OrdinalIgnoreCase)) : null);

    /// <summary>Reflect known membership mismatches even before the next persisted catalogue synchronization.</summary>
    private Package Project(PackageSnapshot package) {
        if (catalogue.IsAvailable) {
            var members = catalogue.Members;
            if (!Membership.Matches(package, members) && !(package.Accepted && Membership.Matches(package, members, true)))
                package.CatalogueConflict = true;
        }
        return package.Project(profiles.ModeFor(package));
    }

    internal Task<ProductHistory?> GetHistoryAsync(string name, CancellationToken token) => database.Read(token, async tx =>
        await tx.Packages.FindProductId(name) is Guid id ? await tx.Packages.History(id) : null);

    /// <summary>Reserve isolated development test work without a detector observation or an operator export action.</summary>
    /// <param name="name">Canonical package name.</param>
    /// <param name="actor">Authenticated developer recorded in the package history.</param>
    /// <param name="token">Cancels the workflow transaction.</param>
    /// <returns>The queued source snapshot or surface production job identity.</returns>
    /// <exception cref="WorkflowConflict">The environment or current package state does not permit a dry-run.</exception>
    internal Task<Guid> DryRunAsync(string name, string actor, CancellationToken token) {
        Require(environment.IsDevelopment());
        return database.Write(token, async tx => {
            var package = await tx.Packages.LoadOne(name);
            Require(!package.Held && !package.CatalogueConflict && package.CompleteMembership &&
                package.Jobs.Count == 0 && !package.Pending.HasValue && package.Products.All(x => x.Current == null && x.CanReserveEdition));
            Require(Membership.Matches(package, catalogue.Members));
            var job = await exports.EnqueueAsync(tx, package, true, replayUnpublished: package.ReplayingSimulation(profiles.ModeFor(package)));
            await tx.Packages.Record(package.PackageId, "DevelopmentExport", actor);
            return job;
        });
    }

    /// <summary>Evaluate eligibility and the current profile inside the mutation transaction.</summary>
    internal async Task<Guid?> ExecuteAsync(string name, PackageAction command, string actor, CancellationToken token,
        DeliveryNotice? notice = null) {
        IReadOnlyList<CatalogueMember>? fresh = null;
        if (command is PackageAction.Hold or PackageAction.Publish) fresh = await catalogue.ObserveAsync(token);
        return await database.Write<Guid?>(token, async tx => {
            var package = await tx.Packages.LoadOne(name);
            var mode = profiles.ModeFor(package);
            if (fresh != null) Require(Membership.Matches(package, fresh));
            Require(package.Actions(mode).Contains(command));
            Guid? job = null;
            switch (command) {
                case PackageAction.Hold:
                case PackageAction.Release:
                    await tx.Packages.SetHold(package.PackageId, command == PackageAction.Hold);
                    break;
                case PackageAction.Discard:
                    await tx.Packages.Record(package.PackageId, "Discard", actor);
                    foreach (var member in package.Products) await tx.Packages.Retire(member, CandidateOutcome.Discarded);
                    await tx.Packages.ResetAfterDiscard(package.PackageId);
                    break;
                case PackageAction.Acknowledge:
                    job = await distribution.AcknowledgeAsync(tx, package, notice, actor);
                    break;
                case PackageAction.CatalogueDataset:
                    job = await registration.EnqueueAsync(tx, package);
                    break;
                default:
                    Require(Membership.Matches(package, catalogue.Members));
                    job = command switch {
                        PackageAction.Validate => await exports.EnqueueValidationAsync(tx, package, package.Products.Single(x => x.CanValidate)),
                        PackageAction.Publish => await distribution.PublishAsync(tx, package, mode),
                        _ => throw new WorkflowConflict()
                    };
                    break;
            }
            await tx.Packages.Record(package.PackageId, command.ToString(), actor);
            return job;
        });
    }
}
