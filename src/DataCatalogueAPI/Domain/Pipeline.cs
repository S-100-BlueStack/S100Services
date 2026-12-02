using Eventuous;
using static DataCatalague.Api.Domain.PipelineEvents;

namespace DataCatalague.Api.Domain
{
    /// <summary>A pipeline work area identified by its coverage feature.</summary>
    public record Workspace(string DisplayName, DisplayScale DisplayScale, string GeometryRef)
    {
        // The coverage GlobalID remains stable when a workspace is renamed in future.
        public string Id => Guid.Parse(GeometryRef[(GeometryRef.IndexOf("::", StringComparison.Ordinal) + 2)..]).ToString("D");
    }

    public sealed class WorkspaceConflictException(string message) : Exception(message);

    public record PipelineId(string Value) : Id(Value);

    public record PipelineState : State<PipelineState>
    {
        public PipelineId? Id { get; set; }

        public string DisplayName { get; set; } = string.Empty;

        public string? Description { get; set; } = string.Empty;

        public Workspace[] Workspaces = [];

        public DateTimeOffset LastUpdatedUtc { get; set; }

        public PipelineState() {
            this.On<V1.PipelineCreated>(Created);
            this.On<V1.WorkspaceAdded>(WorkspaceAdded);
            // Retained streams can contain these events. Ownership now lives on coverage.
            this.On<V1.WorkspaceLocked>((state, e) => state with { LastUpdatedUtc = e.UTC });
            this.On<V1.WorkspaceUnlocked>((state, e) => state with { LastUpdatedUtc = e.UTC });
        }

        static PipelineState Created(PipelineState state, V1.PipelineCreated e)
            => state with {
                Id = new(e.PipelineId),
                DisplayName = e.DisplayName,
                Description = e.Description,
                LastUpdatedUtc = e.CreatedUTC,
            };

        static PipelineState WorkspaceAdded(PipelineState state, V1.WorkspaceAdded e)
            => state with {
                Workspaces = [.. state.Workspaces, new(e.DisplayName, e.DisplayScale, e.GeometryRef)],
                LastUpdatedUtc = e.UTC,
            };
    }

    public class Pipeline : Aggregate<PipelineState>
    {
        public async Task Create(
                    string PipelineId,
                    string DisplayName,
                    string? Description
            ) {
            this.EnsureDoesntExist();
            this.Apply(new V1.PipelineCreated(PipelineId, DisplayName, Description, DateTime.UtcNow));
        }

        public async Task CreateWorkspace(
                    string DisplayName,
                    DisplayScale DisplayScale,
                    string GeometryRef
            ) {
            this.EnsureExists();
            if (this.State.Workspaces.Any(w => string.Equals(w.DisplayName, DisplayName, StringComparison.OrdinalIgnoreCase))) {
                throw new WorkspaceConflictException("A workspace with this name already exists in the pipeline.");
            }
            this.Apply(new V1.WorkspaceAdded(DisplayName, DisplayScale, GeometryRef, DateTime.UtcNow));
        }
    }

    public static class PipelineCommands
    {
        public record Create(string PipelineId, string DisplayName, string? Description = default);

        public record CreateWorkspace(string PipelineId, string DisplayName, DisplayScale DisplayScale, string GeometryRef);
    }

    public static class PipelineEvents
    {
        public static class V1
        {
            [EventType("V1.WorkspaceLocked")]
            public record WorkspaceLocked(string WorkspaceId, string Owner, DateTimeOffset UTC);

            [EventType("V1.WorkspaceUnlocked")]
            public record WorkspaceUnlocked(string WorkspaceId, string Username, DateTimeOffset UTC);

            [EventType("V1.PipelineCreated")]
            public record PipelineCreated(
                    string PipelineId,
                    string DisplayName,
                    string? Description,
                    DateTimeOffset CreatedUTC
                );

            [EventType("V1.WorkspaceAdded")]
            public record WorkspaceAdded(
                    string DisplayName,
                    DisplayScale DisplayScale,
                    string GeometryRef,
                    DateTimeOffset UTC
                );
        }
    }

    public static class PipelineExtension
    {
    }
}
