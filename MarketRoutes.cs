using System.Text.Json;
using System.Text.RegularExpressions;

public static class MarketRoutes
{
    public sealed record PublishRequest(string Kind, string Title, string Body, string? Id, string? ParentId);
    public sealed record VoteRequest(int Value);
    public sealed record SectionRequest(bool Enabled);
    internal static bool ModelKind(string? kind) => kind is "wings" or "bodywear" or "pet" or "hat" or "mount";

    internal static bool ValidModel(string kind, string? data)
    {
        if (!ModelKind(kind) || data is null || System.Text.Encoding.UTF8.GetByteCount(data) > 6 * 1024 * 1024) return false;
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.GetProperty("type").GetString() != kind ||
                root.GetProperty("name").GetString() is not string name || string.IsNullOrWhiteSpace(name) || name.Length > 48) return false;
            var parts = root.GetProperty("boxes");
            if (parts.GetArrayLength() is < 1 or > 64) return false;
            foreach (var part in parts.EnumerateArray())
            {
                if (!part.GetProperty("color").TryGetInt32(out var color) || color is < 0 or >= 12) return false;
                if (part.TryGetProperty("shape", out var shape) && shape.GetString() is not
                    ("BOX" or "SPHERE" or "CYLINDER" or "CONE" or "PYRAMID" or "WEDGE")) return false;
                foreach (var field in new[]{"x","y","z","width","height","depth","pitch","yaw","roll"})
                {
                    if (!part.GetProperty(field).TryGetSingle(out var n) || !float.IsFinite(n) || Math.Abs(n) > 360) return false;
                    if ((field is "width" or "height" or "depth") && (n < .25f || n > 64)) return false;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    private static bool Kind(string? kind) => ModelKind(kind) || kind is "configs" or "scripts" or "capes" or "skins" or "graffiti";

    private static bool ValidSkin(string png)
    {
        if (png.Length is < 1 or > 100000) return false;
        byte[] data = new byte[png.Length * 3 / 4];
        return Convert.TryFromBase64String(png, data, out int size) && size >= 33 &&
            data.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) &&
            data.AsSpan(12, 4).SequenceEqual("IHDR"u8) &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16, 4)) == 64 &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20, 4)) == 64;
    }

    internal static bool ValidCape(string? png)
    {
        if (string.IsNullOrEmpty(png)) return true;
        if (png.Length > 262144) return false;
        Span<byte> data = new byte[png.Length * 3 / 4];
        if (!Convert.TryFromBase64String(png, data, out int size) || size < 33) return false;
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.Slice(16,4));
        return
            data[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) &&
            data.Slice(12,4).SequenceEqual("IHDR"u8) &&
            (width is 64 or 512) &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.Slice(20,4)) == width / 2;
    }
    private static bool AdminName(string? username) => username is not null && (username.Equals("tirvox", StringComparison.OrdinalIgnoreCase) || username.Equals("admin", StringComparison.OrdinalIgnoreCase));
    private static async Task<string?> Owner(HttpRequest request, TursoStore store, CancellationToken ct)
    {
        string header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? await store.UsernameForSession(header[7..].Trim(), ct) : null;
    }
    public static void MapMarket(this WebApplication app)
    {
        app.MapGet("/api/market/sections", async (TursoStore store, CancellationToken ct) => Results.Ok(await store.MarketSections(ct)));
        app.MapGet("/api/market/game-access", async (HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var username = await Owner(request, store, ct);
            if (username is null) return Results.Unauthorized();
            return Results.Ok(new { allowed = AdminName(username) || await store.MarketSectionEnabled("game", ct) });
        });
        app.MapPost("/api/market/admin/verify", async (HttpRequest request, IConfiguration config, TursoStore store, CancellationToken ct) =>
        {
            if (!AdminName(await Owner(request, store, ct))) return Results.StatusCode(403);
            var key = config["MARKET_ADMIN_KEY"];
            return !string.IsNullOrWhiteSpace(key) && request.Headers["X-Market-Admin-Key"].ToString() == key
                ? Results.Ok(new { ok = true }) : Results.Unauthorized();
        });
        app.MapPut("/api/market/sections/{kind}", async (string kind, SectionRequest body, HttpRequest request, IConfiguration config, TursoStore store, CancellationToken ct) =>
        {
            if (kind is not ("configs" or "scripts" or "cosmetics" or "game")) return Results.BadRequest();
            if (!AdminName(await Owner(request, store, ct))) return Results.StatusCode(403);
            var key = config["MARKET_ADMIN_KEY"];
            if (string.IsNullOrWhiteSpace(key) || request.Headers["X-Market-Admin-Key"].ToString() != key) return Results.Unauthorized();
            await store.SetMarketSection(kind, body.Enabled, ct);
            return Results.Ok(await store.MarketSections(ct));
        });
        app.MapGet("/api/market/item/{id}/votes", async (string id, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest();
            return await store.MarketVotes(id, await Owner(request, store, ct), ct) is { } votes ? Results.Ok(votes) : Results.NotFound();
        });
        app.MapPut("/api/market/item/{id}/vote", async (string id, VoteRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(id, "N", out _) || body.Value is < -1 or > 1) return Results.BadRequest();
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (await store.MarketVotes(id, owner, ct) is null) return Results.NotFound();
            await store.SetMarketVote(id, owner, body.Value, ct);
            return Results.Ok(await store.MarketVotes(id, owner, ct));
        });
        app.MapGet("/api/market/{kind}", async (string kind, HttpRequest request, TursoStore store, CancellationToken ct) =>
            !Kind(kind) ? Results.BadRequest() : !await store.MarketSectionEnabled(kind, ct) ? Results.StatusCode(403) : Results.Ok(await store.MarketList(kind, await Owner(request, store, ct), ct)));
        app.MapGet("/api/market/item/{id}", async (string id, TursoStore store, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest();
            var kind = await store.MarketItemKind(id, ct);
            if (kind is null) return Results.NotFound();
            return await store.MarketSectionEnabled(kind, ct) ? Results.Ok(await store.MarketGet(id, ct)) : Results.StatusCode(403);
        });
        app.MapPost("/api/market", async (PublishRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Kind(body.Kind) || body.Title is null || !Regex.IsMatch(body.Title, "^[\\p{L}\\p{N}_ .-]{1,64}$") || string.IsNullOrEmpty(body.Body) || (!ModelKind(body.Kind) && body.Body.Length > 262144) || (body.Id != null && !Guid.TryParseExact(body.Id, "N", out _)) || (body.ParentId != null && !Guid.TryParseExact(body.ParentId, "N", out _))) return Results.BadRequest();
            if (!await store.MarketSectionEnabled(body.Kind, ct)) return Results.StatusCode(403);
            if (body.ParentId != null && body.Kind is not ("configs" or "scripts")) return Results.BadRequest();
            if (ModelKind(body.Kind) && !ValidModel(body.Kind, body.Body)) return Results.BadRequest();
            if (body.Kind == "capes" && !ValidCape(body.Body)) return Results.BadRequest();
            if (body.Kind == "skins" && !ValidSkin(body.Body)) return Results.BadRequest();
            if (body.Kind == "graffiti" && !GraffitiRoutes.ValidImage(body.Body)) return Results.BadRequest();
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
