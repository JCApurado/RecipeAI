using System.Net.Http.Json;
using System.Text.Json;

namespace SDFProject.Services;

public class GeminiService
{
    private readonly HttpClient _http;
    private readonly string _apiKey;

    public GeminiService(IConfiguration config, HttpClient http)
    {
        _http = http;
        _apiKey = config["Gemini:ApiKey"]
            ?? throw new Exception("Gemini API key not configured - check appsettings.json");

        if (_apiKey == "YOUR_GEMINI_API_KEY" || _apiKey.Length < 10)
            throw new Exception("Gemini API key is still a placeholder - replace it in appsettings.json");
    }

    public async Task<string> AskAsync(string prompt)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent?key={_apiKey}";

        var body = new
        {
            contents = new[]
            {
            new { parts = new[] { new { text = prompt } } }
        }
        };

        int[] waitSeconds = { 15, 30, 60 }; // wait longer each retry

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var response = await _http.PostAsJsonAsync(url, body);

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                if (attempt < 2)
                {
                    await Task.Delay(waitSeconds[attempt] * 1000);
                    continue;
                }
                return "The AI is rate limited right now. Please wait a minute and try again.";
            }

            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);

            return doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString() ?? "No response from Gemini.";
        }

        return "Could not get a response after multiple attempts. Please try again later.";
    }

    public async Task<string> AskAboutRecipeAsync(Recipe recipe, string userQuestion)
    {
        var prompt = $"""
            You are a helpful cooking assistant. The user is asking about the following recipe:

            Recipe: {recipe.Title}
            Description: {recipe.Description}
            Category: {recipe.Category}
            Prep Time: {recipe.PrepTime}
            Servings: {recipe.Servings}

            Ingredients:
            {recipe.Ingredients}

            Instructions:
            {recipe.Instructions}

            User's question: {userQuestion}

            Please give a helpful, concise answer. If asked to dictate the recipe, 
            read through it step by step in a friendly, clear way suitable for text-to-speech.
            """;

        return await AskAsync(prompt);
    }

    public async Task<string> AskWithImageAsync(string prompt, string base64Image, string mimeType)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent?key={_apiKey}";

        var body = new
        {
            contents = new[]
            {
            new
            {
                parts = new object[]
                {
                    new { text = prompt },
                    new
                    {
                        inline_data = new
                        {
                            mime_type = mimeType,
                            data = base64Image
                        }
                    }
                }
            }
        }
        };

        var response = await _http.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(json);

        return doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? "No response.";
    }

    public Task<string> ExtractRecipeFromImageAsync(string base64Image, string mimeType)
    {
        const string prompt = """
            You are a recipe extraction assistant. Read the image and return only the recipe text.
            Include the title (if visible), ingredients list, and step-by-step instructions.
            Do not add extra commentary or formatting beyond the recipe content.
            """;

        return AskWithImageAsync(prompt, base64Image, mimeType);
    }
}