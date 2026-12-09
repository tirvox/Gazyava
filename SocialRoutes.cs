using System.Text.RegularExpressions;

public static class SocialRoutes
{
    private static bool Name(string? value) => value != null && Regex.IsMatch(value, "^[A-Za-z0-9_]{3,16}$");
    private static async Task<string?> Owner(HttpRequest request, TursoStore store, CancellationToken ct)
    {
        string header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? await store.UsernameForSession(header[7..].Trim(), ct) : null;
    }
    public static void MapSocial(this WebApplication app)
    {
        app.MapPost("/api/playtime", async (PlaytimeRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Guid.TryParseExact(body.RunId, "N", out _) || body.Seconds < 0 || body.Seconds > 604800) return Results.BadRequest();
            await store.ReportPlaytime(owner, body.RunId, body.Seconds, ct);
            var stats = await store.AccountStats(owner, ct);
            return Results.Ok(new { ok = true, username = owner, id = stats.Id, playMinutes = stats.Seconds / 60, playSeconds = stats.Seconds });
        });
        app.MapGet("/api/friends", async (HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            return owner is null ? Results.Unauthorized() : Results.Ok(await store.Friends(owner, ct));
        });
        app.MapPost("/api/friends", async (FriendRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Name(body.Nick)) return Results.BadRequest(new { message = "Некорректный ник аккаунта." });
            try { await store.FriendAction(owner, body.Nick, body.Action, ct); return Results.Ok(await store.Friends(owner, ct)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { message = ex.Message }); }
        });
        app.MapPost("/api/players/publish", async (PlayerAppearance body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Name(body.GameName) || body.Cosmetics == null || body.Cosmetics.Length > 6 || body.Cosmetics.Any(id => !Regex.IsMatch(id, "^[a-zA-Z0-9_-]{1,80}$"))) return Results.BadRequest();
            if (!MarketRoutes.ValidCape(body.Cape)) return Results.BadRequest();
            await store.PublishPlayer(owner, body.GameName, System.Text.Json.JsonSerializer.Serialize(new { ids = body.Cosmetics, cape = body.Cape }), ct);
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/players/query", async (PlayerQuery body, TursoStore store, CancellationToken ct) =>
        {
            if (body.Names == null || body.Names.Length > 80 || body.Names.Any(n => !Name(n))) return Results.BadRequest();
            return Results.Ok(await store.Players(body.Names, ct));
        });
        app.MapGet("/api/skin", async (HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            return Results.Ok(new { ok = true, png = await store.Skin(owner, ct) ?? "" });
        });
        app.MapGet("/api/skin/{username}", async (string username, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!Name(username)) return Results.BadRequest();
            if (!owner.Equals(username, StringComparison.OrdinalIgnoreCase) && !await store.IsFriend(owner, username, ct)) return Results.StatusCode(403);
            return Results.Ok(new { ok = true, username, skin = await store.Skin(username, ct) ?? "" });
        });
        app.MapPost("/api/skin", async (SkinRequest body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var owner = await Owner(request, store, ct);
            if (owner is null) return Results.Unauthorized();
            if (!string.IsNullOrEmpty(body.Png))
            {
                if (body.Png.Length > 100000) return Results.BadRequest();
                byte[] bytes;
                try { bytes = Convert.FromBase64String(body.Png); } catch { return Results.BadRequest(); }
                if (bytes.Length < 24 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4)) != 64 || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4)) != 64) return Results.BadRequest();
            }
            await store.SetSkin(owner, body.Png, ct);
            return Results.Ok(new { ok = true });
        });
    }
    public sealed record FriendRequest(string Nick, string Action);
    public sealed record PlayerAppearance(string GameName, string[] Cosmetics, string? Cape = null);
    public sealed record PlayerQuery(string[] Names);
    public sealed record SkinRequest(string? Png);
    public sealed record PlaytimeRequest(string RunId, long Seconds);
}
