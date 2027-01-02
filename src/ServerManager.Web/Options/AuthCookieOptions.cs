namespace ServerManager.Web.Options;

public sealed class AuthCookieOptions
{
    public const string SectionName = "Auth";

    /// <summary>"Beni hatırla" işaretlenmediğinde, işlem yapılmazsa oturumun düşme süresi.</summary>
    public int SessionTimeoutMinutes { get; set; } = 60;

    /// <summary>"Beni hatırla" işaretlendiğinde oturumun süresi (gün); panel kullanıldıkça uzar. 0: normal süre geçerlidir.</summary>
    public int RememberMeDays { get; set; } = 7;
}
