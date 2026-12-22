using Elastic.Transport;
using Screening.Search.Elasticsearch.Infrastructure;

namespace Screening.Infrastructure.UnitTests;

/// <summary>
/// <c>ConnectionStrings:Elasticsearch</c>: one URL keeps a single-node client, several (the ha overlay's three nodes)
/// give a pool that fails over; credentials in the user-info become basic authentication on every node.
/// </summary>
public class ElasticsearchClientTests
{
    private const string Name = "Elasticsearch";

    [Fact]
    public void One_url_gives_a_single_node_client()
    {
        var client = Screening.Search.Elasticsearch.Infrastructure.DependencyInjection.CreateClient(ElasticsearchNodes.Parse("http://localhost:19200", Name), new SearchOptions());

        var pool = Assert.IsType<SingleNodePool>(client.ElasticsearchClientSettings.NodePool);
        Assert.Equal(new Uri("http://localhost:19200"), Assert.Single(pool.Nodes).Uri);
    }

    [Fact]
    public void Several_urls_give_a_pool_over_every_node()
    {
        var nodes = ElasticsearchNodes.Parse(" http://elasticsearch:9200, http://elasticsearch-2:9200 ,http://elasticsearch-3:9200,", Name);

        var client = Screening.Search.Elasticsearch.Infrastructure.DependencyInjection.CreateClient(nodes, new SearchOptions());

        var pool = Assert.IsType<StaticNodePool>(client.ElasticsearchClientSettings.NodePool);
        Assert.Equal(
            ["elasticsearch", "elasticsearch-2", "elasticsearch-3"],
            pool.Nodes.Select(node => node.Uri.Host).Order().ToArray());
    }

    [Fact]
    public void Credentials_are_taken_out_of_every_url()
    {
        var nodes = ElasticsearchNodes.Parse("https://screening:p%40ss@es-1:9200,https://screening:p%40ss@es-2:9200", Name);

        Assert.Equal("screening", nodes.UserName);
        Assert.Equal("p@ss", nodes.Password);
        Assert.All(nodes.Uris, uri => Assert.Empty(uri.UserInfo));
        Assert.DoesNotContain("p@ss", nodes.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    [InlineData("localhost:9200")]
    [InlineData("http://es-1:9200,not a url")]
    [InlineData("ftp://es-1:9200")]
    public void A_missing_or_invalid_url_fails_naming_the_setting(string? connectionString)
    {
        var error = Assert.Throws<InvalidOperationException>(() => ElasticsearchNodes.Parse(connectionString, Name));

        Assert.Contains("ConnectionStrings:Elasticsearch", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Both_indices_are_created_with_the_configured_replicas(int replicas)
    {
        var sanctions = Screening.Search.Elasticsearch.Infrastructure.Index.IndexDefinitions.Sanctions("s-v1", "s", replicas);
        var checks = Screening.Search.Elasticsearch.Infrastructure.Index.IndexDefinitions.Checks("c-v1", "c", replicas);

        Assert.Equal(replicas, sanctions.Settings!.NumberOfReplicas!.Value1);
        Assert.Equal(replicas, checks.Settings!.NumberOfReplicas!.Value1);
    }

    [Fact]
    public void Nodes_with_different_credentials_are_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ElasticsearchNodes.Parse("http://a:1@es-1:9200,http://b:2@es-2:9200", Name));

        Assert.Contains("same credentials", error.Message, StringComparison.Ordinal);
    }
}
