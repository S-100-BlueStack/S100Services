using Eventuous;
using Microsoft.AspNetCore.Http.HttpResults;
using static DataCatalague.Api.Domain.Events.DispatcherEvents;
using static DataCatalague.Api.Domain.Events.DispatcherEvents.V1;

namespace DataCatalague.Api.Domain
{
    public class Category : Aggregate<CategoryState>
    {
        public Task Create(string categoryId, string displayName, string? description, string prefix, string[]? automaticPipelineIds = null) {
            this.EnsureDoesntExist();
            this.Apply(new V1.CategoryCreated(categoryId, displayName, description, DateTimeOffset.UtcNow, prefix, automaticPipelineIds));
            return Task.CompletedTask;
        }

        /// <summary>Replaces the pipeline defaults used by future package creations.</summary>
        public Task UpdateAutomaticPipelines(string[] pipelineIds) {
            this.EnsureExists();
            if (!this.State.AutomaticPipelineIds.SequenceEqual(pipelineIds, StringComparer.Ordinal)) {
                this.Apply(new V1.CategoryAutomaticPipelinesUpdated(pipelineIds, DateTimeOffset.UtcNow));
            }
            return Task.CompletedTask;
        }

        public async Task UpdateSpecification(
                    string Version,
                    string Markdown
            ) {
            this.EnsureExists();
            this.Apply(new V1.CategorySpecificationUpdated(Version, Markdown, DateTime.UtcNow));
        }
    }

    public record CategoryId(string Value) : Id(Value);

    public record CategoryState : State<CategoryState>
    {
        public CategoryId? Id { get; set; }

        public string DisplayName { get; set; } = string.Empty;

        public string Prefix { get; set; } = string.Empty;

        /// <summary>Pipeline identifiers copied into bindings when a package is created.</summary>
        public IReadOnlyList<string> AutomaticPipelineIds { get; init; } = [];

        public string? Description { get; set; } = string.Empty;

        public Version? Version { get; set; } = null;

        public string? Markdown { get; set; } = null;

        public bool IsTerminated { get; set; }

        public DateTimeOffset LastUpdatedUtc { get; set; }

        public CategoryState() {
            this.On<V1.CategoryCreated>(Created);
            this.On<V1.CategorySpecificationUpdated>(UpdateSpecification);
            this.On<V1.CategoryAutomaticPipelinesUpdated>((state, e) => state with {
                AutomaticPipelineIds = e.PipelineIds.ToArray(),
                LastUpdatedUtc = e.UTC,
            });
        }

        static CategoryState Created(CategoryState state, V1.CategoryCreated e)
            => state with {
                Id = new(e.CategoryId),
                DisplayName = e.DisplayName,
                Prefix = e.Prefix ?? string.Empty,
                AutomaticPipelineIds = e.AutomaticPipelineIds?.ToArray() ?? [],
                Description = e.Description,
                IsTerminated = false,
                LastUpdatedUtc = e.UTC,
            };

        static CategoryState UpdateSpecification(CategoryState state, V1.CategorySpecificationUpdated e)
            => state with {
                Version = new Version(e.Version),
                Markdown = e.Markdown,
                LastUpdatedUtc = e.UTC,
            };
    }


    public class Binding : Aggregate<BindingState> {
        public async Task Create(
                    string BindingId,
                    string PackageId,
                    string PipelineId,
                    string? actor = null
            ) {
            this.EnsureDoesntExist();
            this.Apply(new V1.Binded(BindingId, PackageId, PipelineId, DateTime.UtcNow, actor));
        }

        public Task Restore(string? actor = null) {
            this.EnsureExists();
            if (this.State.IsActive) { throw new InvalidOperationException("Package is already assigned to this pipeline."); }
            this.Apply(new V1.Binded(this.State.Id!.Value, this.State.PackageId!.Value, this.State.PipelineId!.Value, DateTimeOffset.UtcNow, actor));
            return Task.CompletedTask;
        }

        public Task AddComment(Guid operationId, string text, string actor) {
            this.EnsureExists();
            if (!this.State.IsActive) { throw new InvalidOperationException("The binding is inactive."); }
            this.Apply(new V1.BindingCommentAdded(
                this.State.Id!.Value, this.State.PackageId!.Value, this.State.PipelineId!.Value,
                operationId, text, DateTimeOffset.UtcNow, actor));
            return Task.CompletedTask;
        }

        public Task Remove(string? actor = null) {
            this.EnsureExists();
            if (this.State.IsActive) {
                this.Apply(new V1.Unbound(this.State.Id!.Value, this.State.PackageId!.Value, this.State.PipelineId!.Value, DateTimeOffset.UtcNow, actor));
            }
            return Task.CompletedTask;
        }
    }

    public record BindingId(string Value) : Id(Value);

    public record BindingState : State<BindingState> {
        public bool IsActive { get; init; }
        public BindingId? Id { get; set; }

        public PackageId? PackageId { get; set; }

        public PipelineId? PipelineId { get; set; }

        public DateTimeOffset LastUpdatedUtc { get; set; }

        public BindingState() {
            this.On<V1.Binded>(Binded);
            this.On<V1.Unbound>((state, e) => state with { IsActive = false, LastUpdatedUtc = e.UTC });
            // Comments advance the stream version without changing assignment state.
            this.On<V1.BindingCommentAdded>((state, _) => state);
            this.On<V1.JobStatusChanged>((state, _) => state);
            this.On<V1.JobQcChanged>((state, _) => state);
        }

        static BindingState Binded(BindingState state, V1.Binded e)
            => state with {
                IsActive = true,
                Id = new(e.BindingId),
                PackageId = new(e.PackageId),
                PipelineId = new(e.PipelineId),
                LastUpdatedUtc =e.UTC,
            };
    }
}

namespace DataCatalague.Api.Domain.Commands
{

    public static class DispatcherCommands
    {
        public record CreateCategory(string CategoryId, string DisplayName, string? Description, string Prefix, string[]? AutomaticPipelineIds = null);

        public record UpdateAutomaticPipelines(string CategoryId, string[] PipelineIds);

        public record UpdateSpecificationCategory(string CategoryId, string Version, string Markdown);

        public record Bind(string BindingId, string PackageId, string PipelineId, string? Actor = null);

        public record RestoreBinding(string BindingId, string? Actor = null);

        public record Unbind(string BindingId, string? Actor = null);

        public record AddBindingComment(string BindingId, Guid OperationId, string Text, string Actor);
    }
}

namespace DataCatalague.Api.Domain.Events
{
    public static class DispatcherEvents
    {
        public static class V1
        {
            [EventType("V1.CategoryCreated")]
            public record CategoryCreated(
                    string CategoryId,
                    string DisplayName,
                    string? Description,
                    DateTimeOffset UTC,
                    string? Prefix = null,
                    string[]? AutomaticPipelineIds = null
                );

            [EventType("V1.CategoryAutomaticPipelinesUpdated")]
            public record CategoryAutomaticPipelinesUpdated(string[] PipelineIds, DateTimeOffset UTC);

            [EventType("V1.CategorySpecificationUpdated")]
            public record CategorySpecificationUpdated(
                    string Version,
                    string Markdown,
                    DateTimeOffset UTC
                );


            [EventType("V1.BindingCommentAdded")]
            public record BindingCommentAdded(
                string BindingId, string PackageId, string PipelineId, Guid OperationId,
                string Text, DateTimeOffset UTC, string Actor);

            [EventType("V1.JobStatusChanged")]
            public record JobStatusChanged(
                string BindingId, string PackageId, string PipelineId, string WorkspaceId, Guid AssignmentRoundId,
                string Before, string After, DateTimeOffset UTC, string Actor);

            [EventType("V1.JobQcChanged")]
            public record JobQcChanged(
                string BindingId, string PackageId, string PipelineId, string WorkspaceId, Guid AssignmentRoundId,
                string Action, string CompilationBefore, string CompilationAfter, string QcBefore, string QcAfter,
                DateTimeOffset UTC, string Actor, string? Reason = null);

            [EventType("V1.Unbound")]
            public record Unbound(string BindingId, string PackageId, string PipelineId, DateTimeOffset UTC, string? Actor = null);

            [EventType("V1.Binded")]
            public record Binded(
                    string BindingId,
                    string PackageId,
                    string PipelineId,
                    DateTimeOffset UTC,
                    string? Actor = null
                );
        }
    }
}
