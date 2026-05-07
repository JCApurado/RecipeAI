using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SDFProject.Models;

namespace SDFProject.Services;

public class GeminiService
{
    private const string CookingSystemPrompt = "You are a cooking-only assistant. Only answer questions about cooking, recipes, ingredients, techniques, meal planning, food safety, or kitchen tools. If a request is not about cooking or food, politely refuse and ask the user to rephrase a cooking-related question.";
    private readonly HttpClient _http;
    private readonly string _apiKey;

    public GeminiService(IConfiguration config, HttpClient http)
    {
        _http = http;
        _apiKey = config["Gemini:ApiKey"]
            ?? throw new Exception("API key not configured - check appsettings.json");

        if (_apiKey == "YOUR_GEMINI_API_KEY" || _apiKey.Length < 10)
            throw new Exception("API key is still a placeholder - replace it in appsettings.json");
    }

    public async Task<string> AskAsync(string prompt, IReadOnlyList<ChatMessage>? history = null)
    {
        var url = "https://api.groq.com/openai/v1/chat/completions";

        var messages = new List<object>
        {
            new { role = "system", content = CookingSystemPrompt }
        };

        if (history != null && history.Count > 0)
        {
            foreach (var message in history)
            {
                messages.Add(new
                {
                    role = message.IsUser ? "user" : "assistant",
                    content = message.Text
                });
            }
        }

        messages.Add(new { role = "user", content = prompt });

        var body = new
        {
            model = "llama-3.3-70b-versatile",
            messages
        };

        int[] waitSeconds = { 5, 10, 15 }; // wait longer each retry

        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            var response = await _http.SendAsync(request);

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                if (attempt < 2)
                {
                    await Task.Delay(waitSeconds[attempt] * 1000);
                    continue;
                }

                var errorBody = await response.Content.ReadAsStringAsync();
                return $"Groq API rate limit error ({(int)response.StatusCode} {response.ReasonPhrase}): {errorBody}";
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync();
                return $"Groq API error ({(int)response.StatusCode} {response.ReasonPhrase}): {errorBody}";
            }

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);

            return doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? "No response from Groq.";
        }

        return "Could not get a response after multiple attempts. Please try again later.";
    }

    public async Task<string> AskAboutRecipeAsync(Recipe recipe, string userQuestion, IReadOnlyList<ChatMessage>? history = null)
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

        return await AskAsync(prompt, history);
    }

    public async Task<string> AskWithImageAsync(string prompt, string base64Image, string mimeType)
    {
        return "Groq's llama3-70b-8192 model does not support images.";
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