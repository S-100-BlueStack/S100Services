using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using Microsoft.Extensions.Options;

namespace ProductCatalogueAPI.Options
{
    public sealed class SendToIcEncOptionsValidator : IValidateOptions<SendToIcEncOptions>
    {
        public ValidateOptionsResult Validate(string? name, SendToIcEncOptions options) {
            ArgumentNullException.ThrowIfNull(options);

            if (options.Mode is SendToIcEncMode.Disabled or SendToIcEncMode.Simulation)
                return ValidateOptionsResult.Success;
            if (options.Mode != SendToIcEncMode.Live)
                return ValidateOptionsResult.Fail("SendToIcEnc:Mode is unknown.");
            return !string.IsNullOrWhiteSpace(options.OperatorKey)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Live IC-ENC delivery requires an API operator key.");
        }
    }
}
