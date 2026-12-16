using DataCatalague.Api.Domain;
using Eventuous;

namespace DataCatalague.Api.Services;

/// <summary>Reads one exact Package independently of list projection lag.</summary>
internal static class PackageStateReader
{
    internal static async Task<PackageState?> ReadAsync(IEventStore store, StreamNameMap streams, string id, CancellationToken token) {
        var packageId = new PackageId(id);
        if (!await store.StreamExists(streams.GetStreamName(packageId), token)) { return null; }

        PackageState state;
        try {
            state = (await store.LoadState<PackageState, PackageId>(streams, packageId, true, token)).State;
        }
        catch (StreamNotFound) {
            // The stream can disappear between the existence check and replay.
            return null;
        }
        if (!string.Equals(state.Id?.Value, id, StringComparison.Ordinal)) {
            throw new InvalidDataException("Package event state does not match the requested identity.");
        }
        return state;
    }
}