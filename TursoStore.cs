using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

public sealed partial class TursoStore
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    public TursoStore(IConfiguration config, IHttpClientFactory factory)
    {
        var address = config["TURSO_DATABASE_URL"] ?? throw new InvalidOperationException("TURSO_DATABASE_URL missing");
        var token = config["TURSO_AUTH_TOKEN"] ?? throw new InvalidOperationException("TURSO_AUTH_TOKEN missing");
        _url = address.Replace("libsql://", "https://", StringComparison.OrdinalIgnoreCase).TrimEnd('/') + "/v2/pipeline";
        _http = factory.CreateClient();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<JsonNode> Sql(string query, CancellationToken ct, params string[] values)
    {
        var args = new JsonArray();
        foreach (var value in values) args.Add(new JsonObject { ["type"] = "text", ["value"] = value });
        var payload = new JsonObject { ["requests"] = new JsonArray(new JsonObject
        {
            ["type"] = "execute", ["stmt"] = new JsonObject { ["sql"] = query, ["args"] = args }
        }) };
        using var response = await _http.PostAsync(_url, new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        var result = body["results"]?[0];
        var error = result?["error"] ?? result?["response"]?["error"] ?? result?["response"]?["result"]?["error"];
        if (result?["type"]?.ToString() == "error" || error is not null)
            throw new InvalidOperationException("Turso SQL error: " + (error?["message"]?.ToString() ?? error?.ToString() ?? result?["type"]?.ToString()));
        return body;
    }

    private static string? Cell(JsonNode body, int row, int column)
    {
        var rows = body["results"]?[0]?["response"]?["result"]?["rows"]?.AsArray();
        if (rows is null || row < 0 || row >= rows.Count) return null;
        var cells = rows[row]?.AsArray();
        if (cells is null || column < 0 || column >= cells.Count) return null;
        return cells[column]?["value"]?.ToString();
    }

    private async Task Ensure(CancellationToken ct)
    {
        if (_ready) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_ready) return;
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_users (username TEXT PRIMARY KEY COLLATE NOCASE, password_hash TEXT NOT NULL, avatar_file TEXT, created_at TEXT NOT NULL)", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_sessions (token_hash TEXT PRIMARY KEY, username TEXT NOT NULL, expires_at INTEGER NOT NULL)", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_profiles (username TEXT PRIMARY KEY COLLATE NOCASE, bio TEXT NOT NULL DEFAULT '', show_server INTEGER NOT NULL DEFAULT 1, show_playtime INTEGER NOT NULL DEFAULT 1)", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_friendships (sender TEXT COLLATE NOCASE NOT NULL, receiver TEXT COLLATE NOCASE NOT NULL, status TEXT NOT NULL, PRIMARY KEY(sender, receiver))", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_players (username TEXT PRIMARY KEY COLLATE NOCASE, game_name TEXT NOT NULL COLLATE NOCASE, cosmetics TEXT NOT NULL DEFAULT '[]', skin TEXT, last_seen INTEGER NOT NULL)", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_account_ids (id INTEGER PRIMARY KEY AUTOINCREMENT, username TEXT NOT NULL UNIQUE COLLATE NOCASE)", ct);
            await Sql("INSERT OR IGNORE INTO gazyava_account_ids(username) SELECT u.username FROM gazyava_users u WHERE NOT EXISTS (SELECT 1 FROM gazyava_account_ids a WHERE a.username = u.username COLLATE NOCASE) ORDER BY u.created_at, u.username", ct);
            await Sql("CREATE TABLE IF NOT EXISTS gazyava_play_runs (run_id TEXT PRIMARY KEY, username TEXT NOT NULL COLLATE NOCASE, seconds INTEGER NOT NULL DEFAULT 0)", ct);
            _ready = true;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> Check(CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("SELECT 1", ct);
        return true;
    }

    public async Task<bool> Register(string username, string password, CancellationToken ct)
    {
        await Ensure(ct);
        if (Cell(await Sql("SELECT username FROM gazyava_users WHERE username = ?", ct, username), 0, 0) is not null) return false;
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);
        await Sql("INSERT INTO gazyava_users (username, password_hash, created_at) VALUES (?, ?, ?)", ct,
            username, Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash), DateTimeOffset.UtcNow.ToString("O"));
        return true;
    }

    public async Task<object?> Login(string username, string password, CancellationToken ct)
    {
        await Ensure(ct);
        var stored = Cell(await Sql("SELECT password_hash FROM gazyava_users WHERE username = ?", ct, username), 0, 0);
        if (stored is null) return null;
        var parts = stored.Split(':');
        if (parts.Length != 2) return null;
        var expected = Convert.FromBase64String(parts[1]);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[0]), 210_000, HashAlgorithmName.SHA256, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(hash, expected)) return null;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var expires = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        await Sql("INSERT INTO gazyava_sessions (token_hash, username, expires_at) VALUES (?, ?, ?)", ct,
            Hash(token), username, expires.ToString());
        var stats = await AccountStats(username, ct);
        return new { token, username, expiresAt = expires, id = stats.Id, playMinutes = stats.Seconds / 60 };
    }

    public async Task<string?> UsernameForSession(string token, CancellationToken ct)
    {
        await Ensure(ct);
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return null;
        return Cell(await Sql("SELECT username FROM gazyava_sessions WHERE token_hash = ? AND expires_at > ?", ct,
            Hash(token), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()), 0, 0);
    }

    public async Task<object?> Profile(string username, CancellationToken ct)
    {
        await Ensure(ct);
        var body = await Sql("SELECT username, avatar_file, created_at FROM gazyava_users WHERE username = ?", ct, username);
        var name = Cell(body, 0, 0);
        if (name is null) return null;
        var settings = await Sql("SELECT bio, show_server, show_playtime FROM gazyava_profiles WHERE username = ?", ct, name);
        var stats = await AccountStats(name, ct);
        bool showPlaytime = Cell(settings, 0, 2) is not "0";
        return new { username = name, avatarUrl = Cell(body, 0, 1) is null ? null : "/api/avatar/" + name,
            createdAt = Cell(body, 0, 2), bio = Cell(settings, 0, 0) ?? "",
            id = stats.Id, playMinutes = showPlaytime ? (long?)(stats.Seconds / 60) : null,
            playSeconds = showPlaytime ? (long?)stats.Seconds : null,
            showServer = Cell(settings, 0, 1) is not "0", showPlaytime };
    }

    public async Task<(long Id, long Seconds)> AccountStats(string username, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("INSERT OR IGNORE INTO gazyava_account_ids(username) SELECT ? WHERE NOT EXISTS (SELECT 1 FROM gazyava_account_ids WHERE username = ?)", ct, username, username);
        var body = await Sql("SELECT id, (SELECT COALESCE(SUM(seconds),0) FROM gazyava_play_runs WHERE username=?) FROM gazyava_account_ids WHERE username=?", ct, username, username);
        return (long.Parse(Cell(body, 0, 0)!), long.Parse(Cell(body, 0, 1)!));
    }

    public async Task ReportPlaytime(string username, string runId, long seconds, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("INSERT INTO gazyava_play_runs(run_id, username, seconds) VALUES (?, ?, ?) ON CONFLICT(run_id) DO UPDATE SET seconds=MAX(seconds,excluded.seconds) WHERE username=excluded.username", ct, runId, username, seconds.ToString());
    }

    public async Task SaveProfile(string username, string bio, bool showServer, bool showPlaytime, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("INSERT INTO gazyava_profiles (username, bio, show_server, show_playtime) VALUES (?, ?, ?, ?) " +
            "ON CONFLICT(username) DO UPDATE SET bio = excluded.bio, show_server = excluded.show_server, show_playtime = excluded.show_playtime",
            ct, username, bio, showServer ? "1" : "0", showPlaytime ? "1" : "0");
    }

    public async Task SetAvatar(string username, string fileName, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("UPDATE gazyava_users SET avatar_file = ? WHERE username = ?", ct, fileName, username);
    }

    public async Task<string?> Avatar(string username, CancellationToken ct)
    {
        await Ensure(ct);
        return Cell(await Sql("SELECT avatar_file FROM gazyava_users WHERE username = ?", ct, username), 0, 0);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
