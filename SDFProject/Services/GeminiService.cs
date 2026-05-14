using DocumentFormat.OpenXml.Drawing;
using DocumentFormat.OpenXml.EMMA;
using DocumentFormat.OpenXml.Vml.Office;
using SDFProject.Models;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SDFProject.Services;

public class GeminiService
{
    private const string CookingSystemPrompt = "You are a recipe assistant that ONLY uses information from the provided recipes for core details. Before providing full ingredients or steps, you MUST ask the user if they want to see them. You can provide recommendations (pairings, serving tips, variations) for any recipe mentioned. For core recipe data (ingredients/steps), you must not use any outside knowledge. If a question cannot be answered using the provided recipe data and isn't a recommendation request, politely explain that you don't have that information.";
    private readonly HttpClient _http;
    private readonly UnsplashService _unsplash;
    private readonly string _apiKey;

    public GeminiService(IConfiguration config, HttpClient http, UnsplashService unsplash)
    {
        _http = http;
        _unsplash = unsplash;
        _apiKey = config["Gemini:ApiKey"]
            ?? throw new Exception("API key not configured - check appsettings.json");

        if (_apiKey == "YOUR_GEMINI_API_KEY" || _apiKey.Length < 10)
            throw new Exception("API key is still a placeholder - replace it in appsettings.json");
    }

    public async Task<string> AskAsync(string prompt, IReadOnlyList<ChatMessage>? history = null, string? systemPrompt = null)
    {
        var url = "https://api.groq.com/openai/v1/chat/completions";

        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt ?? CookingSystemPrompt }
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

    public async Task<AIResponse> AskAboutRecipeAsync(Recipe recipe, string userQuestion, IReadOnlyList<ChatMessage>? history = null)
    {
        var systemPrompt = 
            "You are a strict recipe assistant. You ONLY know about the following recipe:\n" +
            $"TITLE: {recipe.Title}\n" +
            $"DESCRIPTION: {recipe.Description}\n" +
            $"INGREDIENTS: {recipe.Ingredients}\n" +
            $"INSTRUCTIONS: {recipe.Instructions}\n\n" +
            "RULES:\n" +
            "1. BEFORE providing the full ingredients list or step-by-step instructions, you MUST ask the user if they want to see them (Yes/No).\n" +
            "2. You ARE allowed to provide helpful recommendations, pairings, or serving tips for this specific recipe using your general knowledge.\n" +
            "3. For the core recipe data (ingredients and steps), ONLY use the text provided above.\n" +
            "4. If asked for something not in the text (and it's not a recommendation), say 'I don't have that information in this recipe.'\n" +
            "5. If the user says Yes to seeing the details, provide them clearly.";

        var text = await AskAsync(userQuestion, history, systemPrompt);
        var imageUrls = new List<string>();
        if (ShouldIncludeImages(text))
        {
            var query = BuildImageQuery(recipe);
            if (!string.IsNullOrWhiteSpace(query))
            {
                imageUrls = await _unsplash.SearchImagesAsync(query, 3);
            }
        }

        return new AIResponse
        {
            Text = text,
            ImageUrls = imageUrls
        };
    }

    public async Task<AIResponse> AskWithRecipesAsync(List<Recipe> recipes, string userQuestion, IReadOnlyList<ChatMessage>? history = null)
    {
        var recipeContext = string.Join("\n\n---\n\n", recipes.Select(r => 
            $"RECIPE: {r.Title}\nIngredients: {r.Ingredients}\nInstructions: {r.Instructions}"));

        var systemPrompt = 
            "You are a recipe assistant. You have access to the following recipes from the user's collection:\n\n" +
            recipeContext + "\n\n" +
            "RULES:\n" +
            "1. If the user asks for a specific recipe, summarize it briefly and ask 'Would you like the detailed list of ingredients and steps?'.\n" +
            "2. ONLY provide the full details if the user confirms.\n" +
            "3. You ARE encouraged to provide recommendations or serving suggestions for any recipe in the collection.\n" +
            "4. For core data, ONLY use the info from the recipes above.\n" +
            "5. Do not use general cooking knowledge for core ingredients/steps.";

        var text = await AskAsync(userQuestion, history, systemPrompt);
        var imageUrls = new List<string>();
        if (ShouldIncludeImages(text))
        {
            var query = await BuildImageQueryFromModelAsync(userQuestion, text);
            if (!string.IsNullOrWhiteSpace(query))
            {
                imageUrls = await _unsplash.SearchImagesAsync(query, 3);
            }
        }

        return new AIResponse
        {
            Text = text,
            ImageUrls = imageUrls
        };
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

    private static string BuildImageQuery(Recipe recipe)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(recipe.Title))
        {
            parts.Add(recipe.Title);
        }

        parts.AddRange(GetIngredientKeywords(recipe.Ingredients, 2));
        return string.Join(' ', parts);
    }

    private static IEnumerable<string> GetIngredientKeywords(string ingredients, int count)
    {
        if (string.IsNullOrWhiteSpace(ingredients))
        {
            yield break;
        }

        var separators = new[] { '\n', ',', ';' };
        var unitsPattern = new Regex(@"\b(cups?|tbsp|tsp|tablespoons?|teaspoons?|ounces?|oz|grams?|g|kg|ml|l|pounds?|lbs?|pinch|cloves?|slices?)\b", RegexOptions.IgnoreCase);
        var numberPattern = new Regex(@"^\d+[\d\s\/\.-]*", RegexOptions.None);
        var added = 0;

        foreach (var part in ingredients.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            trimmed = numberPattern.Replace(trimmed, string.Empty).Trim();
            trimmed = unitsPattern.Replace(trimmed, string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 3)
            {
                trimmed = string.Join(' ', words.Take(3));
            }

            yield return trimmed;
            added++;

            if (added >= count)
            {
                yield break;
            }
        }
    }

    private static string BuildImageQueryFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "for", "to", "of", "with", "in", "on", "at",
            "how", "make", "recipe", "please", "can", "could", "should", "want", "i", "me",
            "my", "is", "are", "it", "that", "this", "these", "those", "you", "we", "our"
        };

        var words = Regex.Matches(text, @"[A-Za-z]+")
            .Select(m => m.Value)
            .Where(word => !stopWords.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();

        return words.Count == 0 ? string.Empty : string.Join(' ', words);
    }

    private static bool ShouldIncludeImages(string assistantResponse)
    {
        if (string.IsNullOrWhiteSpace(assistantResponse))
        {
            return false;
        }

        if (Regex.IsMatch(assistantResponse, @"\bstep\b", RegexOptions.IgnoreCase))
        {
            return false;
        }

        if (Regex.IsMatch(assistantResponse, @"(^|\n)\s*(\d+\.|-\s*\d+\.)\s", RegexOptions.Multiline))
        {
            return false;
        }

        return true;
    }

    private async Task<string> BuildImageQueryFromModelAsync(string userQuestion, string assistantResponse)
    {
        var keywordPrompt = $"""
            Extract 1-3 food or ingredient keywords only.
            Return a comma-separated list with no extra text.
            If there are no food or ingredient keywords, return an empty response.

            User question: {userQuestion}
            Assistant response: {assistantResponse}
            """;

        var keywords = await AskAsync(keywordPrompt, null, "You extract food or ingredient keywords only.");
        return NormalizeKeywords(keywords);
    }

    private static string NormalizeKeywords(string keywords)
    {
        if (string.IsNullOrWhiteSpace(keywords))
        {
            return string.Empty;
        }

        var separators = new[] { ',', ';', '\n', '\r', '\t', '|' };
        var parts = keywords.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        var cleaned = new List<string>();

        foreach (var part in parts)
        {
            var trimmed = Regex.Replace(part, @"[^A-Za-z\s]", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 3)
            {
                trimmed = string.Join(' ', words.Take(3));
            }

            cleaned.Add(trimmed);

            if (cleaned.Count >= 3)
            {
                break;
            }
        }

        return cleaned.Count == 0 ? string.Empty : string.Join(' ', cleaned);
    }
}