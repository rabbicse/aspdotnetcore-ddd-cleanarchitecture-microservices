namespace Screening.Search.Elasticsearch.Infrastructure;

/// <summary>
/// The nodes of <c>ConnectionStrings:Elasticsearch</c>: one URL (<c>http://localhost:9200</c>) or several, separated by
/// commas (<c>http://es-1:9200,http://es-2:9200,http://es-3:9200</c>, the ha overlay). Credentials, if any, go in the
/// user-info of the URLs and must be the same on every one; they are taken out of the node URLs and returned apart.
/// (A class, not a record: a record's generated ToString would print the password.)
/// </summary>
public sealed class ElasticsearchNodes
{
    private ElasticsearchNodes(IReadOnlyList<Uri> uris, string? userName, string? password)
    {
        Uris = uris;
        UserName = userName;
        Password = password;
    }

    /// <summary>The node URLs, without credentials.</summary>
    public IReadOnlyList<Uri> Uris { get; }

    /// <summary>The basic-authentication user, or <see langword="null"/> without credentials.</summary>
    public string? UserName { get; }

    public string? Password { get; }

    /// <exception cref="InvalidOperationException">
    /// The connection string is missing, one entry is not an absolute http(s) URL, or the entries carry different
    /// credentials.
    /// </exception>
    public static ElasticsearchNodes Parse(string? connectionString, string connectionStringName)
    {
        var entries = (connectionString ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0)
        {
            throw Invalid(connectionStringName);
        }

        var uris = new List<Uri>(entries.Length);
        string? userInfo = null;
        foreach (var entry in entries)
        {
            if (!Uri.TryCreate(entry, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw Invalid(connectionStringName);
            }

            if (uris.Count > 0 && !string.Equals(userInfo, uri.UserInfo, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Connection string 'ConnectionStrings:{connectionStringName}': every node URL must carry the same credentials.");
            }

            userInfo = uri.UserInfo;
            uris.Add(userInfo.Length == 0 ? uri : new UriBuilder(uri) { UserName = "", Password = "" }.Uri);
        }

        if (string.IsNullOrEmpty(userInfo))
        {
            return new ElasticsearchNodes(uris, null, null);
        }

        var separator = userInfo.IndexOf(':', StringComparison.Ordinal);
        var user = Uri.UnescapeDataString(separator < 0 ? userInfo : userInfo[..separator]);
        var password = separator < 0 ? string.Empty : Uri.UnescapeDataString(userInfo[(separator + 1)..]);
        return new ElasticsearchNodes(uris, user, password);
    }

    private static InvalidOperationException Invalid(string connectionStringName) => new(
        $"Connection string 'ConnectionStrings:{connectionStringName}' must be an absolute URL such as http://localhost:9200, " +
        "or several separated by commas.");
}
