using System.Text.Json.Nodes;

public sealed partial class TursoStore
{
    private static JsonArray Rows(JsonNode body) => body["results"]?[0]?["response"]?["result"]?["rows"]?.AsArray() ?? new();

    public async Task<object> Friends(string owner, CancellationToken ct)
    {
        await Ensure(ct);
        var rows = Rows(await Sql("SELECT f.sender, f.receiver, f.status, p.last_seen FROM gazyava_friendships f LEFT JOIN gazyava_players p ON p.username = CASE WHEN f.sender = ? THEN f.receiver ELSE f.sender END WHERE f.sender = ? OR f.receiver = ? LIMIT 500", ct, owner, owner, owner));
        var friends = new List<object>(); var incoming = new List<object>(); var outgoing = new List<object>();
        foreach (var row in rows)
        {
            string sender = row![0]!["value"]!.ToString(), receiver = row[1]!["value"]!.ToString();
            bool sent = sender.Equals(owner, StringComparison.OrdinalIgnoreCase);
            string nick = sent ? receiver : sender;
            long.TryParse(row[3]?["value"]?.ToString(), out var seen);
            bool online = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - seen < 90;
            var entry = new { nick, avatarUrl = "/api/avatar/" + nick, online, server = "", bio = "" };
            if (row[2]!["value"]!.ToString() == "accepted") friends.Add(entry);
            else if (sent) outgoing.Add(entry); else incoming.Add(entry);
        }
        return new { ok = true, friends, incoming, outgoing };
    }

    public async Task FriendAction(string owner, string nick, string action, CancellationToken ct)
    {
        await Ensure(ct);
        if (owner.Equals(nick, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Нельзя добавить себя.");
        if (Cell(await Sql("SELECT username FROM gazyava_users WHERE username = ?", ct, nick), 0, 0) is null)
            throw new ArgumentException("Аккаунт не найден.");
        switch (action)
        {
            case "send":
                var existing = await Sql("SELECT status FROM gazyava_friendships WHERE (sender = ? AND receiver = ?) OR (sender = ? AND receiver = ?)", ct, owner, nick, nick, owner);
                if (Cell(existing, 0, 0) != null) throw new ArgumentException("Заявка или дружба уже существует.");
                await Sql("INSERT OR IGNORE INTO gazyava_friendships(sender, receiver, status) VALUES (?, ?, 'pending')", ct, owner, nick); break;
            case "accept":
                await Sql("UPDATE gazyava_friendships SET status = 'accepted' WHERE sender = ? AND receiver = ? AND status = 'pending'", ct, nick, owner); break;
            case "decline":
                await Sql("DELETE FROM gazyava_friendships WHERE sender = ? AND receiver = ? AND status = 'pending'", ct, nick, owner); break;
            case "cancel":
                await Sql("DELETE FROM gazyava_friendships WHERE sender = ? AND receiver = ? AND status = 'pending'", ct, owner, nick); break;
            case "remove":
                await Sql("DELETE FROM gazyava_friendships WHERE status = 'accepted' AND ((sender = ? AND receiver = ?) OR (sender = ? AND receiver = ?))", ct, owner, nick, nick, owner); break;
            default: throw new ArgumentException("Неизвестное действие.");
        }
    }

    public async Task PublishPlayer(string owner, string gameName, string cosmetics, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("INSERT INTO gazyava_players(username, game_name, cosmetics, last_seen) VALUES (?, ?, ?, ?) ON CONFLICT(username) DO UPDATE SET game_name=excluded.game_name, cosmetics=excluded.cosmetics, last_seen=excluded.last_seen",
            ct, owner, gameName, cosmetics, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
    }

    public async Task SetSkin(string owner, string? png, CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("INSERT INTO gazyava_players(username, game_name, skin, last_seen) VALUES (?, ?, ?, 0) ON CONFLICT(username) DO UPDATE SET skin=excluded.skin", ct, owner, owner, png ?? "");
    }

    public async Task<string?> Skin(string owner, CancellationToken ct)
    {
        await Ensure(ct);
        return Cell(await Sql("SELECT skin FROM gazyava_players WHERE username = ?", ct, owner), 0, 0);
    }

    public async Task<bool> IsFriend(string owner, string nick, CancellationToken ct)
    {
        await Ensure(ct);
        return Cell(await Sql("SELECT 1 FROM gazyava_friendships WHERE status='accepted' AND ((sender=? AND receiver=?) OR (sender=? AND receiver=?))", ct, owner, nick, nick, owner), 0, 0) != null;
    }

    public async Task<object> Players(string[] names, CancellationToken ct)
    {
        await Ensure(ct);
        var result = new List<object>();
        var unique = names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (unique.Length == 0) return result;
        var values = unique.Concat(new[] { DateTimeOffset.UtcNow.AddSeconds(-90).ToUnixTimeSeconds().ToString() }).ToArray();
        var rows = Rows(await Sql("SELECT game_name, username, cosmetics, skin FROM gazyava_players WHERE game_name IN (" + string.Join(',', unique.Select(_ => "?")) + ") AND last_seen > ? ORDER BY last_seen DESC", ct, values));
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            string name = row![0]!["value"]!.ToString();
            if (!included.Add(name)) continue;
            var appearance = JsonNode.Parse(row[2]!["value"]!.ToString());
            var cape = (appearance as JsonObject)?["cape"]?.ToString();
            result.Add(new { gameName = name, username = row[1]!["value"]!.ToString(), cosmetics = appearance is JsonArray ? appearance : appearance?["ids"], skin = row[3]?["value"]?.ToString(), cape, models = (appearance as JsonObject)?["models"] });
        }
        return result;
    }
}
