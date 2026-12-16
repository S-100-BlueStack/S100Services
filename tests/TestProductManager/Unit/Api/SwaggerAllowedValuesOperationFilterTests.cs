using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.OpenApi;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TestProductCatalogueAPI.Unit.Api;

public sealed class SwaggerAllowedValuesOperationFilterTests
{
    /// <summary>Preserves the AOI specification values with the OpenAPI JSON-node model.</summary>
    [Fact]
    public void ElectronicProductAoiLayerUsesCanonicalDropdownValue() {
        var method = typeof(ProductController).GetMethod(nameof(ProductController.Aois))
            ?? throw new InvalidOperationException("AOI action was not found.");
        var operation = new OpenApiOperation {
            Parameters = [new OpenApiParameter { Name = "productSpecification", In = ParameterLocation.Query, Schema = new OpenApiSchema() }]
        };
        var context = new OperationFilterContext(new ApiDescription(), null!, new SchemaRepository(), new OpenApiDocument(), method);

        new SwaggerAllowedValuesOperationFilter().Apply(operation, context);

        var parameter = Assert.Single(operation.Parameters);
        var schema = Assert.IsType<OpenApiSchema>(parameter.Schema);
        Assert.Equal(JsonSchemaType.String, schema.Type);
        Assert.Equal(new[] { "S-101", "S-102" }, schema.Enum!.Select(value => value.GetValue<string>()));
        Assert.Null(schema.Default);
    }
}
