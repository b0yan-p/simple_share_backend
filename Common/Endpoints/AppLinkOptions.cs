namespace simpleShare_backend.Common.Endpoints;

/// <summary>
/// The public website origin used for shared and emailed links. Build links
/// from it rather than from the incoming API request host.
/// </summary>
public sealed class AppLinkOptions
{
    public const string SectionName = "AppLinks";

    /// <summary>Origin without a trailing slash, e.g. "https://shareorb.app".</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;
}
