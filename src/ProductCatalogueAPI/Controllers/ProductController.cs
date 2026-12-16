using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProductCatalogue.Contracts;
using ProductCatalogueAPI.Catalogue;
using ProductCatalogueAPI.Contracts;
using ProductCatalogueAPI.OpenApi;
using ProductCatalogueAPI.Services.PackageManagement;

namespace ProductCatalogueAPI.Controllers;

/// <summary>Individual nautical products and authoritative AOIs. Commands belong to packages.</summary>
[ApiController, Authorize("productmanager:access"), Route("products")]
public sealed class ProductController(PackageService packages, IS128Catalogue catalogue) : ControllerBase
{
    /// <summary>Find a permanent product by its canonical dataset name.</summary>
    [HttpGet("{datasetName}")]
    public async Task<ActionResult<Product>> Get(string datasetName, CancellationToken token) =>
        await packages.GetProductAsync(datasetName, token) is { } product ? Ok(product) : NotFound();

    /// <summary>Includes every candidate, delivery and operational event for the product.</summary>
    [HttpGet("{datasetName}/history")]
    public async Task<ActionResult<ProductHistory>> History(string datasetName, CancellationToken token) =>
        await packages.GetHistoryAsync(datasetName, token) is { } history ? Ok(history) : NotFound();

    /// <summary>Read the cached S-128 rectangles by specification.</summary>
    [HttpGet("aois")]
    public async Task<ActionResult<Dictionary<string, string>>> Aois([FromQuery, SwaggerAllowedValues("S-101", "S-102")] string productSpecification, CancellationToken token) =>
        productSpecification is "S-101" or "S-102" ? Ok(await catalogue.GetDatasetAOIs(productSpecification, token)) : BadRequest();

    /// <summary>S-57 uses the mapped S-101 footprint.</summary>
    [HttpGet("{datasetName}/aoi")]
    public async Task<IActionResult> Boundary(string datasetName, CancellationToken token) {
        var member = catalogue.Members.SingleOrDefault(x => x.DatasetName.Equals(datasetName, StringComparison.OrdinalIgnoreCase));
        if (member == null) return NotFound();
        var json = await catalogue.GetDatasetBoundary(member.PackageName, member.Specification == "S-102" ? "S-102" : "S-101", token);
        return json == null ? NotFound() : Content(json, "application/json");
    }
}