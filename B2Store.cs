using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

public sealed class B2Store
{
    private readonly HttpClient _http;
    private readonly string _keyId;
    private readonly string _key;
    private readonly string _bucketName;

    public B2Store(IConfiguration config, IHttpClientFactory factory)
    {
        _keyId = config["B2_KEY_ID"] ?? throw new InvalidOperationException("B2_KEY_ID missing");
        _key = config["B2_APPLICATION_KEY"] ?? throw new InvalidOperationException("B2_APPLICATION_KEY missing");
        _bucketName = config["B2_BUCKET_NAME"] ?? throw new InvalidOperationException("B2_BUCKET_NAME missing");
        _http = factory.CreateClient();
    }

    private async Task<(string ApiUrl, string DownloadUrl, string Token, string AccountId)> Authorize(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.backblazeb2.com/b2api/v2/b2_authorize_account");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(_keyId + ":" + _key)));
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return (body["apiUrl"]!.ToString(), body["downloadUrl"]!.ToString(),
            body["authorizationToken"]!.ToString(), body["accountId"]!.ToString());
    }

    private async Task<JsonNode> Post(string url, string token, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
    }

    private async Task<string> BucketId((string ApiUrl, string DownloadUrl, string Token, string AccountId) auth, CancellationToken ct)
    {
        var body = await Post(auth.ApiUrl + "/b2api/v2/b2_list_buckets", auth.Token,
            new JsonObject { ["accountId"] = auth.AccountId, ["bucketName"] = _bucketName }, ct);
        var buckets = body["buckets"]?.AsArray();
        return buckets is { Count: > 0 } ? buckets[0]?["bucketId"]?.ToString() ?? throw new InvalidOperationException("B2 bucket ID missing")
            : throw new InvalidOperationException("B2 bucket not found");
    }

    public async Task Upload(string fileName, byte[] bytes, string contentType, CancellationToken ct)
    {
        var auth = await Authorize(ct);
        var bucketId = await BucketId(auth, ct);
        var upload = await Post(auth.ApiUrl + "/b2api/v2/b2_get_upload_url", auth.Token,
            new JsonObject { ["bucketId"] = bucketId }, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, upload["uploadUrl"]!.ToString());
        request.Headers.TryAddWithoutValidation("Authorization", upload["authorizationToken"]!.ToString());
        request.Headers.TryAddWithoutValidation("X-Bz-File-Name", Uri.EscapeDataString(fileName));
        request.Headers.TryAddWithoutValidation("X-Bz-Content-Sha1", Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant());
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<byte[]> Download(string fileName, CancellationToken ct)
    {
        var auth = await Authorize(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            auth.DownloadUrl + "/file/" + Uri.EscapeDataString(_bucketName) + "/" + string.Join('/', fileName.Split('/').Select(Uri.EscapeDataString)));
        request.Headers.TryAddWithoutValidation("Authorization", auth.Token);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
}
