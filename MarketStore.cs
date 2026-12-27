using System.Text.Json.Nodes;

public sealed partial class TursoStore
{
    private async Task EnsureMarket(CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("CREATE TABLE IF NOT EXISTS gazyava_market (id TEXT PRIMARY KEY, kind TEXT NOT NULL, owner TEXT NOT NULL COLLATE NOCASE, title TEXT NOT NULL, body TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1, parent_id TEXT, created_at INTEGER NOT NULL, updated_at INTEGER NOT NULL)", ct);
        await Sql("CREATE TABLE IF NOT EXISTS gazyava_market_votes (item_id TEXT NOT NULL, username TEXT NOT NULL COLLATE NOCASE, value INTEGER NOT NULL, PRIMARY KEY(item_id, username))", ct);
        await Sql("CREATE TABLE IF NOT EXISTS gazyava_market_sections (kind TEXT PRIMARY KEY, enabled INTEGER NOT NULL)", ct);
    }

    public async Task<object> MarketSections(CancellationToken ct)
    {
        await EnsureMarket(ct);
        var rows = Rows(await Sql("SELECT kind, enabled FROM gazyava_market_sections", ct));
        var disabled = rows.Where(row => row?[1]?["value"]?.ToString() == "0")
            .Select(row => row![0]!["value"]!.ToString()).ToHashSet();
        return new { configs = !disabled.Contains("configs"), scripts = !disabled.Contains("scripts"), cosmetics = !disabled.Contains("cosmetics"), game = !disabled.Contains("game") };
    }

    public async Task SetMarketSection(string kind, bool enabled, CancellationToken ct)
    {
        await EnsureMarket(ct);
        await Sql("INSERT INTO gazyava_market_sections(kind, enabled) VALUES (?, ?) ON CONFLICT(kind) DO UPDATE SET enabled = excluded.enabled", ct, kind, enabled ? "1" : "0");
    }

    public async Task<bool> MarketSectionEnabled(string kind, CancellationToken ct)
    {
        if (MarketRoutes.ModelKind(kind) || kind is "capes" or "skins" or "graffiti") kind = "cosmetics";
        await EnsureMarket(ct);
        return Cell(await Sql("SELECT enabled FROM gazyava_market_sections WHERE kind = ?", ct, kind), 0, 0) is not "0";
    }

    public async Task<string?> MarketItemKind(string id, CancellationToken ct)
    {
        await EnsureMarket(ct);
        return Cell(await Sql("SELECT kind FROM gazyava_market WHERE id = ?", ct, id), 0, 0);
    }

    public async Task<object?> MarketVotes(string id, string? username, CancellationToken ct)
    {
        await EnsureMarket(ct);
        if (Cell(await Sql("SELECT id FROM gazyava_market WHERE id = ?", ct, id), 0, 0) is null) return null;
        var counts = await Sql("SELECT COALESCE(SUM(CASE WHEN value = 1 THEN 1 ELSE 0 END),0), COALESCE(SUM(CASE WHEN value = -1 THEN 1 ELSE 0 END),0) FROM gazyava_market_votes WHERE item_id = ?", ct, id);
        var own = username is null ? null : Cell(await Sql("SELECT value FROM gazyava_market_votes WHERE item_id = ? AND username = ?", ct, id, username), 0, 0);
        return new { likes = int.Parse(Cell(counts, 0, 0) ?? "0"), dislikes = int.Parse(Cell(counts, 0, 1) ?? "0"), vote = own is null ? 0 : int.Parse(own) };
    }

    public async Task SetMarketVote(string id, string username, int value, CancellationToken ct)
    {
        await EnsureMarket(ct);
        if (value == 0) await Sql("DELETE FROM gazyava_market_votes WHERE item_id = ? AND username = ?", ct, id, username);
        else await Sql("INSERT INTO gazyava_market_votes(item_id, username, value) VALUES (?, ?, ?) ON CONFLICT(item_id, username) DO UPDATE SET value = excluded.value", ct, id, username, value.ToString());
    }

    public async Task<object> MarketList(string kind, string? owner, CancellationToken ct)
    {
        await EnsureMarket(ct);
        var rows = Rows(await Sql("SELECT id, kind, owner, title, version, parent_id, updated_at FROM gazyava_market WHERE kind = ? ORDER BY updated_at DESC LIMIT 200", ct, kind));
        return rows.Select(row => new { id = row![0]!["value"]!.ToString(), kind = row[1]!["value"]!.ToString(), owner = row[2]!["value"]!.ToString(), title = row[3]!["value"]!.ToString(), version = int.Parse(row[4]!["value"]!.ToString()), parentId = row[5]?["value"]?.ToString(), updatedAt = long.Parse(row[6]!["value"]!.ToString()), mine = owner != null && row[2]!["value"]!.ToString().Equals(owner, StringComparison.OrdinalIgnoreCase) }).ToArray();
    }

    public async Task<object?> MarketGet(string id, CancellationToken ct)
    {
        await EnsureMarket(ct);
        var rows = Rows(await Sql("SELECT id, kind, owner, title, body, version, parent_id FROM gazyava_market WHERE id = ?", ct, id));
        if (rows.Count == 0) return null;
        var row = rows[0]!;
        return new { id = row[0]!["value"]!.ToString(), kind = row[1]!["value"]!.ToString(), owner = row[2]!["value"]!.ToString(), title = row[3]!["value"]!.ToString(), body = row[4]!["value"]!.ToString(), version = int.Parse(row[5]!["value"]!.ToString()), parentId = row[6]?["value"]?.ToString() };
    }

    public async Task<object> MarketPublish(string owner, string kind, string title, string body, string? id, string? parentId, CancellationToken ct)
    {
        await EnsureMarket(ct);
        string now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        if (id != null)
        {
            if (Cell(await Sql("SELECT 1 FROM gazyava_market WHERE id = ? AND owner = ? AND kind = ?", ct, id, owner, kind), 0, 0) is null)
                throw new UnauthorizedAccessException("Изменять публикацию может только её автор.");
            await Sql("UPDATE gazyava_market SET title = ?, body = ?, version = version + 1, updated_at = ? WHERE id = ?", ct, title, body, now, id);
            return new { id, updated = true };
        }
        if (parentId != null && Cell(await Sql("SELECT id FROM gazyava_market WHERE id = ? AND kind = ?", ct, parentId, kind), 0, 0) is null)
            throw new ArgumentException("Исходная публикация не найдена.");
        string newId = Guid.NewGuid().ToString("N");
        await Sql("INSERT INTO gazyava_market(id, kind, owner, title, body, version, parent_id, created_at, updated_at) VALUES (?, ?, ?, ?, ?, 1, ?, ?, ?)", ct, newId, kind, owner, title, body, parentId ?? "", now, now);
        return new { id = newId, updated = false };
    }

    public async Task MarketRemove(string owner, string id, CancellationToken ct)
    {
        await EnsureMarket(ct);
        await Sql("DELETE FROM gazyava_market WHERE id = ? AND owner = ?", ct, id, owner);
        await Sql("DELETE FROM gazyava_market_votes WHERE item_id = ? AND NOT EXISTS (SELECT 1 FROM gazyava_market WHERE id = ?)", ct, id, id);
    }
}
