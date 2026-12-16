using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.ScheduledJobState;
using static ProductCatalogue.Contracts.ScheduledJobType;

namespace ProductCatalogueAPI.Services.Scheduling;

/// <summary>Classifies worker failures and retries only safe work within the reserved budget.</summary>
internal static class RetryPolicy
{
    internal static ScheduledJobState FailureState(ScheduledJobType type, int attempt, int budget, JobFailureCode code) {
        if (code == JobFailureCode.BathymetricCancelled) return Cancelled;
        if (attempt >= budget || type is PublishDataset or PublishBathymetricSurface) return Failed;
        return code is JobFailureCode.ExecutionFailed or JobFailureCode.LeaseExpired or JobFailureCode.CompilerUnavailable or
            JobFailureCode.ValidatorUnavailable or JobFailureCode.TransferInterrupted or JobFailureCode.ExecutionTimeout or
            JobFailureCode.RegistrationUnavailable or JobFailureCode.BathymetricProductionFailed or
            JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed ? Pending : Failed;
    }

    internal static bool AcceptsFailure(ScheduledJobType type, JobFailureCode failure) => failure switch {
        JobFailureCode.BathymetricInvalidSource or JobFailureCode.BathymetricProductionFailed or JobFailureCode.BathymetricValidationFailed or
        JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed or JobFailureCode.BathymetricCancelled =>
            type == ScheduledJobType.ExportBathymetricSurface,
        JobFailureCode.CompilerUnavailable or JobFailureCode.ProductionFailed => type == ScheduledJobType.ExportDataset,
        JobFailureCode.ValidatorUnavailable => type == ScheduledJobType.ValidateDataset,
        JobFailureCode.TransferUncertain => type is PublishDataset or PublishBathymetricSurface,
        JobFailureCode.RegistrationUnavailable => type == ScheduledJobType.CatalogueDataset,
        JobFailureCode.ExecutionFailed or JobFailureCode.ExecutionNotImplemented or JobFailureCode.TransferInterrupted or
        JobFailureCode.ExecutionTimeout or JobFailureCode.InvalidSource or JobFailureCode.VersionConflict or JobFailureCode.ResultRejected => true,
        _ => false
    };
}
