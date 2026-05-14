using System.Text.Json;

namespace SDFProject.Services;

public class UnsplashService
{
    private readonly HttpClient _http;
    private readonly string _accessKey;

    public UnsplashService(IConfiguration config, HttpClient http)
    {
        _http = http;
        _accessKey = config["Unsplash:AccessKey"] ?? string.Empty;
    }

    public async Task<List<string>> SearchImagesAsync(string query, int count = 3)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(_accessKey))
        {
            return new List<string>();
        }

        try
        {
            var requestUrl = $"https://api.unsplash.com/search/photos?query={Uri.EscapeDataString(query)}&per_page={count}";
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Add("Authorization", $"Client-ID {_accessKey}");

            var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                return new List<string>();
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("results", out var results))
            {
                return new List<string>();
            }

            var urls = new List<string>();
            foreach (var item in results.EnumerateArray())
            {
                if (item.TryGetProperty("urls", out var urlNode) &&
                    urlNode.TryGetProperty("regular", out var regular))
                {
                    var url = regular.GetString();
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        urls.Add(url);
                    }
                }

                if (urls.Count >= count)
                {
                    break;
                }
            }

            return urls;
        }
        catch
        {
            return new List<string>();
        }
    }
}
