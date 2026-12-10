using System.Buffers;
using System.Text;
using System.Text.Json;
using DataCatalague.Api.Domain;
using DataCatalague.Api.Models.V1;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace DataCatalague.Api.Configuration;

internal sealed class PackageGeometryEditInputFormatter : InputFormatter
{
    internal const int MaximumBytes = 8_000_000;
    internal static readonly object ErrorKey = new();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public PackageGeometryEditInputFormatter() => this.SupportedMediaTypes.Add("application/json");

    protected override bool CanReadType(Type type) => type == typeof(PackageGeometryEditRequest);

    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context) {
        try {
            var request = context.HttpContext.Request;
            var charset = request.GetTypedHeaders().ContentType?.Charset.Value;
            if (!string.IsNullOrEmpty(charset) && !string.Equals(charset, "utf-8", StringComparison.OrdinalIgnoreCase)) {
                throw new PackageGeometryEditException("invalidGeometryRequest", 415);
            }
            return await InputFormatterResult.SuccessAsync(await ReadAsync(request.Body, request.ContentLength, request.HttpContext.RequestAborted));
        }
        catch (PackageGeometryEditException exception) {
            context.HttpContext.Items[ErrorKey] = exception;
            context.ModelState.TryAddModelError(context.ModelName, "Could not read the geometry edit request.");
            return await InputFormatterResult.FailureAsync();
        }
    }

    internal static async Task<PackageGeometryEditRequest> ReadAsync(Stream stream, long? contentLength, CancellationToken token) {
        if (contentLength > MaximumBytes) { throw TooLarge(); }
        var body = ArrayPool<byte>.Shared.Rent(MaximumBytes + 1);
        try {
            var size = await stream.ReadAtLeastAsync(body.AsMemory(0, MaximumBytes + 1), MaximumBytes + 1,
                throwOnEndOfStream: false, cancellationToken: token);
            if (size > MaximumBytes) { throw TooLarge(); }
            StrictUtf8.GetCharCount(body.AsSpan(0, size));
            using var json = JsonDocument.Parse(body.AsMemory(0, size), new JsonDocumentOptions { MaxDepth = 12 });
            return Parse(json.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException) {
            throw PackageGeometryEdit.InvalidRequest();
        }
        finally { ArrayPool<byte>.Shared.Return(body, clearArray: true); }
    }

    private static PackageGeometryEditException TooLarge() => new("invalidGeometryRequest", 413);

    internal static PackageGeometryEditRequest Parse(JsonElement root) {
        var properties = PackageGeometryEdit.Object(root);
        if (!properties.Remove("expectedRevision", out var revision) || revision.ValueKind != JsonValueKind.String ||
            revision.GetString() is not { Length: 64 } token ||
            token.Any(character => character is not (>= '0' and <= '9' or >= 'A' and <= 'F'))) {
            throw PackageGeometryEdit.InvalidRequest();
        }
        var count = new GeometryEditCount();
        var aoi = properties.Remove("aoi", out var aoiShape) ? ReadOperation(aoiShape, 0) : null;
        PackageDetailedGeometryOperations? detailed = null;
        if (properties.Remove("detailedGeometry", out var detailedShape)) {
            var groups = PackageGeometryEdit.Object(detailedShape);
            var points = ReadGroup("points", 1);
            var curves = ReadGroup("curves", 2);
            var surfaces = ReadGroup("surfaces", 3);
            if (groups.Count != 0 || (points, curves, surfaces) == (null, null, null)) { throw PackageGeometryEdit.InvalidRequest(); }
            detailed = new(points, curves, surfaces);

            PackageGeometryOperation? ReadGroup(string name, int field) =>
                groups.Remove(name, out var value) ? ReadOperation(value, field) : null;
        }
        if (properties.Count != 0 || (aoi is null && detailed is null)) { throw PackageGeometryEdit.InvalidRequest(); }
        return new(token, aoi, detailed);

        PackageGeometryOperation ReadOperation(JsonElement value, int field) {
            var operation = PackageGeometryEdit.Object(value);
            if (!operation.Remove("mode", out var modeElement) || modeElement.ValueKind != JsonValueKind.String ||
                modeElement.GetString() is not { } mode || !PackageGeometryChange.Allows(field, mode)) {
                throw PackageGeometryEdit.InvalidRequest();
            }
            if (mode != "replace" && operation.Count == 0) {
                if (mode == "calculate") { Add(new(5, 1)); }
                return new(mode);
            }
            if (mode != "replace" || operation.Count != 1) { throw PackageGeometryEdit.InvalidRequest(); }
            if (field == 1 && operation.TryGetValue("geometries", out var shapes) &&
                shapes.ValueKind == JsonValueKind.Array && shapes.GetArrayLength() > 0) {
                var features = new List<JsonElement>();
                foreach (var shape in shapes.EnumerateArray()) {
                    Add(PackageGeometryEdit.ValidateShape(shape, field));
                    features.Add(shape.Clone());
                }
                return new(mode, Geometries: features.AsReadOnly());
            }
            if (field != 1 && operation.TryGetValue("geometry", out var geometry)) {
                Add(PackageGeometryEdit.ValidateShape(geometry, field));
                return new(mode, Geometry: geometry.Clone());
            }
            throw PackageGeometryEdit.InvalidRequest();
        }

        void Add(GeometryEditCount added) {
            count += added;
            if (count.OverLimit) { throw PackageGeometryEdit.LimitExceeded(); }
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PackageGeometryPatchAttribute : Attribute, IAsyncResourceFilter, IOrderedFilter
{
    public int Order => int.MinValue;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next) {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        if (context.HttpContext.Request.Query.Count != 0) {
            context.Result = Problem(PackageGeometryEdit.InvalidRequest());
            return;
        }
        await next();
    }

    internal static ObjectResult Problem(PackageGeometryEditException error) {
        var details = new ProblemDetails { Status = error.Status, Title = "Could not complete the package geometry operation." };
        details.Extensions["reason"] = error.Reason;
        if (error.Field is { } field) { details.Extensions["field"] = field; }
        return new ObjectResult(details) { StatusCode = error.Status };
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PackageGeometryPatchResultAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context) {
        if (context.HttpContext.Items.TryGetValue(PackageGeometryEditInputFormatter.ErrorKey, out var value) &&
            value is PackageGeometryEditException error) {
            context.Result = PackageGeometryPatchAttribute.Problem(error);
        }
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
