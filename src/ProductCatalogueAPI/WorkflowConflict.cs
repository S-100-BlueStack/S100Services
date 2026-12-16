namespace ProductCatalogueAPI;

/// <summary>A conditional write lost its precondition. Roll back the entire operation.</summary>
internal sealed class WorkflowConflict : Exception
{
    internal static void Require(bool condition) {
        if (!condition) throw new WorkflowConflict();
    }
}
