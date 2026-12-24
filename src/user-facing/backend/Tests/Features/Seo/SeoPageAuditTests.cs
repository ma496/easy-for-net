using Backend.Features.Audit.Core;
using Backend.Features.Seo.Core.Entities;
using Backend.Features.Seo.Endpoints.Pages;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Seo;

/// <summary>
/// Tests that an SEO page is recorded under its path, a long one cut to the log's column.
/// </summary>
public class SeoPageAuditTests(App app) : SeoTestsBase(app)
{
    [Fact]
    public async Task Creating_And_Deleting_A_Page_Is_Recorded()
    {
        var path = NewPath(new string('p', 260));
        var page = await CreatePageAsync(new SeoPageCreateRequest { Path = path, Title = "Pricing", Priority = 0.5m });
        var admin = await AdminClientAsync();

        var (response, _) = await admin.DELETEAsync<SeoPageDeleteEndpoint, SeoPageDeleteRequest, SeoPageDeleteResponse>(new() { Id = page.Id });

        response.IsSuccessStatusCode.Should().BeTrue();
        var entries = await DbContext.AuditLogs
            .AsNoTracking()
            .Where(entry => entry.EntityType == nameof(SeoPage) && entry.EntityId == page.Id.ToString())
            .OrderBy(entry => entry.CreatedAt)
            .ToListAsync(TestContext.Current.CancellationToken);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Deleted);
        entries.Should().OnlyContain(entry => entry.EntityName == path.Substring(0, AuditConstants.EntityNameMaxLength));
        FieldsOf(entries[0])["path"].New!.GetValue<string>().Should().Be(path, "the value itself is kept whole");
        FieldsOf(entries[0])["priority"].New!.GetValue<decimal>().Should().Be(0.5m);
        FieldsOf(entries[1])["title"].Old!.GetValue<string>().Should().Be("Pricing");
    }

    [Fact]
    public async Task A_Page_For_One_Language_Says_Which_However_Long_Its_Path()
    {
        var shortPath = NewPath();
        var longPath = NewPath(new string('p', 260));

        var shortPage = await CreatePageAsync(new SeoPageCreateRequest { Path = shortPath, Culture = "en", Title = "Pricing" });
        var longPage = await CreatePageAsync(new SeoPageCreateRequest { Path = longPath, Culture = "en", Title = "Pricing" });

        (await EntriesOfAsync<SeoPage>(DbContext, shortPage.Id)).Should().ContainSingle()
            .Which.EntityName.Should().Be($"{shortPath} | en");
        (await EntriesOfAsync<SeoPage>(DbContext, longPage.Id)).Should().ContainSingle()
            .Which.EntityName.Should().Be($"{longPath[..(AuditConstants.EntityNameMaxLength - 5)]} | en");
    }
}
