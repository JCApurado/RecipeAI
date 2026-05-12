using DocumentFormat.OpenXml.Drawing;
using DocumentFormat.OpenXml.EMMA;
using DocumentFormat.OpenXml.Vml.Office;
using SDFProject.Models;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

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

    /*public async Task<string> AskAboutRecipeAsync(Recipe recipe, string userQuestion, IReadOnlyList<ChatMessage>? history = null)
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
    }*/

    public async Task<string> AskAboutRecipeAsync(Recipe recipe, string userQuestion, IReadOnlyList<ChatMessage>? history = null)
    {
        var prompt =
            "You are a cooking assistant. You ONLY know about the following recipe.\n" +
            "Do NOT add, invent, or suggest anything not listed below.\n" +
            "Use EXACTLY the ingredients and steps provided — do not paraphrase or summarize them.\n\n" +
            "=== RECIPE DATA ===\n" +
            "Title: " + recipe.Title + "\n" +
            "Description: " + recipe.Description + "\n" +
            "Category: " + recipe.Category + "\n" +
            "Prep Time: " + recipe.PrepTime + "\n" +
            "Servings: " + recipe.Servings + "\n\n" +
            "--- INGREDIENTS (use ONLY these, word for word) ---\n" +
            recipe.Ingredients + "\n\n" +
            "--- INSTRUCTIONS (follow ONLY these steps, word for word) ---\n" +
            recipe.Instructions + "\n\n" +
            "=== END OF RECIPE DATA ===\n\n" +
            "User question: " + userQuestion + "\n\n" +
            "Rules:\n" +
            "- If asked to dictate or read the recipe, read ALL the steps above exactly as written\n" +
            "- Never skip or combine steps\n" +
            "- Never add ingredients not listed above\n" +
            "- Never suggest alternatives unless asked\n";

        return await AskAsync(prompt, history);
    }

    public async Task<string> AskWithImageAsync(string prompt, string base64Image, string mimeType)
    {
        var url = "https://api.groq.com/openai/v1/chat/completions";

        var body = new
        {
            model = "meta-llama/llama-4-scout-17b-16e-instruct",
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = prompt },
                        new { type = "image_url", image_url = new { url = $"data:{mimeType};base64,{base64Image}" } }
                    }
                }
            },
            temperature = 0.5,
            max_tokens = 1024
        };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync();
                return $"Groq Vision error: {errorBody}";
            }

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "No response.";
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    public Task<string> ExtractRecipeFromImageAsync(string base64Image, string mimeType)
    {
        return AskWithImageAsync(GetJsonPrompt(), base64Image, mimeType);
    }

    public Task<string> ExtractRecipeFromTextAsync(string text)
    {
        return AskAsync(GetJsonPrompt() + "\n\nTEXT CONTENT:\n" + text);
    }

    private string GetJsonPrompt() => """
        Look at the provided content (image or text) and extract the recipe data. 
        If it is a photo of a dish, identify it and provide a standard recipe.
        If it is text or a photo of text, extract the data accurately.
        
        YOU MUST RETURN ONLY A VALID JSON OBJECT WITH NO MARKDOWN CODE BLOCKS OR EXTRA TEXT.
        JSON Structure:
        {
          "Title": "string",
          "Category": "Italian|Asian|Mexican|American|Vegetarian|Dessert|Other",
          "PrepTime": "string (e.g. 30 min)",
          "Servings": number,
          "Description": "string",
          "Ingredients": "string (one per line)",
          "Instructions": "string (step by step)"
        }
        """;
}