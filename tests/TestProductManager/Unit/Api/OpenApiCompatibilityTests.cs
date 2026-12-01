using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.OpenApi;
using ProductCatalogueAPI.Filters;
using ProductCatalogueAPI.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TestProductCatalogueAPI.Unit.Api;

/// <summary>Checks the generated Swagger contract against the OpenAPI model used by Swashbuckle 10.</summary>
public sealed class OpenApiCompatibilityTests
{
    /// <summary>Dropdown values work with missing schemas and preserve constraints on existing schemas.</summary>
    /// <param name="hasSchema">Whether Swagger has already generated an inline schema.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllowedValuesSerializeWithoutMutatingTheOriginalSchema(bool hasSchema) {
        var original = hasSchema ? new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1 } : null;
        var parameter = new OpenApiParameter { Name = "LAYER", In = ParameterLocation.Query, Schema = original };
        var operation = new OpenApiOperation { Parameters = [parameter] };

        new SwaggerAllowedValuesOperationFilter().Apply(operation, CreateContext(nameof(FilterActions.Layer)));

        var schema = Assert.IsType<OpenApiSchema>(parameter.Schema);
        Assert.NotSame(original, schema);
        if (original != null) {
            Assert.Equal(original.MinLength, schema.MinLength);
            Assert.True(original.Enum is null || original.Enum.Count == 0);
            Assert.Null(original.Default);
        }
        var json = SerializeParameter(parameter);
        Assert.Equal("string", json["schema"]!["type"]!.GetValue<string>());
        Assert.Equal(new[] { "ENC" }, json["schema"]!["enum"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Equal("ENC", json["schema"]!["default"]!.GetValue<string>());
    }

    /// <summary>Creates action metadata without initializing application services or ArcGIS.</summary>
    /// <param name="methodName">The local action whose attributes the filter should inspect.</param>
    /// <returns>A context for the selected action.</returns>
    private static OperationFilterContext CreateContext(string methodName) => new(new ApiDescription(), null!, new SchemaRepository(), new OpenApiDocument(), typeof(FilterActions).GetMethod(methodName)!);

    /// <summary>Serializes through the actual OpenAPI writer so tests verify the public JSON contract.</summary>
    /// <param name="parameter">The parameter produced by an operation filter.</param>
    /// <returns>The parameter's serialized JSON object.</returns>
    private static JsonObject SerializeParameter(OpenApiParameter parameter) {
        using var output = new StringWriter();
        parameter.SerializeAsV3(new OpenApiJsonWriter(output));
        return JsonNode.Parse(output.ToString())!.AsObject();
    }

    /// <summary>Provides action metadata without exposing fixture methods as discoverable tests.</summary>
    private sealed class FilterActions
    {
        /// <summary>Supplies dropdown metadata without executing an API action.</summary>
        /// <param name="layer">The canonical layer default advertised to Swagger clients.</param>
        public void Layer([SwaggerAllowedValues("ENC")] string layer = "ENC") { }
    }
}
