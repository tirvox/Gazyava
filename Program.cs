using System.Security.Cryptography;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(builder.Configuration["CLIENT_ORIGIN"] ?? "*")
        .AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
app.UseCors();

app.MapGet("/health", () => Results.Ok(new { ok = true, service = "GazyavaDLC API" }));

app.MapPost("/api/avatar", async (HttpRequest request, IConfiguration config, CancellationToken ct) =>
{
    const long maxBytes = 25L * 1024 * 1024;
    if (request.ContentLength is > maxBytes) return Results.Problem("Image exceeds 25 MB.", statusCode: 413);
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Expected multipart/form-data." });
    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("image");
    if (file is null || file.Length == 0) return Results.BadRequest(new { error = "Image file is required." });
    if (file.Length > maxBytes) return Results.Problem("Image exceeds 25 MB.", statusCode: 413);
    var bucket = config["B2_BUCKET_NAME"];
    var keyId = config["B2_KEY_ID"];
    var appKey = config["B2_APPLICATION_KEY"];
    if (string.IsNullOrWhiteSpace(bucket) || string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(appKey))
        return Results.Problem("B2 server variables are not configured.", statusCode: 503);
    return Results.Problem("B2 upload endpoint is not configured yet.", statusCode: 503);
}).DisableAntiforgery();

app.MapPost("/api/auth/register", () => Results.Problem("Auth storage is not configured yet.", statusCode: 503));
app.MapPost("/api/auth/login", () => Results.Problem("Auth storage is not configured yet.", statusCode: 503));
app.MapGet("/api/profile/{username}", (string username) => Results.Problem("Profile storage is not configured yet.", statusCode: 503));

app.Run();
