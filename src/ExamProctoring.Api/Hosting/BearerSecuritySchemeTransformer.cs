using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ExamProctoring.Api.Hosting;

// Declares the JWT bearer scheme in the OpenAPI document, so Swagger UI shows an "Authorize" button: paste the
// accessToken from POST /api/auth/login and the other requests are sent with "Authorization: Bearer <token>".
// Endpoints marked anonymous ignore the header.
public sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    public const string SchemeName = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "The accessToken returned by POST /api/auth/login (without the word Bearer).",
        };

        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SchemeName, document)] = [],
        });
        return Task.CompletedTask;
    }
}
