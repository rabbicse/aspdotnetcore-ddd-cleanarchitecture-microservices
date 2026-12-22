using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Analysis;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Elastic.Clients.Elasticsearch.Mapping;

namespace KYC.Search.Elasticsearch.Infrastructure.Index;

/// <summary>Settings, mapping and alias of the versioned customer index.</summary>
internal static class CustomerIndexDefinition
{
    /// <summary>Index-time analyzer of the <c>.autocomplete</c> subfields: lowercased edge n-grams (2..20 characters).</summary>
    public const string AutocompleteAnalyzer = "autocomplete";

    private const string AutocompleteTokenizer = "autocomplete_edge_ngram";

    public static CreateIndexRequest Create(string indexName, string alias, int numberOfReplicas) => new(indexName)
    {
        Settings = new IndexSettings
        {
            NumberOfShards = 1,
            NumberOfReplicas = numberOfReplicas,
            Analysis = new IndexSettingsAnalysis
            {
                Tokenizers = new Tokenizers
                {
                    {
                        AutocompleteTokenizer,
                        new EdgeNGramTokenizer
                        {
                            MinGram = 2,
                            MaxGram = 20,
                            TokenChars = [TokenChar.Letter, TokenChar.Digit]
                        }
                    }
                },
                Analyzers = new Analyzers
                {
                    {
                        AutocompleteAnalyzer,
                        new CustomAnalyzer { Tokenizer = AutocompleteTokenizer, Filter = ["lowercase", "asciifolding"] }
                    }
                }
            }
        },
        Mappings = new TypeMapping
        {
            // Unknown fields are rejected, not indexed: nothing reaches the index without being mapped here first.
            Dynamic = DynamicMapping.Strict,
            Properties = new Properties
            {
                { "id", new KeywordProperty() },
                { "firstName", NameField() },
                { "lastName", NameField() },
                { "fullName", NameField() },
                { "status", new KeywordProperty() },
                { "city", new KeywordProperty { IgnoreAbove = 256 } },
                { "country", new KeywordProperty { IgnoreAbove = 256 } },
                { "updatedOn", new DateProperty() }
            }
        },
        Aliases = new Dictionary<Name, Alias> { { alias, new Alias() } }
    };

    /// <summary>A name: full-text (standard analyzer), plus <c>.autocomplete</c> (prefixes) and <c>.keyword</c> (exact, sorting).</summary>
    private static TextProperty NameField() => new()
    {
        Fields = new Properties
        {
            {
                "autocomplete",
                new TextProperty { Analyzer = AutocompleteAnalyzer, SearchAnalyzer = "standard" }
            },
            { "keyword", new KeywordProperty { IgnoreAbove = 256 } }
        }
    };
}
