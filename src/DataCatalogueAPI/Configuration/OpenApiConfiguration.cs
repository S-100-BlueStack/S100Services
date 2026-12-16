using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using DataCatalague.Api.OpenApi;
using Microsoft.OpenApi;

namespace DataCatalague.Api.Configuration;

/// <summary>
/// Registers one OpenAPI document per supported API version.
/// </summary>
public static class OpenApiConfiguration
{
    /// <summary>
    /// Adds an OpenAPI document for every entry in <see cref="ApiVersions.DocumentNames"/>.
    /// Each document only contains the operations whose API explorer group name matches,
    /// which is how the versions stay cleanly separated.
    /// </summary>
    /// <param name="services">The service collection to add the documents to.</param>
    /// <returns>The same <paramref name="services"/> instance, to allow chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="services"/> is <see langword="null"/>.
    /// </exception>
    public static IServiceCollection AddVersionedOpenApiDocuments(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        foreach (var documentName in ApiVersions.DocumentNames) {
            // Captured per iteration so each options delegate closes over its own name.
            var name = documentName;

            services.AddOpenApi(name, options => {
                options.ShouldInclude = description =>
                    string.Equals(description.GroupName, name, StringComparison.OrdinalIgnoreCase);

                options.AddDocumentTransformer<ApiVersionDocumentTransformer>();
                options.AddSchemaTransformer((schema, context, _) => {
                    // The positional record constructor also serves full MCP reads.
                    // Only the REST projection allows this property to be absent.
                    if (context.JsonTypeInfo.Type == typeof(WorkspacePackageResponse)) {
                        schema.Required?.Remove("aoi");
                    }
                    if (context.JsonTypeInfo.Type == typeof(PackageMetadataBatchRequest) && schema.Properties is { } batch) {
                        batch["packageIds"] = PackageIdsSchema(1, false);
                    }
                    if (context.JsonTypeInfo.Type == typeof(CreatePackageRequest) && schema.Properties is { } create) {
                        create["referencedPackageIds"] = PackageIdsSchema(0, true);
                    }
                    if (context.JsonTypeInfo.Type == typeof(PackageDescriptionEditEntryRequest) && schema.Properties is { } entries) {
                        schema.AdditionalPropertiesAllowed = false;
                        // The formatter keeps the original number token to distinguish integers
                        // from fractional/exponent forms and defer reference bounds to the revision check.
                        entries["currentIndex"] = IndexSchema("Current snapshot index. May include language or text replacements.");
                        entries["originalIndex"] = IndexSchema("Creation snapshot index. Use this property alone.");
                        entries["text"] = new OpenApiSchema {
                            Type = JsonSchemaType.String, MinLength = 1, MaxLength = PackageDescriptionEdit.MaximumTextLength,
                            Description = "Nonblank plain text. Optional with currentIndex. Null is invalid.",
                        };
                    }
                    if (context.JsonTypeInfo.Type == typeof(PackageEditRequest)) {
                        schema.AdditionalPropertiesAllowed = false;
                        if (schema.Properties is { } fields && fields.TryGetValue("descriptions", out var description) &&
                            description is OpenApiSchema collection) {
                            var items = collection.Items ?? collection.OneOf?.OfType<OpenApiSchema>()
                                .FirstOrDefault(option => option.Type == JsonSchemaType.Array)?.Items;
                            if (items is not null) {
                                fields["descriptions"] = new OpenApiSchema {
                                    Type = JsonSchemaType.Array, Items = items, MaxItems = PackageDescriptionEdit.MaximumEntries,
                                    Description = "Version 2 only. The entire ordered desired list. Omit to preserve; use [] to clear. Null is invalid.",
                                };
                            }
                        }
                    }
                    return Task.CompletedTask;
                });
            });
        }

        return services;
    }

    private static OpenApiSchema PackageIdsSchema(int minimum, bool nullable) => new() {
        Type = nullable ? JsonSchemaType.Array | JsonSchemaType.Null : JsonSchemaType.Array,
        MinItems = minimum,
        MaxItems = PackageIdList.MaximumIds,
        UniqueItems = true,
        Description = nullable ? "Ordered references to existing Packages, fixed at creation. Omit, send null or [] for none." : null,
        Items = new OpenApiSchema {
            Type = JsonSchemaType.String,
            MinLength = 1,
            MaxLength = PackageIdList.MaximumIdLength,
            Description = "A nonblank exact canonical ID of at most 200 decoded UTF-16 code units.",
        },
    };

    private static OpenApiSchema IndexSchema(string description) => new() {
        Type = JsonSchemaType.Integer,
        Description = $"Zero-based nonnegative JSON integer. {description}",
    };
}
