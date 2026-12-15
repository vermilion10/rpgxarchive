using System.Net;

namespace RpgxArchive.Core.Http;

public static class RpgxHttpClient
{
    private static readonly Lazy<HttpClient> LazyClient = new(Create);
    private static Uri? _referrer;

    public static HttpClient Instance => LazyClient.Value;

    public static void UseReferrer(Uri referrer)
    {
        if (LazyClient.IsValueCreated)
        {
            throw new InvalidOperationException("The HTTP client is already in use; set the referrer first.");
        }

        _referrer = referrer;
    }

    public static bool IsMissing(HttpStatusCode status) =>
        status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden;

    public static async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await Instance.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode} {url}", null, response.StatusCode);
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    public static async Task<string> GetStringAsync(string url, CancellationToken cancellationToken) =>
        System.Text.Encoding.UTF8.GetString(await GetBytesAsync(url, cancellationToken)).Trim();

    private static HttpClient Create()
    {
        var socketHandler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 32,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None,
        };

        var client = new HttpClient(new RetryHandler { InnerHandler = socketHandler })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.Referrer = _referrer;

        return client;
    }
}
