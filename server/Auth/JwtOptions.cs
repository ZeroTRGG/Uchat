public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;

    public TimeSpan AccessTokenLifetime { get; set; }
    public TimeSpan ClockSkew { get; set; }
    public TimeSpan KeyRotationInterval { get; set; }
}