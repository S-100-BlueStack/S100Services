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
    /// <summary>Place an independent dataset on hold.</summary>
    Hold,
    /// <summary>Release an independent dataset hold.</summary>
    Release,
    /// <summary>Pause delivery of an ENC package.</summary>
    Pause,
    /// <summary>Resume delivery of an ENC package.</summary>
    Resume,
    /// <summary>Retire the exact rejected delivery evidence.</summary>
    Acknowledge
}
