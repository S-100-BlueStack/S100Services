using S100FC.Topology;
using S100FC.YAML;

namespace S100FC.ProductCatalogue.ExportSnapshots
{
    internal sealed record TopologyFeatureMappingResult(
        string FeatureUid,
        string Foid,
        string Geometry,
        string? Masks);

    internal static class TopologyFeatureMapping
    {
        private const string AgencyCode = "110";

        /// <summary>Resolves each materialized feature UID to its FOID and ordered YAML topology references.</summary>
        /// <param name="sourceUid">The source feature identifier.</param>
        /// <param name="primitive">The feature's spatial primitive.</param>
        /// <param name="mapper">Generated feature UIDs mapped to their source UIDs.</param>
        /// <param name="mappingFoid">The ordered topology geometry references for each feature UID.</param>
        /// <param name="surfaces">The topology surfaces used to resolve feature masks.</param>
        /// <returns>Mappings for emitted features, excluding curves and surfaces without usable topology geometry.</returns>
        internal static IReadOnlyList<TopologyFeatureMappingResult> Resolve(string sourceUid, Primitive primitive, IEnumerable<KeyValuePair<string, string>> mapper, IDictionary<string, string[]> mappingFoid, IEnumerable<SurfaceFeature> surfaces) {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceUid);
            ArgumentNullException.ThrowIfNull(mapper);
            ArgumentNullException.ThrowIfNull(mappingFoid);
            ArgumentNullException.ThrowIfNull(surfaces);

            var generatedUids = mapper
                .Where(e => string.Equals(e.Value, sourceUid, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Key)
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string[] featureUids = generatedUids.Length == 0 ? [sourceUid] : generatedUids;
            var results = new List<TopologyFeatureMappingResult>(featureUids.Length);

            foreach (var featureUid in featureUids) {
                if (!TryResolveGeometry(featureUid, primitive, mappingFoid, out var geometry))
                    continue;

                results.Add(new TopologyFeatureMappingResult(
                    featureUid,
                    CreateFoid(featureUid),
                    geometry,
                    ResolveMasks(featureUid, primitive, surfaces)));
            }

            return results;
        }

        internal static string CreateFoid(string featureUid) {
            ArgumentException.ThrowIfNullOrWhiteSpace(featureUid);

            var parts = featureUid.Split(':');
            if (parts.Length > 2 || !Guid.TryParse(parts[0], out var guid) ||
                (parts.Length == 2 && string.IsNullOrWhiteSpace(parts[1])))
                throw new ArgumentException($"Feature UID '{featureUid}' is not a supported S-101 feature UID.", nameof(featureUid));

            return $"{AgencyCode}:{guid.ToStableUInt64()}:{(parts.Length == 2 ? parts[1] : "1")}";
        }

        /// <summary>Formats the complete topology mapping, preserving the stable point fallback for unmapped points.</summary>
        /// <param name="featureUid">The concrete source or generated feature UID.</param>
        /// <param name="primitive">The spatial primitive being emitted.</param>
        /// <param name="mappingFoid">The topology lookup containing ordered reference arrays.</param>
        /// <param name="geometry">The comma-separated references, or the stable point reference when applicable.</param>
        /// <returns>Whether a usable geometry reference was resolved.</returns>
        private static bool TryResolveGeometry(string featureUid, Primitive primitive, IDictionary<string, string[]> mappingFoid, out string geometry) {
            if (TryGetValue(mappingFoid, featureUid, out var references) &&
                references is { Length: > 0 } && references.All(reference => !string.IsNullOrWhiteSpace(reference))) {
                // YAML stores multiple topology references as one ordered, comma-separated value.
                geometry = string.Join(',', references);
                return true;
            }

            if (primitive is Primitive.Curve or Primitive.Surface) {
                geometry = string.Empty;
                return false;
            }

            var uid = featureUid.Split(':', 2)[0];
            geometry = $"P{Guid.Parse(uid).ToStableUInt64()}";
            return true;
        }

        private static string? ResolveMasks(
            string featureUid,
            Primitive primitive,
            IEnumerable<SurfaceFeature> surfaces) {
            if (primitive != Primitive.Surface)
                return null;

            var topologySurface = surfaces.FirstOrDefault(
                e => string.Equals(e.Ref, featureUid, StringComparison.OrdinalIgnoreCase));

            if (topologySurface == null)
                return null;

            var masks = new[] {
                topologySurface.Masks1?.Select(e => $"C{e}:1"),
                topologySurface.Masks2?.Select(e => $"C{e}:2")
            }.Where(e => e != null).SelectMany(e => e!).ToArray();

            return masks.Length == 0 ? null : string.Join(",", masks);
        }

        /// <summary>Looks up topology references without relying on the dictionary's UID casing.</summary>
        /// <param name="values">Topology mappings keyed by UID.</param>
        /// <param name="key">The UID to resolve.</param>
        /// <param name="value">The existing ordered references, or an empty array when absent.</param>
        /// <returns>Whether the UID exists in the mapping.</returns>
        private static bool TryGetValue(IDictionary<string, string[]> values, string key, out string[] value) {
            if (values.TryGetValue(key, out value!))
                return true;

            foreach (var entry in values) {
                if (!string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
                    continue;

                value = entry.Value;
                return true;
            }

            value = [];
            return false;
        }
    }
}
