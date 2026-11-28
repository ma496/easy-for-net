using Backend.Features.Localization.Endpoints.Localization;

namespace Backend.Tests.Features.Localization.Endpoints.Localization;

/// <summary>
/// Tests for <see cref="ResourceChangesEndpoint"/> under the Testing host, whose resource store is the
/// embedded one that never changes: the stream is a development aid only, so here it is not served.
/// </summary>
public class ResourceChangesTests(App app) : AppTestsBase(app)
{
    [Fact]
    public async Task Answers_Not_Found_Without_A_Reloading_Store()
    {
        var (response, _) = await Client.GETAsync<ResourceChangesEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the embedded store never changes, so there is no change stream to serve - and the literal route, " +
            "not resources/{culture} answering for a culture named 'changes', is what answered");
    }

    [Fact]
    public async Task Answers_Not_Found_To_A_Signed_In_Caller_Too()
    {
        await SetAuthTokenAsync();

        var (response, _) = await Client.GETAsync<ResourceChangesEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
