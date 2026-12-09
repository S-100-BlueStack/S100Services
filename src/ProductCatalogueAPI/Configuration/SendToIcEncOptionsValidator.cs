using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using Microsoft.Extensions.Options;

namespace ProductCatalogueAPI.Options
{
    public sealed class SendToIcEncOptionsValidator(IHostEnvironment environment) : IValidateOptions<SendToIcEncOptions>
    {
        /// <summary>Rejects simulated publication outside Development and requires operator approval for live delivery.</summary>
        public ValidateOptionsResult Validate(string? name, SendToIcEncOptions options) {
            ArgumentNullException.ThrowIfNull(options);

            if (options.Mode == SendToIcEncMode.Disabled)
                return ValidateOptionsResult.Success;
            if (options.Mode == SendToIcEncMode.Simulation)
                return environment.IsDevelopment() ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("Simulated publication is allowed only in Development.");
            if (options.Mode != SendToIcEncMode.Live)
                return ValidateOptionsResult.Fail("SendToIcEnc:Mode is unknown.");
            return !string.IsNullOrWhiteSpace(options.OperatorKey)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Live IC-ENC delivery requires an API operator key.");
        }
    }
}
