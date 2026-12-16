using ProductCatalogue.Contracts;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Contracts;

using ProductCatalogueAPI.Options;


namespace ProductCatalogueAPI.Controllers
{
    [Authorize("productmanager:access")]
    [ApiController]
    [Route("[controller]")]
    public class LookupController(IOptionsMonitor<SendToIcEncOptions> sendToIcEncOptions) : ControllerBase
    {

        private readonly IOptionsMonitor<SendToIcEncOptions> _sendToIcEncOptions = sendToIcEncOptions;

        [HttpGet("capabilities")]
        [ProducesResponseType(typeof(ProductCatalogueCapabilitiesResponse), StatusCodes.Status200OK)]
        public IActionResult GetCapabilities() {
            var mode = _sendToIcEncOptions.CurrentValue.Mode;
            var available = mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation;
            var reason = mode switch {
                SendToIcEncMode.Live or SendToIcEncMode.Simulation => null,
                SendToIcEncMode.Disabled => "Publication is disabled.",
                _ => "The configured publication mode is unsupported."
            };

            return Ok(new ProductCatalogueCapabilitiesResponse {
                SendToIcEnc = new SendToIcEncCapabilityResponse {
                    Mode = mode.ToString(),
                    Available = available,
                    Reason = reason
                }
            });
        }

        /// <summary>Lists recognized specifications and their implemented workflow capabilities.</summary>
        [HttpGet("productspecifications")]
        public IActionResult GetProductSpecifications() => Ok(new[] {
            new { Name = "S-57", Export = true, ExternalExport = false, Validation = false, Publication = true },
            new { Name = "S-101", Export = true, ExternalExport = false, Validation = true, Publication = true },
            new { Name = "S-102", Export = true, ExternalExport = true, Validation = true, Publication = _sendToIcEncOptions.Get(ProductCatalogueAPI.Options.SendToIcEncOptions.BathymetricSectionName).Mode is SendToIcEncMode.Live or SendToIcEncMode.Simulation },
            new { Name = "S-122", Export = false, ExternalExport = false, Validation = false, Publication = false },
            new { Name = "S-128", Export = false, ExternalExport = false, Validation = false, Publication = false }
        });

        /// <summary>Returns the shared lifecycle names used by all products and packages.</summary>
        [HttpGet("lifecycles")]
        public IActionResult Lifecycles() => Ok(Enum.GetNames<LifecycleStatus>());
    }
}
