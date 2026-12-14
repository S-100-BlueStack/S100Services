using System.Text.Json.Serialization;

namespace ProductCatalogue.Contracts;

/// <summary>Operator commands advertised for the exact resource returned by the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductAction>))]
public enum ProductAction
{
    /// <summary>Submit a ready package or standalone dataset for distribution.</summary>
    Publish,
    /// <summary>Retire an eligible unsent candidate.</summary>
    Discard,
    /// <summary>Place a standalone S-102 dataset on hold.</summary>
    Hold,
    /// <summary>Release a standalone S-102 dataset hold.</summary>
    Release,
    /// <summary>Hold an ENC package, including all its members.</summary>
    Pause,
    /// <summary>Release the package hold for all ENC members.</summary>
    Resume,
    /// <summary>Retire the exact rejected delivery evidence.</summary>
    Acknowledge,
    /// <summary>Retry registration of the exact accepted package or standalone dataset without another distributor handoff.</summary>
    RetryRegistration,
    /// <summary>Start initial standalone production or retry its retained source observation.</summary>
    Export,
    /// <summary>Retry exhausted ENC validation using the original exchange set.</summary>
    RetryValidation
}
