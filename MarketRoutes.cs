using System.Text.Json;
using System.Text.RegularExpressions;

public static class MarketRoutes
{
    public sealed record PublishRequest(string Kind, string Title, string Body, string? Id, string? ParentId);
    private static bool Kind(string? kind) => kind is "configs" or "scripts";
    private static async Task<string?> Owner(HttpRequest request, TursoStore store, CancellationToken ct)
    {
        string header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? await store.UsernameForSession(header[7..].Trim(), ct) : null;
    }
    public static void MapMarket(this WebApplication app)
    {
        app.MapGet("/api/market/{kind}", async (string kind, HttpRequest request, TursoStore store, CancellationToken ct) =>
            !Kind(kind) ? Results.BadRequest() : Results.Ok(await store.MarketList(kind, await Owner(request, store, ct), ct)));
        app.MapGet("/api/market/item/{id}", async (string id, TursoStore store, CancellationToken ct) =>
            !Guid.TryParseExact(id, "N", out _) ? Results.BadRequest() : await store.MarketGet(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        app.MapPost("/api/market", async (PublishRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Kind(body.Kind) || body.Title is null || !Regex.IsMatch(body.Title, "^[\\p{L}\\p{N}_ .-]{1,64}$") || body.Body is null || body.Body.Length is < 1 or > 262144 || (body.Id != null && !Guid.TryParseExact(body.Id, "N", out _)) || (body.ParentId != null && !Guid.TryParseExact(body.ParentId, "N", out _))) return Results.BadRequest();
            if (body.Kind == "configs") { try { using var _ = JsonDocument.Parse(body.Body); } catch (JsonException) { return Results.BadRequest(new { message = "Неверный JSON конфига." }); } }
            try { return Results.Ok(await store.MarketPublish(owner, body.Kind, body.Title, body.Body, body.Id, body.ParentId, ct)); }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException ex) { return Results.BadRequest(new { message = ex.Message }); }
        });
        app.MapDelete("/api/market/{id}", async (string id, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest();
            await store.MarketRemove(owner, id, ct);
            return Results.Ok(new { ok = true });
        });
    }
}
