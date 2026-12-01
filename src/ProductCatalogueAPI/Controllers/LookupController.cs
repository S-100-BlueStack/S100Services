using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Export;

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
            var available = mode is SendToIcEncMode.Simulation or SendToIcEncMode.Live;
            var reason = mode switch {
                SendToIcEncMode.Simulation or SendToIcEncMode.Live => null,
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
            new { Name = "S-102", Export = false, ExternalExport = true, Validation = false, Publication = true },
            new { Name = "S-122", Export = false, ExternalExport = false, Validation = false, Publication = false },
            new { Name = "S-128", Export = false, ExternalExport = false, Validation = false, Publication = false }
        });

        [HttpGet("productstates")]
        public IActionResult GetProductStates() {
            var values = Enum.GetValues<ResponseTypes.ProductStatus>()
              .Select(e => new {
                  Id = (int)e,
                  Name = e == ResponseTypes.ProductStatus.Frozen ? "Hold" : Regex.Replace(e.ToString(), "(?<!^)([A-Z])", " $1")
              });

            return Ok(values);
        }

        [HttpGet("specificusages")]
        public IActionResult GetSpecificUsages() {
            var values = Enum.GetValues<RequestTypes.SpecificUsage>()
                .Select(e => new {
                    Id = (int)e,
                    Name = e switch {
                        RequestTypes.SpecificUsage.NavigationalPurposeOverview => "Navigational Purpose Overview",
                        RequestTypes.SpecificUsage.NavigationalPurposeGeneral => "Navigational Purpose General",
                        RequestTypes.SpecificUsage.NavigationalPurposeCoastal => "Navigational Purpose Coastal",
                        RequestTypes.SpecificUsage.NavigationalPurposeApproach => "Navigational Purpose Approach",
                        RequestTypes.SpecificUsage.NavigationalPurposeHarbour => "Navigational Purpose Harbour",
                        RequestTypes.SpecificUsage.NavigationalPurposeBerthing => "Navigational Purpose Berthing",

                        _ => throw new InvalidOperationException()
                    }
                });

            return Ok(values);
        }

        [HttpGet("exportformats")]
        public IActionResult GetExportFormats() {
            var values = ExportTargetContract.AllowedTargets
                .Select(name => new {
                    Name = name
                });

            return Ok(values);
        }

        /// <summary>Gets supported AOI package layers for the global map.</summary>
        [HttpGet("packagelayers")]
        public IActionResult GetPackageLayers() => Ok(Enum.GetValues<PackageLayer>().Select(layer => new { Id = (int)layer, Name = layer.ToString() }));

        /// <summary>Gets the product-specific export types whose encoders are currently implemented.</summary>
        [HttpGet("exporttypes")]
        public IActionResult GetExportTypes() {
            var values = ExportTargetContract.SupportedTargets
                .Select(name => new {
                    Name = name
                });

            return Ok(values);
        }
    }
}
