using System.Net;
using System.Net.Http.Json;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class PageTests(BookingApp app) : IClassFixture<BookingApp>
{
    private const string Route = "/v1/studio/page";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task So_o_que_foi_publicado_aparece_e_nenhuma_cor_estranha_entra()
    {
        var (client, _) = await OnboardingTests.NewStudioAsync(app);
        var slug = $"pagina-{Guid.NewGuid():N}"[..20];
        (await client.PutAsJsonAsync("/v1/studio/onboarding", new { step = 7, data = OnboardingTests.Complete(slug) }, Ct))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/v1/studio/onboarding/submit", new { confirmed = true }, Ct)).EnsureSuccessStatusCode();
        var visitor = app.CreateClient();
        async Task<PublicStudio> Public() => (await visitor.GetFromJsonAsync<PublicStudio>($"/v1/public/{slug}", Ct))!;

        var page = await Public();
        Assert.Equal("texto", page.Page!.Cover);
        Assert.Contains("Sinal de 30% para reservar.", page.Policies!);
        Assert.Equal(18, page.MinimumAge);

        var draft = PageEndpoints.Default with { Cover = "dividida", Sections = [.. PageEndpoints.Default.Sections.Reverse()] };
        var bad = await client.PutAsJsonAsync(Route, draft with { Colors = new("red;}", "#ffffff", "#000000") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var short_ = await client.PutAsJsonAsync(Route, draft with { Sections = [draft.Sections[0]] }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, short_.StatusCode);

        (await client.PutAsJsonAsync(Route, draft, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("texto", (await Public()).Page!.Cover);

        (await client.PostAsync($"{Route}/publish", null, Ct)).EnsureSuccessStatusCode();
        var published = (await Public()).Page!;
        Assert.Equal(("dividida", "contato"), (published.Cover, published.Sections[0].Id));

        var (other, _) = await OnboardingTests.NewStudioAsync(app);
        Assert.Equal("texto", (await other.GetFromJsonAsync<PageState>(Route, Ct))!.Draft.Cover);
    }
}
