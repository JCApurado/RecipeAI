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

    [Column("is_public")]
    public bool IsPublic { get; set; } = false;

    [Column("likes_count")]
    public int LikesCount { get; set; } = 0;

    [Column("dislikes_count")]
    public int DislikesCount { get; set; } = 0;

    [Column("picks_count")]
    public int PicksCount { get; set; } = 0;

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

[Table("recipe_likes")]
public class RecipeLike : BaseModel
{
    [PrimaryKey("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Column("recipe_id")]
    public string RecipeId { get; set; } = string.Empty;

    [Column("user_id")]
    public string UserId { get; set; } = string.Empty;

    [Column("is_like")]
    public bool IsLike { get; set; } = true;

    [Column("created_at")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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

    public async Task<List<Recipe>> GetAllAsync(string? search = null, string? category = null, bool onlyPublic = false)
    {
        if (!_userSession.IsLoggedIn && !onlyPublic) return new();

        Supabase.Postgrest.Interfaces.IPostgrestTable<Recipe> query = _supabase.Client.From<Recipe>();

        if (onlyPublic)
        {
            query = query.Filter("is_public", Supabase.Postgrest.Constants.Operator.Equals, "true");
        }
        else
        {
            query = query.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, _userSession.UserId!);
        }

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

    public async Task<List<Recipe>> GetCommunityRecipesAsync(string? search = null, string? category = null)
    {
        return await GetAllAsync(search, category, onlyPublic: true);
    }

    public async Task TogglePublicAsync(Recipe recipe)
    {
        recipe.IsPublic = !recipe.IsPublic;
        await UpdateAsync(recipe);
    }

    public async Task LikeRecipeAsync(string recipeId, bool isLike)
    {
        if (!_userSession.IsLoggedIn) return;

        // Check if already liked/disliked
        var existing = await _supabase.Client.From<RecipeLike>()
            .Filter("recipe_id", Supabase.Postgrest.Constants.Operator.Equals, recipeId)
            .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, _userSession.UserId!)
            .Get();

        if (existing.Models.Any())
        {
            var oldLike = existing.Models.First();
            if (oldLike.IsLike == isLike)
            {
                // Remove like/dislike
                await _supabase.Client.From<RecipeLike>().Delete(oldLike);
            }
            else
            {
                // Toggle from like to dislike or vice versa
                oldLike.IsLike = isLike;
                await _supabase.Client.From<RecipeLike>().Update(oldLike);
            }
        }
        else
        {
            // New like/dislike
            var newLike = new RecipeLike { RecipeId = recipeId, UserId = _userSession.UserId!, IsLike = isLike };
            await _supabase.Client.From<RecipeLike>().Insert(newLike);
        }
    }

    public async Task IncrementPickCountAsync(string recipeId)
    {
        var resp = await _supabase.Client.From<Recipe>()
            .Filter("id", Supabase.Postgrest.Constants.Operator.Equals, recipeId)
            .Get();
        var recipe = resp.Models.FirstOrDefault();
        if (recipe != null)
        {
            recipe.PicksCount++;
            await _supabase.Client.From<Recipe>().Update(recipe);
        }
    }

    public async Task<List<Recipe>> GetMostPickedByUserAsync(int count = 4)
    {
        var all = await GetAllAsync();
        return all.OrderByDescending(r => r.PicksCount).Take(count).ToList();
    }

    public async Task<List<Recipe>> GetMostLikedCommunityAsync(int count = 4)
    {
        var community = await GetCommunityRecipesAsync();
        return community.OrderByDescending(r => r.LikesCount).Take(count).ToList();
    }

    public async Task<List<Recipe>> GetUserMostLikedByCommunityAsync(int count = 4)
    {
        var all = await GetAllAsync();
        return all.Where(r => r.IsPublic).OrderByDescending(r => r.LikesCount).Take(count).ToList();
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
        if (!_userSession.IsLoggedIn)
        {
            throw new UnauthorizedAccessException("You must be logged in to update recipes.");
        }

        var userId = _userSession.UserId!;

        // Defense-in-depth: prevent updating recipes that don't belong to the current user.
        if (!string.IsNullOrWhiteSpace(recipe.UserId) && !string.Equals(recipe.UserId, userId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("You can only update recipes you own.");
        }

        recipe.UserId = userId;
        recipe.UpdatedAt = DateTime.UtcNow;

        var response = await _supabase.Client
            .From<Recipe>()
            .Filter("id", Supabase.Postgrest.Constants.Operator.Equals, recipe.Id)
            .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
            .Update(recipe);

        var updated = response.Models.FirstOrDefault();
        return updated ?? throw new UnauthorizedAccessException("Recipe update was not permitted.");
    }

    public async Task DeleteAsync(string id)
    {
        if (!_userSession.IsLoggedIn)
        {
            throw new UnauthorizedAccessException("You must be logged in to delete recipes.");
        }

        await _supabase.Client
            .From<Recipe>()
            .Filter("id", Supabase.Postgrest.Constants.Operator.Equals, id)
            .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, _userSession.UserId!)
            .Delete();
    }

    public async Task ToggleFavoriteAsync(Recipe recipe)
    {
        recipe.IsFavorite = !recipe.IsFavorite;
        await UpdateAsync(recipe);
    }

    public async Task DeleteAllUserDataAsync()
    {
        if (!_userSession.IsLoggedIn) return;

        var userId = _userSession.UserId!;

        try
        {
            // 1. Delete all likes by this user
            await _supabase.Client.From<RecipeLike>()
                .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
                .Delete();

            // 2. Delete all recipes by this user
            await _supabase.Client.From<Recipe>()
                .Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
                .Delete();
            
            // 3. Clear Storage files if necessary (optional but good)
            // bucket.Remove(new List<string> { userId }); // Requires admin or specific policy
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RecipeService] DeleteAllUserDataAsync error: {ex.Message}");
        }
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

    public async Task<string> UploadImageAsync(byte[] data, string fileName, string contentType)
    {
        var bucket = _supabase.Client.Storage.From("recipe-images");
        
        // Ensure folder per user
        var path = $"{_userSession.UserId}/{Guid.NewGuid()}_{fileName}";
        
        await bucket.Upload(data, path, new Supabase.Storage.FileOptions { ContentType = contentType });
        
        return bucket.GetPublicUrl(path);
    }

    public static string EmojiForCategory(string category)
    {
        return category switch
        {
            "Italian" => "🍝",
            "Asian" => "🍜",
            "Mexican" => "🌮",
            "American" => "🍔",
            "Vegetarian" => "🥗",
            "Dessert" => "🍰",
            _ => "🍽️"
        };
    }

    public static string ColorForCategory(string category)
    {
        return category switch
        {
            "Italian" => "#FFE0E0",
            "Asian" => "#E0F7FA",
            "Mexican" => "#FFF3E0",
            "American" => "#F1F8E9",
            "Vegetarian" => "#E8F5E9",
            "Dessert" => "#FCE4EC",
            _ => "#F5F5F5"
        };
    }
}