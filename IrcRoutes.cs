public static class IrcRoutes
{
    public sealed record Input(string? Text);
    private sealed record Message(long Id, string Name, string Text);

    public static void MapIrc(this WebApplication app)
    {
        var gate = new object();
        var log = new Queue<Message>();
        var users = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        var sent = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        long last = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Wake()
        {
            changed.TrySetResult();
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        void Touch(string name)
        {
            var now = Environment.TickCount64;
            bool notify = !users.ContainsKey(name);
            foreach (var old in users.Where(x => now-x.Value > 55000).Select(x => x.Key).ToArray())
            {
                users.Remove(old);
                sent.Remove(old);
                notify = true;
            }
            users[name] = now;
            if (notify) Wake();
        }

        app.MapPost("/api/irc/send", async (Input input, HttpRequest request, TursoStore store, CancellationToken ct) =>
        {
            var name = await SocialRoutes.Owner(request,store,ct);
            if (name == null) return Results.Unauthorized();
            string text = input.Text?.Trim() ?? "";
            if (text.Length is < 1 or > 256 || text.Any(c => char.IsControl(c) || c is '§' or '\u2028' or '\u2029'
                || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return Results.BadRequest();
            lock (gate)
            {
                Touch(name);
                long now = Environment.TickCount64;
                if (sent.TryGetValue(name,out long prev) && now-prev < 800) return Results.StatusCode(429);
                sent[name] = now;
                last = Math.Max(last+1,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                log.Enqueue(new Message(last,name,text));
                if (log.Count > 100) log.Dequeue();
                Wake();
                return Results.Ok(new { last });
            }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        app.MapGet("/api/irc/poll", async (long since,HttpRequest request,TursoStore store,HttpResponse response,CancellationToken ct) =>
        {
            var name = await SocialRoutes.Owner(request,store,ct);
            if (name == null) return Results.Unauthorized();
            response.Headers.CacheControl = "no-store";
            Task wait;
            lock (gate)
            {
                Touch(name);
                wait = since == last ? changed.Task : Task.CompletedTask;
            }
            try { await wait.WaitAsync(TimeSpan.FromSeconds(20),ct); }
            catch (TimeoutException) { }
            lock (gate)
            {
                Touch(name);
                var messages = since < 0 ? Array.Empty<Message>() : log.Where(m => m.Id > since).ToArray();
                return Results.Ok(new { last, messages, online = users.Keys.Order().ToArray(), self = name });
            }
        });
    }
}
