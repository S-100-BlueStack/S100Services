namespace ProductCatalogue.Contracts;

/// <summary>Persisted transfer profile for an exact delivery.</summary>
public enum SendToIcEncMode
{
    /// <summary>No delivery is permitted.</summary>
    Disabled = 0,
    /// <summary>Development-only handoff with synthetic acceptance and no provider contact.</summary>
    Simulation = 1,
    /// <summary>Delivery can contact the configured IC-ENC provider.</summary>
    Live = 2
}
