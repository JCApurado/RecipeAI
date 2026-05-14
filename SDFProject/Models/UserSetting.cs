using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace SDFProject.Models
{
    [Table("user_settings")]
    public class UserSetting : BaseModel
    {
        [PrimaryKey("user_id", false)]
        public string UserId { get; set; } = string.Empty;

        [Column("user_email")]
        public string UserEmail { get; set; } = string.Empty;

        [Column("theme")]
        public string Theme { get; set; } = "light";

        [Column("preferred_voice")]
        public string PreferredVoice { get; set; } = string.Empty;

        [Column("updated_at")]
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
