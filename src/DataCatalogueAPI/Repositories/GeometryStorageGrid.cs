namespace DataCatalague.Api.Repositories;

/// <summary>Verifies an ordinate against the single provable nearest destination grid node.</summary>
internal readonly record struct GeometryStorageGrid(double Origin, double Scale)
{
    internal double? Step {
        get {
            var step = 1d / this.Scale;
            return double.IsFinite(step) && step > 0d ? step : null;
        }
    }

    internal double? DifferenceInSteps(double prepared, double stored) {
        var difference = Math.Abs(stored - prepared) * this.Scale;
        return this.Step.HasValue && double.IsFinite(difference) ? difference : null;
    }

    internal bool IsExpectedNode(double prepared, double stored) {
        if (this.Step is not { } step || !this.TryGetNearestIndex(prepared, out var index) ||
            !this.TryGetNearestIndex(stored, out var storedIndex) || storedIndex != index) { return false; }
        // Division and multiplication by the reciprocal can decode the same node
        // to different doubles after the false origin is added back.
        return stored.Equals(this.Origin + index / this.Scale) ||
            stored.Equals(this.Origin + index * step);
    }

    private bool TryGetNearestIndex(double value, out double index) {
        index = 0;
        if (!this.Step.HasValue || !double.IsFinite(this.Origin) || !double.IsFinite(value)) { return false; }

        var offset = value - this.Origin;
        var gridPosition = offset * this.Scale;
        // Beyond this range adjacent half steps are no longer distinct in a double.
        if (!double.IsFinite(gridPosition) || gridPosition < 0 || gridPosition >= 4_503_599_627_370_496d) { return false; }

        index = Math.Round(gridPosition, MidpointRounding.ToEven);
        // Bound floating-point error in both arithmetic operations. Ambiguous
        // half cells fail closed without assuming the provider's tie-breaking rule.
        var lower = Math.BitDecrement(Math.BitDecrement(offset) * this.Scale);
        var upper = Math.BitIncrement(Math.BitIncrement(offset) * this.Scale);
        return lower > index - 0.5d && upper < index + 0.5d;
    }
}
