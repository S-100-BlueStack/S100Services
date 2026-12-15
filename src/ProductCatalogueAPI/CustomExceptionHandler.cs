using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogueAPI.Production;
using ProductCatalogueAPI.Services.BathymetricSurfaces;
using ProductCatalogueAPI.Catalogue;
using S100FC.ProductCatalogue;

namespace ProductCatalogueAPI
{
    public class CustomExceptionHandler(ILogger<CustomExceptionHandler> logger) : IExceptionHandler
    {
        private const string ProblemDetailsContentType = "application/problem+json";
        private readonly ILogger<CustomExceptionHandler> _logger = logger;

        public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken) {
            var statusCode = exception switch {
                BadHttpRequestException => StatusCodes.Status400BadRequest,
                UnauthorizedAccessException => StatusCodes.Status401Unauthorized,
                WorkflowConflict or ProductMappingIntegrityException => StatusCodes.Status409Conflict,
                InvalidDataException or System.Xml.XmlException => StatusCodes.Status400BadRequest,
                BathymetricValidationUnavailableException or CatalogueUnavailableException => StatusCodes.Status503ServiceUnavailable,

                _ => StatusCodes.Status500InternalServerError
            };
            if (exception is CatalogueUnavailableException)
                _logger.LogWarning("S-128 catalogue is temporarily unavailable.");
            else if (exception is ProductMappingIntegrityException)
                _logger.LogWarning("S-128 dataset identity or mapping is ambiguous or invalid.");
            else
                _logger.LogError("Request failed with {FailureType}.", exception.GetType().Name);

            var problemDetails = new ProblemDetails {
                Title = exception switch {
                    WorkflowConflict => "The package, candidate, evidence or lease no longer permits this operation.",
                    BathymetricValidationUnavailableException => "S-102 verification is unavailable.",
                    CatalogueUnavailableException => "The S-128 catalogue snapshot is temporarily unavailable.",
                    ProductMappingIntegrityException => "The dataset identity or mapping is ambiguous or invalid.",
                    _ => "An error occurred while processing your request."
                },
                Status = statusCode,
                Instance = httpContext.Request.Path,
            };

            httpContext.Response.StatusCode = statusCode;
            await httpContext.Response.WriteAsJsonAsync(
                problemDetails,
                options: null,
                contentType: ProblemDetailsContentType,
                cancellationToken: cancellationToken
            );

            return true;
        }
    }
}
