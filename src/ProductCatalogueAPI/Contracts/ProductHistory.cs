using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Contracts;

/// <summary>All attempts and their ordered events, including retired candidates.</summary>
public sealed record ProductHistory(Candidate[] Candidates, PackageHistory[] Events);
