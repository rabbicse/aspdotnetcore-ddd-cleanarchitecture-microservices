using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Analysis;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Elastic.Clients.Elasticsearch.Mapping;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// Settings, mappings and aliases of Screening's two indices. Only built-in analysis (no plugins): names are folded
/// (lower case, accents removed: <c>asciifolding</c>) for fuzzy matching, and get a <c>.prefix</c> subfield of edge
/// n-grams for search-as-you-type.
/// </summary>
internal static class IndexDefinitions
{
    /// <summary>Standard tokenizer, lower case, accents folded: "José O'Brien" → [jose, o'brien].</summary>
    public const string NameAnalyzer = "name_folding";

    /// <summary>Index-time analyzer of <c>.prefix</c>: folded edge n-grams of 2..20 letters.</summary>
    public const string PrefixAnalyzer = "name_prefix";

    private const string PrefixTokenizer = "name_edge_ngram";

    public static CreateIndexRequest Sanctions(string indexName, string alias, int numberOfReplicas) => new(indexName)
    {
        Settings = Settings(numberOfReplicas),
        Mappings = new TypeMapping
        {
            Dynamic = DynamicMapping.Strict,
            Properties = new Properties
            {
                { "id", new KeywordProperty() },
                { "fullName", NameField() },
                { "aliases", NameField() },
                { "normalisedName", new KeywordProperty { IgnoreAbove = 256 } },
                { "listSource", new KeywordProperty() },
                { "program", new KeywordProperty() },
                { "isActive", new BooleanProperty() },
                { "addedOnUtc", new DateProperty() },
                { "updatedOnUtc", new DateProperty() },
                { "removedOnUtc", new DateProperty() },
                { "version", new LongNumberProperty() },
            },
        },
        Aliases = new Dictionary<Name, Alias> { { alias, new Alias() } },
    };

    /// <summary>
    /// The checks index. <c>screenedName</c> (personal data) is indexed so operators can find a check by name, but
    /// excluded from <c>_source</c>: no search response can return it.
    /// </summary>
    public static CreateIndexRequest Checks(string indexName, string alias, int numberOfReplicas) => new(indexName)
    {
        Settings = Settings(numberOfReplicas),
        Mappings = new TypeMapping
        {
            Dynamic = DynamicMapping.Strict,
            Source = new SourceField { Excludes = ["screenedName"] },
            Properties = new Properties
            {
                { "id", new KeywordProperty() },
                { "kind", new KeywordProperty() },
                { "status", new KeywordProperty() },
                { "reasonCode", new KeywordProperty() },
                { "customerId", new KeywordProperty() },
                { "screenedName", NameField() },
                { "nameErasedOnUtc", new DateProperty() },
                { "transferId", new KeywordProperty() },
                { "senderCustomerId", new KeywordProperty() },
                { "recipientCustomerId", new KeywordProperty() },
                { "amount", new LongNumberProperty() },
                { "currency", new KeywordProperty() },
                { "requestedOnUtc", new DateProperty() },
                { "screenedOnUtc", new DateProperty() },
                { "matchedSanctionsEntryId", new KeywordProperty() },
                { "matchScore", new DoubleNumberProperty() },
            },
        },
        Aliases = new Dictionary<Name, Alias> { { alias, new Alias() } },
    };

    private static IndexSettings Settings(int numberOfReplicas) => new()
    {
        NumberOfShards = 1,
        NumberOfReplicas = numberOfReplicas,
        Analysis = new IndexSettingsAnalysis
        {
            Tokenizers = new Tokenizers
            {
                {
                    PrefixTokenizer,
                    new EdgeNGramTokenizer { MinGram = 2, MaxGram = 20, TokenChars = [TokenChar.Letter, TokenChar.Digit] }
                },
            },
            Analyzers = new Analyzers
            {
                { NameAnalyzer, new CustomAnalyzer { Tokenizer = "standard", Filter = ["lowercase", "asciifolding"] } },
                { PrefixAnalyzer, new CustomAnalyzer { Tokenizer = PrefixTokenizer, Filter = ["lowercase", "asciifolding"] } },
            },
        },
    };

    private static TextProperty NameField() => new()
    {
        Analyzer = NameAnalyzer,
        Fields = new Properties
        {
            { "prefix", new TextProperty { Analyzer = PrefixAnalyzer, SearchAnalyzer = NameAnalyzer } },
        },
    };
}
