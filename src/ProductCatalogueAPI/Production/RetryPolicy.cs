using ProductCatalogue.Contracts;
using static ProductCatalogue.Contracts.ScheduledJobType;
using static ProductCatalogue.Contracts.ScheduledJobState;


namespace ProductCatalogueAPI.Production;

public sealed partial class PackageWorkflow
{
    internal static ScheduledJobState FailureState(ScheduledJobType type, int attempt, int budget, JobFailureCode code) {
        if (code == JobFailureCode.BathymetricCancelled) return Cancelled;
        if (attempt >= budget || type is PublishDataset or PublishBathymetricSurface) return Failed;
        return code is JobFailureCode.ExecutionFailed or JobFailureCode.LeaseExpired or JobFailureCode.CompilerUnavailable or
            JobFailureCode.ValidatorUnavailable or JobFailureCode.TransferInterrupted or JobFailureCode.ExecutionTimeout or
            JobFailureCode.RegistrationUnavailable or JobFailureCode.BathymetricProductionFailed or
            JobFailureCode.BathymetricValidatorUnavailable or JobFailureCode.BathymetricArtifactUploadFailed ? Pending : Failed;
    }

}