using System.Text.Json.Nodes;

public sealed partial class TursoStore
{
    private async Task EnsureMarket(CancellationToken ct)
    {
        await Ensure(ct);
        await Sql("CREATE TABLE IF NOT EXISTS gazyava_market (id TEXT PRIMARY KEY, kind TEXT NOT NULL, owner TEXT NOT NULL COLLATE NOCASE, title TEXT NOT NULL, body TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1, parent_id TEXT, created_at INTEGER NOT NULL, updated_at INTEGER NOT NULL)", ct);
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
            var existing = Rows(await Sql("SELECT owner, kind FROM gazyava_market WHERE id = ?", ct, id));
            if (existing.Count == 0 || !existing[0]![0]!["value"]!.ToString().Equals(owner, StringComparison.OrdinalIgnoreCase) || existing[0]![1]!["value"]!.ToString()!.Equals(kind, StringComparison.Ordinal))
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
    }
}
