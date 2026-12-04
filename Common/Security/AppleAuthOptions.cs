namespace simpleShare_backend.Common.Security;

public sealed class AppleAuthOptions
{
    public const string SectionName = "Apple";
    public string ClientId { get; set; } = "app.shareorb";
    public string TeamId { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
}
