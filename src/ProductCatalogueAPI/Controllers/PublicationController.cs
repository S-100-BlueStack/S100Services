using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductCatalogueAPI.Services.Scheduling;
using ProductCatalogue.Contracts;
using SendToIcEncMode = ProductCatalogue.Contracts.SendToIcEncMode;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.Data.Models;
using ProductCatalogueAPI.Data.Repositories;
using ProductCatalogueAPI.Options;
using ProductCatalogueAPI.Services.Distribution;
using ProductCatalogueAPI.Services.Export;
using ProductCatalogueAPI.Services.Locking;
using ProductCatalogueAPI.Services.ValidationEmail;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI.Controllers
{
    /// <summary>Identifies a terminal publication job and independently verified outcome for its exact revision.</summary>
    public sealed record ReconcileOrphanedEncDeliveryRequest(Guid RevisionId, [Required, StringLength(100)] string JobId,
        [Required] bool? ReceivedByIcEnc, [Required] bool? WorkerStopped, [Required, StringLength(128)] string EvidenceReference);

    /// <summary>Result of an operator's direct check of the IC-ENC intake.</summary>
    public sealed record ReconcileIcEncDeliveryRequest(bool ReceivedByIcEnc);
    /// <summary>Operator fallback for a verified IC-ENC rejection when automated email processing cannot complete.</summary>
    public sealed record ManualIcEncAcknowledgementRequest(string DatasetName, string ProductSpecification, int Edition, int Update, string Decision, string NoticeReference, string? Reason = null, Guid? DeliveryId = null);

    [Authorize("productmanager:distribute")]
    [ApiController]
    [Route("publication")]
    public sealed partial class PublicationController(
        ScheduledPublication publication,
        ScheduledJobRepository jobs,
        IOptionsMonitor<SendToIcEncOptions> sendToIcEncOptions,
        TimeProvider timeProvider,
        IS128Catalogue productManager,
        IIcEncDeliveryRepository? deliveryRepository = null,
        IcEncAcknowledgementService? acknowledgementService = null
    ) : ControllerBase
    {
        private readonly IOptionsMonitor<SendToIcEncOptions> _sendToIcEncOptions = sendToIcEncOptions;
        private readonly TimeProvider _timeProvider = timeProvider;
        private readonly IS128Catalogue _electronicProductManager = productManager;
        private readonly IIcEncDeliveryRepository? _deliveryRepository = deliveryRepository;
        private readonly IcEncAcknowledgementService? _acknowledgementService = acknowledgementService;

        /// <summary>
        /// Queues delivery of the ready S-57 or S-101 candidate to IC-ENC. Simulation mode performs no transfer.
        /// Live delivery requires X-ICENC-Operator-Key in the request header.
        /// </summary>
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [HttpPost("{datasetName}", Name = "PublishProduct")]
        public async Task<IActionResult> UploadSingularProduct(
            string datasetName,
            CancellationToken cancellationToken,
            [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null
        ) {
            var mode = _sendToIcEncOptions.CurrentValue.Mode;
            if (mode is not (SendToIcEncMode.Simulation or SendToIcEncMode.Live))
                return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Publication is disabled.");

            if (mode == SendToIcEncMode.Live) {
                var provided = operatorKey ?? Request.Headers["X-ICENC-Operator-Key"].ToString();
                if (!HasLiveOperatorKey(provided))
                    return StatusCode(StatusCodes.Status403Forbidden);
            }

            var product = ExportProductResolver.Resolve(_electronicProductManager, datasetName);
            if (product is null)
                return NotFound();
            if (product.ProductSpecification is not (ProductSpecification.S57 or ProductSpecification.S101))
                return Conflict("Use the appropriate publication route for this product.");
            if (_deliveryRepository is not null && await _deliveryRepository.IsPackageMemberAsync(product.DatasetName, product.ProductSpecification, cancellationToken))
                return Conflict("The selected candidate belongs to a paired ENC package.");
            var job = await publication.QueueMemberAsync(product.DatasetName, product.ProductSpecification, mode, cancellationToken);
            return job is Guid id ? Accepted($"jobs/{id:D}", new { jobId = id }) : Conflict("The exact candidate is no longer ready.");
        }

        /// <summary>
        /// Resolves an uncertain delivery after an operator checks IC-ENC's intake.
        /// Set ReceivedByIcEnc to false only after confirming that the receiver has no copy;
        /// the candidate then becomes ready for another send. A confirmed receipt remains InTransit.
        /// </summary>
        [HttpPost("deliveries/{deliveryId:guid}/reconcile")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<IActionResult> ReconcileDelivery(Guid deliveryId, [FromBody] ReconcileIcEncDeliveryRequest request,
            CancellationToken cancellationToken, [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
            if (_sendToIcEncOptions.CurrentValue.Mode != SendToIcEncMode.Live || _deliveryRepository is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!HasLiveOperatorKey(operatorKey ?? Request.Headers["X-ICENC-Operator-Key"].ToString()))
                return StatusCode(StatusCodes.Status403Forbidden);
            if (!await _deliveryRepository.ReconcileAsync(deliveryId, request.ReceivedByIcEnc,
                User?.Identity?.Name, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
                return Conflict("The delivery is no longer uncertain or the product is no longer in transit.");
            return Ok();
        }

        /// <summary>Resolves a live handoff whose original publication worker stopped before recording the provider result.</summary>
        [HttpPost("deliveries/{deliveryId:guid}/reconcile-orphan")]
        public async Task<IActionResult> ReconcileOrphanedDelivery(Guid deliveryId, [FromBody] ReconcileOrphanedEncDeliveryRequest request,
            CancellationToken cancellationToken, [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
            if (_sendToIcEncOptions.CurrentValue.Mode != SendToIcEncMode.Live || _deliveryRepository is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!HasLiveOperatorKey(operatorKey))
                return Forbid();
            if (deliveryId == Guid.Empty || request.RevisionId == Guid.Empty || request.ReceivedByIcEnc is not bool received ||
                request.WorkerStopped != true || string.IsNullOrWhiteSpace(request.JobId) || string.IsNullOrWhiteSpace(request.EvidenceReference) ||
                request.EvidenceReference.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '#' or '/')))
                return BadRequest("Provide the original job, revision, confirmed provider outcome, stopped worker and an opaque evidence reference.");

            if (!Guid.TryParse(request.JobId, out var jobId) || !await jobs.IsTerminalPublicationAsync(jobId, cancellationToken))
                return Conflict("The original publication job must have a terminal state.");
            return await _deliveryRepository.ReconcileOrphanedEncAsync(deliveryId, request.RevisionId, request.JobId, received,
                request.EvidenceReference, User.Identity?.Name, cancellationToken) ? Ok() : Conflict();
        }

        /// <summary>
        /// Manually applies a verified IC-ENC rejection. The mailbox workflow
        /// calls the same acknowledgement service using Email as the source and a stable message ID.
        /// A transfer receipt is not evidence of acceptance.
        /// </summary>
        [HttpPost("acknowledgements")]
        [ProducesResponseType(StatusCodes.Status202Accepted)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<IActionResult> AcknowledgeDelivery([FromBody] ManualIcEncAcknowledgementRequest request,
            CancellationToken cancellationToken, [FromHeader(Name = "X-ICENC-Operator-Key")] string? operatorKey = null) {
            if (_sendToIcEncOptions.CurrentValue.Mode != SendToIcEncMode.Live || _acknowledgementService is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!HasLiveOperatorKey(operatorKey ?? Request.Headers["X-ICENC-Operator-Key"].ToString()))
                return StatusCode(StatusCodes.Status403Forbidden);
            if (request is null || !Enum.TryParse<ProductSpecification>(request.ProductSpecification, true, out var specification) ||
                specification is not (ProductSpecification.S57 or ProductSpecification.S101) ||
                !Enum.TryParse<IcEncDecision>(request.Decision, true, out var decision) ||
                decision != IcEncDecision.Rejected)
                return BadRequest("Specify S57 or S101 and Rejected. Live acceptance requires a matched IC-ENC mailbox notice.");

            try {
                var result = await _acknowledgementService.RecordAsync(new IcEncAcknowledgement(request.DatasetName,
                    specification, request.Edition, request.Update, decision, request.NoticeReference,
                    IcEncAcknowledgementSource.Manual, Reason: request.Reason, DeliveryId: request.DeliveryId), cancellationToken);
                if (result is null)
                    return Conflict("No current delivered revision matches this notice, or a different outcome was already recorded.");
                return Accepted(new { result.DeliveryId, result.PackageId, result.ReadyForFinalization, result.AlreadyRecorded });
            }
            catch (ArgumentException ex) { return BadRequest(ex.Message); }
        }

        private bool HasLiveOperatorKey(string? provided) {
            var configured = _sendToIcEncOptions.CurrentValue.OperatorKey;
            return !string.IsNullOrEmpty(configured) && !string.IsNullOrEmpty(provided) &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configured)), SHA256.HashData(Encoding.UTF8.GetBytes(provided)));
        }

    }
}
