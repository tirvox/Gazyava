using System.Buffers.Binary;
using System.Text.RegularExpressions;

public static class GraffitiRoutes
{
    public sealed record Placement(string Room, Guid Actor, int X, int Y, int Z, string Face, string? Preset, string? Png);
    public sealed record Query(string Room, Guid[] Actors, long After);
    public sealed record Stamp(long Id, Placement Art, long RemainingMs);
    public sealed record Page(long Cursor, Stamp[] Items);

    internal static bool ValidImage(string? png)
    {
        if (png is not { Length: >= 60 and <= 210000 }) return false;
        Span<byte> data = new byte[png.Length * 3 / 4];
        return Convert.TryFromBase64String(png, data, out int size) && size >= 45 &&
            data[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) &&
            BinaryPrimitives.ReadInt32BigEndian(data[8..]) == 13 && data.Slice(12,4).SequenceEqual("IHDR"u8) &&
            BinaryPrimitives.ReadInt32BigEndian(data[16..]) == 192 && BinaryPrimitives.ReadInt32BigEndian(data[20..]) == 192 &&
            data[24] == 8 && data[25] == 6 && data.Slice(size-8,4).SequenceEqual("IEND"u8);
    }

    private static bool Room(string? id) => id is {Length:64} && Regex.IsMatch(id,@"\A[a-f0-9]+\z");
    private static async Task<string?> Owner(HttpRequest request, TursoStore store, CancellationToken ct)
    {
        string header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)
            ? await store.UsernameForSession(header[7..].Trim(),ct) : null;
    }
    internal static bool Valid(Placement p) => Room(p.Room) && p.Actor != Guid.Empty &&
        p.X is >= -30000000 and <= 30000000 && p.Z is >= -30000000 and <= 30000000 && p.Y is >= -2048 and <= 2048 &&
        p.Face is "NORTH" or "EAST" or "WEST" or "SOUTH" or "UP" or "DOWN" &&
        (p.Preset == null ? ValidImage(p.Png) : p.Png == null && p.Preset is
            "skull" or "moyai" or "sadcat" or "clown" or "cry" or "fire" or "sus" or "sixseven" or "cool" or "hundred" or "stonks" or "king");

    // The feed is transient. Time and cooldown are authoritative and independent of client clocks.
    internal sealed class Feed(Func<long> clock)
    {
        private readonly object gate = new();
        private readonly Dictionary<string,long> cooldowns = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(long Id, Placement Art, long Until)> active = new();
        private long sequence = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Prune()
        {
            lock (gate)
            {
                long now = clock();
                foreach (var kv in cooldowns) if (kv.Value <= now) cooldowns.Remove(kv.Key);
                active.RemoveAll(x => x.Until <= now);
            }
        }

        public (long Id,long RetryMs) Place(string owner, Placement art)
        {
            lock (gate)
            {
                long now = clock();
                if (cooldowns.TryGetValue(owner,out var end) && end > now) return (0,end-now);
                active.RemoveAll(x => x.Until <= now);
                if (active.Count >= 256) return (0,1000);
                cooldowns[owner] = now + 15000;
                active.Add((++sequence,art,now+10000));
                changed.TrySetResult();
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return (sequence,0);
            }
        }

        public async Task<Page> Read(Query query, CancellationToken ct)
        {
            var actors = query.Actors.ToHashSet();
            var deadline = clock()+10000;
            while (true)
            {
                Task signal;
                long wait;
                lock (gate)
                {
                    var now = clock();
                    active.RemoveAll(x => x.Until <= now);
                    var items = active.Where(x => x.Id > query.After && x.Art.Room == query.Room && actors.Contains(x.Art.Actor))
                        .Take(8).Select(x => new Stamp(x.Id,x.Art,x.Until-now)).ToArray();
                    wait = deadline-now;
                    if (items.Length != 0 || wait <= 0 || query.After > sequence)
                        return new(items.Length == 8 ? items[^1].Id : sequence,items);
                    signal = changed.Task;
                }
                try { await signal.WaitAsync(TimeSpan.FromMilliseconds(wait),ct); }
                catch (TimeoutException) { /* Take a final snapshot under the lock. */ }
            }
        }
    }

    public static void MapGraffiti(this WebApplication app)
    {
        var feed = new Feed(() => Environment.TickCount64);
        var cleanup = new Timer(_ => feed.Prune(),null,1000,1000);
        app.Lifetime.ApplicationStopping.Register(cleanup.Dispose);
        app.MapPost("/api/graffiti/place", async (Placement body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            if (!Valid(body)) return Results.BadRequest();
            if (await Owner(request,store,ct) is not string owner) return Results.Unauthorized();
            var (id,retryMs) = feed.Place(owner,body);
            return id == 0 ? Results.Json(new { retryMs },statusCode:429) : Results.Ok(new { id });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(260000));
        app.MapPost("/api/graffiti/query", async (Query body, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            if (!Room(body.Room) || body.Actors is not { Length: >= 1 and <= 128 } || body.After < 0) return Results.BadRequest();
            if (await Owner(request,store,ct) is null) return Results.Unauthorized();
            return Results.Ok(await feed.Read(body,ct));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16384));
    }
}
