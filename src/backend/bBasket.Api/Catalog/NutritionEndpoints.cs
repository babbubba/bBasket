using bBasket.Api.Security;
using bBasket.Infrastructure.NutritionExtraction;
using bBasket.Infrastructure.Storage;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.OpenApi;

namespace bBasket.Api.Catalog;

internal static class NutritionEndpoints
{
    public static void AddNutrition(this IServiceCollection services)
    {
        services.AddScoped<NutritionCaptureService>();
        services.AddScoped<NutritionPhotoService>();
        services.AddScoped<NutritionReads>();
    }

    public static void MapNutrition(this RouteGroupBuilder api)
    {
        // Approved global nutrition: the same for everyone who can read the catalog; no private source is ever included.
        api.MapGroup("/catalog").WithTags("Nutrition").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync)
            .RequireAuthorization(BasketPolicies.CatalogRead)
            .MapGet("/products/{id:guid}/nutrition", async (Guid id, bool? includeHistory, NutritionReads service, CancellationToken ct)
                => await service.ForProductAsync(id, includeHistory == true, ct) is { } profiles ? Results.Ok(profiles) : Results.NotFound())
            .WithName("GetProductNutrition")
            .WithSummary("Approved (Verified) nutrition profiles of a product: current versions by default, every version with includeHistory.")
            .Produces<NutritionProfileView[]>().ProducesProblem(403).ProducesProblem(404);

        // Private captures of the caller's workspace.
        var captures = api.MapGroup("/nutrition/captures").WithTags("Nutrition").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync)
            .RequireAuthorization(BasketPolicies.Workspace);
        captures.MapPost("", async Task<Created<NutritionCaptureView>> (NutritionCaptureInput input, NutritionCaptureService service, CancellationToken ct) =>
            {
                var view = await service.CreateAsync(input, ct);
                return TypedResults.Created($"/api/v1/nutrition/captures/{view.Id}", view);
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateNutritionCapture")
            .WithSummary("Start a manual nutrition capture (private draft, no job) for a verified product or a private product proposal.")
            .ProducesProblem(403).ProducesProblem(422);
        captures.MapPost("/photo", CreatePhotoAsync)
            .WithName("CreateNutritionPhotoCapture")
            .WithSummary("Upload one to three private label photos (24 MiB combined) and queue extraction for owner review.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = CatalogIdempotencyFilter.Header, In = ParameterLocation.Header,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 8, MaxLength = 128 }
                });
                var form = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Required = new HashSet<string> { "file" },
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["file"] = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Array, MinItems = 1, MaxItems = NutritionExtractionDefaults.MaxImages,
                            Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" }
                        },
                        ["productId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                        ["proposalId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                        ["formatId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
                    }
                };
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType> { ["multipart/form-data"] = new() { Schema = form } }
                };
                return Task.CompletedTask;
            })
            .ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(413).ProducesProblem(415)
            .ProducesProblem(422).ProducesProblem(503);
        captures.MapGet("", (Guid? productId, int? limit, NutritionCaptureService service, CancellationToken ct)
                => service.ListAsync(productId, limit, ct))
            .WithName("ListNutritionCaptures").WithSummary("The workspace's own nutrition captures.").ProducesProblem(422);
        captures.MapGet("/{id:guid}", async (Guid id, NutritionCaptureService service, CancellationToken ct)
                => await service.GetAsync(id, ct) is { } capture ? Results.Ok(capture) : Results.NotFound())
            .WithName("GetNutritionCapture").Produces<NutritionCaptureView>().ProducesProblem(404);
        captures.MapGet("/{id:guid}/images/{imageId:guid}", async (Guid id, Guid imageId, HttpContext http, NutritionPhotoService service,
                CancellationToken ct) =>
            {
                Stream? image;
                try { image = await service.OpenImageAsync(id, imageId, ct); }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return Results.NotFound(); }
                if (image is null) return Results.NotFound();
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(image, "image/jpeg");
            })
            .WithName("GetNutritionCaptureImage")
            .WithSummary("Read the private EXIF-free label image used for extraction.")
            .Produces(200, contentType: "image/jpeg").ProducesProblem(403).ProducesProblem(404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (operation.Responses!["200"] is OpenApiResponse response)
                    response.Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["image/jpeg"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }
                    };
                return Task.CompletedTask;
            });
        captures.MapPut("/{id:guid}", (Guid id, NutritionCaptureUpdateInput input, NutritionCaptureService service, CancellationToken ct)
                => service.UpdateAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("UpdateNutritionCapture")
            .WithSummary("Replace the draft table and format of a capture that is not under review; validated, warnings returned.")
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        captures.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, NutritionCaptureService service, CancellationToken ct) =>
            {
                await service.DiscardAsync(id, ct);
                return TypedResults.NoContent();
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("DiscardNutritionCapture").WithSummary("Discard a draft capture (not one under review or approved).")
            .ProducesProblem(404).ProducesProblem(409);
        captures.MapPost("/{id:guid}/submit", (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NutritionCaptureSubmitInput? input,
                NutritionCaptureService service, CancellationToken ct) => service.SubmitAsync(id, input?.ExpectedVersion, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("SubmitNutritionCapture")
            .WithSummary("Submit the finished table as a Nutrition proposal for curator review; needs a current Nutrition authorization.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
    }

    private static async Task<Created<NutritionCaptureView>> CreatePhotoAsync(HttpContext http, NutritionPhotoService service, CancellationToken ct)
    {
        var request = http.Request;
        if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw new CatalogApiException(415, "multipart_required");
        var keys = request.Headers[CatalogIdempotencyFilter.Header];
        if (keys.Count > 0 && (keys.Count != 1 || !CatalogIdempotencyFilter.IsValidKey(keys[0])))
            throw new CatalogApiException(422, "invalid_idempotency_key");

        IFormCollection form;
        try { form = await request.ReadFormAsync(ct); }
        catch (InvalidDataException) { throw new CatalogApiException(400, "invalid_multipart"); }
        if (form.Files.Any(file => file.Name != "file")) throw new CatalogApiException(400, "invalid_multipart");

        var input = new NutritionPhotoForm(form.Files.ToArray(), ReadId(form, "productId"), ReadId(form, "proposalId"), ReadId(form, "formatId"));
        (NutritionCaptureView view, bool replay) creation;
        try { creation = await service.CreateAsync(input, keys.Count == 0 ? null : keys[0], ct); }
        catch (ReceiptStorageException exception) { throw new CatalogApiException(exception.StatusCode, exception.Code); }
        catch (ObjectSizeLimitException) { throw new CatalogApiException(413, "image_byte_limit"); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { throw new CatalogApiException(503, "storage_unavailable"); }
        if (creation.replay) http.Response.Headers["Idempotent-Replayed"] = "true";
        return TypedResults.Created($"/api/v1/nutrition/captures/{creation.view.Id}", creation.view);
    }

    private static Guid? ReadId(IFormCollection form, string name)
    {
        if (!form.TryGetValue(name, out var values)) return null;
        if (values.Count == 1 && Guid.TryParse(values[0], out var id) && id != Guid.Empty) return id;
        throw new CatalogApiException(422, "invalid_nutrition_target");
    }
}
