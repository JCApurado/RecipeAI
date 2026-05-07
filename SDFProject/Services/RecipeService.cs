using Supabase;
using Supabase.Postgrest;
using SDFProject.Services;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;
using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace SDFProject.Services;

[Table("recipes")]
public class Recipe : BaseModel
{
    [PrimaryKey("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Column("user_id")]
    public string UserId { get; set; } = string.Empty;

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("description")]
    public string Description { get; set; } = string.Empty;

    [Column("category")]
    public string Category { get; set; } = string.Empty;

    [Column("ingredients")]
    public string Ingredients { get; set; } = string.Empty;

    [Column("instructions")]
    public string Instructions { get; set; } = string.Empty;

    [Column("prep_time")]
    public string PrepTime { get; set; } = string.Empty;

    [Column("servings")]
    public int Servings { get; set; } = 4;

    [Column("emoji")]
    public string Emoji { get; set; } = "🍽️";

    [Column("color")]
    public string Color { get; set; } = "#FFF3E0";

    [Column("is_favorite")]
    public bool IsFavorite { get; set; } = false;

    [Column("image_url")]
    public string? ImageUrl { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Helpers (not stored in DB)
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public List<string> IngredientList =>
    Ingredients.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
}

public class RecipeService
{
    private readonly SupabaseClientService _supabase;
    private readonly UserSession _userSession;

    public RecipeService(SupabaseClientService supabase, UserSession userSession)
    {
        _supabase = supabase;
        _userSession = userSession;
    }

    public async Task<List<Recipe>> GetAllAsync(string? search = null, string? category = null)
    {
        if (!_userSession.IsLoggedIn) return new();

        var query = _supabase.Client
            .From<Recipe>()
            .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, _userSession.UserId!);

        var response = await query.Get();
        var results = response.Models;

        if (!string.IsNullOrWhiteSpace(search))
            results = results.Where(r =>
                r.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                r.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                r.Ingredients.Contains(search, StringComparison.OrdinalIgnoreCase)
            ).ToList();

        if (!string.IsNullOrWhiteSpace(category) && category != "All")
            results = results.Where(r => r.Category == category).ToList();

        return results.OrderByDescending(r => r.UpdatedAt).ToList();
    }

    public async Task<Recipe?> GetByIdAsync(string id)
    {
        var response = await _supabase.Client
            .From<Recipe>()
            .Filter("id", Supabase.Postgrest.Constants.Operator.Equals, id)
            .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, _userSession.UserId!)
            .Get();
        return response.Models.FirstOrDefault();
    }

    public async Task<Recipe> AddAsync(Recipe recipe)
    {
        recipe.UserId = _userSession.UserId!;
        recipe.UpdatedAt = DateTime.UtcNow;
        var response = await _supabase.Client.From<Recipe>().Insert(recipe);
        return response.Models.First();
    }

    public async Task<Recipe> UpdateAsync(Recipe recipe)
    {
        recipe.UpdatedAt = DateTime.UtcNow;
        var response = await _supabase.Client.From<Recipe>().Update(recipe);
        return response.Models.First();
    }

    public async Task DeleteAsync(string id)
    {
        await _supabase.Client
            .From<Recipe>()
            .Filter("id", Supabase.Postgrest.Constants.Operator.Equals, id)
            .Delete();
    }

    public async Task ToggleFavoriteAsync(Recipe recipe)
    {
        recipe.IsFavorite = !recipe.IsFavorite;
        await UpdateAsync(recipe);
    }

    public async Task<int> GetCountAsync()
    {
        var all = await GetAllAsync();
        return all.Count;
    }

    public async Task<List<Recipe>> GetRecentAsync(int count = 4)
    {
        var all = await GetAllAsync();
        return all.Take(count).ToList();
    }

    public static string EmojiForCategory(string cat) => cat switch
    {
        "Italian" => "🍝",
        "Asian" => "🍜",
        "Mexican" => "🌮",
        "American" => "🍔",
        "Vegetarian" => "🥗",
        "Dessert" => "🍰",
        _ => "🍽️"
    };

    public static string ColorForCategory(string cat) => cat switch
    {
        "Italian" => "#FFF3E0",
        "Asian" => "#E8F5E9",
        "Mexican" => "#FCE4EC",
        "American" => "#E3F2FD",
        "Vegetarian" => "#F1F8E9",
        "Dessert" => "#F3E5F5",
        _ => "#F5F5F5"
    };
}