using Bunit;
using Microsoft.AspNetCore.Components.Web;
using panialera.Components.Pages;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.UI;

public class InsightsAiPageTests : PageTest
{
    private async Task SellMany(int count, int? customerId = null)
    {
        var p = await T.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 100, cost: 80, price: 100);
        for (var i = 0; i < count; i++)
            await T.Sell(p, 1, customerId: customerId, date: DateTime.Now.AddDays(-i));
    }

    private async Task AsAdmin()
    {
        await LogIn("dueño", UserRole.Admin);
        var auth = this.AddAuthorization();
        auth.SetAuthorized("dueño");
        auth.SetRoles("Admin");
    }

    private void AsEmployee() => this.AddAuthorization().SetAuthorized("juana");

    private IRenderedComponent<InsightsAi> Open()
    {
        var cut = Render<InsightsAi>();
        cut.WaitForElement(".insights-section");
        return cut;
    }

    [Fact]
    public async Task Admin_Runs_SeesRecommendationsTrendsAndHistory()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        var cut = Open();
        Assert.Contains("Todavía no se hizo ningún análisis", cut.Find(".ai-history-empty").TextContent);

        await cut.Find(".ai-run").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Análisis listo", cut.Find(".ai-message").TextContent));
        Assert.Contains("Se venden sobre todo pañales", cut.Find(".ai-summary").TextContent);
        Assert.Equal(2, cut.FindAll(".ai-rec").Count);
        Assert.Contains("ai-priority-high", cut.FindAll(".ai-rec")[0].ClassName);
        Assert.Contains("Pedir 10 unidades", cut.FindAll(".ai-rec")[0].TextContent);
        Assert.Contains("Unidades por mes", cut.Find(".ai-trends-table").TextContent);
        Assert.Contains("costo $0", cut.Find(".ai-warnings").TextContent);
        Assert.Single(cut.FindAll(".ai-history-table tbody tr"));
        Assert.Contains("US$ 0.08", cut.Find(".ai-month-spend").TextContent);
    }

    [Fact]
    public async Task Admin_Feedback_IsSaved_AndShownAsSelected()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        await T.Ai.RunAsync(null, null);
        var cut = Open();

        await cut.FindAll(".ai-feedback-done")[0].ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("ai-fb-active", cut.FindAll(".ai-feedback-done")[0].ClassName));
        Assert.Equal("true", cut.FindAll(".ai-feedback-done")[0].GetAttribute("aria-pressed"));
        var saved = await T.Ai.LastSucceededAsync();
        Assert.Equal(AiFindingFeedback.Done, saved!.Findings.First(f => f.Kind == AiFindingKind.Recommendation).Feedback);
    }

    [Fact]
    public async Task ProviderError_ShowsTheMessage_AndTheFailedRun()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Throw = new AiException(AiErrorCode.InvalidKey, "La clave de la IA no es válida.");
        var cut = Open();

        await cut.Find(".ai-run").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("alert-danger", cut.Find(".ai-message").ClassName));
        Assert.Contains("La clave de la IA no es válida.", cut.Find(".ai-message").TextContent);
        Assert.Contains("La clave de la IA no es válida.", cut.Find(".ai-failed").TextContent);
        Assert.Contains("Error", cut.Find(".ai-history-table tbody tr").TextContent);
    }

    [Fact]
    public async Task FewSales_ShowsAWarning_NotAnError()
    {
        await AsAdmin();
        await SellMany(2);
        var cut = Open();

        await cut.Find(".ai-run").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("alert-warning", cut.Find(".ai-message").ClassName));
        Assert.Empty(T.AiClient.Requests);
    }

    [Fact]
    public async Task Employee_SeesResults_ButCannotRunOrGiveFeedback()
    {
        AsEmployee();
        await SellMany(AiAnalysisService.MinSales);
        await T.Ai.RunAsync(null, null);

        var cut = Open();

        Assert.Empty(cut.FindAll(".ai-run"));
        Assert.Empty(cut.FindAll(".ai-check"));
        Assert.Empty(cut.FindAll(".ai-feedback-done"));
        Assert.Equal(2, cut.FindAll(".ai-rec").Count);
        Assert.Equal(2, cut.FindAll(".ai-rec .ai-share").Count);
    }

    [Fact]
    public async Task Employee_SeesTheOpinionGiven_WithoutButtons()
    {
        AsEmployee();
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await T.Ai.RunAsync(null, null);
        await T.Ai.SetFeedbackAsync(analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation).Id, AiFindingFeedback.Useful);

        var cut = Open();

        var given = cut.Find(".ai-rec .ai-feedback-useful");
        Assert.Equal("span", given.TagName.ToLowerInvariant());
        Assert.Contains("Me sirvió", given.GetAttribute("title"));
        Assert.Empty(cut.FindAll("button.ai-fb"));
    }

    [Fact]
    public async Task Admin_MarksOnTheCard_ThenWritesWhatHappenedInTheFollowUp()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        await T.Ai.RunAsync(null, null);
        var cut = Open();
        Assert.Contains("Todavía no hay recomendaciones en seguimiento", cut.Find(".ai-followup-empty").TextContent);
        Assert.Empty(cut.FindAll(".ai-rec-followup-link"));

        // The AI's list only takes the opinion: the notes are written in the follow-up.
        await cut.FindAll(".ai-rec-toggle")[0].ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".ai-rec .ai-note-input"));
        await cut.FindAll(".ai-rec .ai-feedback-done")[0].ClickAsync(new MouseEventArgs());

        var row = Assert.Single(cut.FindAll(".ai-followup-row"));
        Assert.Contains("Reponer PAÑAL MARCA", row.TextContent);
        Assert.Contains("Ya la hice", row.TextContent);
        Assert.Equal("En Seguimiento", cut.Find(".ai-rec .ai-rec-followup-link span").TextContent);

        await row.ClickAsync(new MouseEventArgs());
        Assert.Contains("Qué hacer: Pedir 10 unidades esta semana.", cut.Find(".ai-followup-detail").TextContent);
        Assert.True(cut.Find(".ai-followup-detail .ai-note-add").HasAttribute("disabled"));
        cut.Find(".ai-followup-detail .ai-note-input").Input("Pedí 4 paquetes.");
        await cut.Find(".ai-followup-detail .ai-note-add").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal("Pedí 4 paquetes.", cut.Find(".ai-followup-detail .ai-note-text").TextContent));
        Assert.Contains("dueño", cut.Find(".ai-followup-detail .ai-note-meta").TextContent);
        Assert.True(string.IsNullOrEmpty(cut.Find(".ai-followup-detail .ai-note-input").GetAttribute("value")));
        Assert.Contains("Pedí 4 paquetes.", cut.Find(".ai-followup-row .ai-followup-note").TextContent);
        Assert.Equal("En Seguimiento · 1 nota", cut.Find(".ai-rec .ai-rec-followup-link span").TextContent);
        var stored = (await T.Ai.LastSucceededAsync())!.Findings.First(f => f.Title == "Reponer PAÑAL MARCA");
        Assert.Equal("Pedí 4 paquetes.", Assert.Single(stored.Notes).Text);
    }

    [Fact]
    public async Task Admin_ChangesTheOpinionInTheFollowUp_TheRowStays_AndTheCardFollows()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await T.Ai.RunAsync(null, null);
        var rec = analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation);
        await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Useful);
        var cut = Open();
        await cut.Find(".ai-followup-row").ClickAsync(new MouseEventArgs());

        await cut.Find(".ai-followup-detail .ai-feedback-notuseful").ClickAsync(new MouseEventArgs());

        Assert.Contains("No me sirvió", cut.Find(".ai-followup-row").TextContent);
        Assert.Contains("ai-fb-active", cut.Find($"#ai-rec-{rec.Id} .ai-feedback-notuseful").ClassName);
        Assert.Equal(AiFindingFeedback.NotUseful, (await T.Ai.GetAsync(analysis.Id))!.Findings.First(f => f.Id == rec.Id).Feedback);

        // Cleared, it keeps its place while the list is on screen; it is out of the follow-up.
        await cut.Find(".ai-followup-detail .ai-feedback-notuseful").ClickAsync(new MouseEventArgs());

        Assert.Single(cut.FindAll(".ai-followup-row"));
        Assert.Single(cut.FindAll(".ai-followup-detail"));
        Assert.Empty(cut.FindAll(".ai-rec-followup-link"));
        Assert.Empty(await T.Ai.FollowUpAsync());
    }

    [Fact]
    public async Task Admin_DeletesANote_OnlyAfterConfirming()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await T.Ai.RunAsync(null, null);
        await T.Ai.AddNoteAsync(analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation).Id, "Nota equivocada.");
        var cut = Open();
        await cut.Find(".ai-followup-row").ClickAsync(new MouseEventArgs());

        await cut.Find(".ai-note-delete").ClickAsync(new MouseEventArgs()); // "confirm" answers no
        Assert.Single(cut.FindAll(".ai-note"));

        JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        await cut.Find(".ai-note-delete").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ai-note")));
        Assert.Empty(cut.FindAll(".ai-rec-followup-link"));
        Assert.Empty(await T.Ai.FollowUpAsync());
    }

    [Fact]
    public async Task Employee_ReadsTheFollowUp_ButCannotChangeIt()
    {
        AsEmployee();
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await T.Ai.RunAsync(null, null);
        var rec = analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation);
        await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Done);
        await T.Ai.AddNoteAsync(rec.Id, "Pedí 4 paquetes.");
        var cut = Open();

        await cut.Find(".ai-recs-all").ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".ai-rec .ai-notes"));
        Assert.Equal("En Seguimiento · 1 nota", cut.Find(".ai-rec .ai-rec-followup-link span").TextContent);

        await cut.Find(".ai-followup-row").ClickAsync(new MouseEventArgs());

        Assert.Equal("Pedí 4 paquetes.", cut.Find(".ai-followup-detail .ai-note-text").TextContent);
        Assert.Empty(cut.FindAll(".ai-note-input"));
        Assert.Empty(cut.FindAll(".ai-note-delete"));
        Assert.Empty(cut.FindAll(".ai-followup-detail button.ai-fb"));
        Assert.Single(cut.FindAll(".ai-followup-detail span.ai-fb.ai-feedback-done"));
    }

    [Fact]
    public async Task FollowUp_LatestNewsFirst_Filters_AndLinksBothWaysWithTheAnalysis()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        var old = await T.Ai.RunAsync(null, null);
        var oldRec = old.Findings.First(f => f.Kind == AiFindingKind.Recommendation);
        await T.Ai.SetFeedbackAsync(oldRec.Id, AiFindingFeedback.Done);
        await T.Ai.AddNoteAsync(oldRec.Id, "Pedí 4 paquetes.");
        var latest = await T.Ai.RunAsync(null, null);
        var latestRec = latest.Findings.Where(f => f.Kind == AiFindingKind.Recommendation).OrderBy(f => f.Position).ElementAt(1);
        await T.Ai.SetFeedbackAsync(latestRec.Id, AiFindingFeedback.NotUseful);
        var cut = Open(); // on the latest analysis: the old one is still in the follow-up

        var rows = cut.FindAll(".ai-followup-row");
        Assert.Equal(2, rows.Count);
        Assert.Contains("No me sirvió", rows[0].TextContent);
        Assert.Contains("Ya la hice", rows[1].TextContent);
        Assert.Contains("Pedí 4 paquetes.", rows[1].TextContent);
        Assert.Empty(cut.FindAll($"#ai-rec-{oldRec.Id}"));

        await cut.Find(".ai-followup-filter-withnotes").ClickAsync(new MouseEventArgs());
        Assert.Contains("Con notas (1)", cut.Find(".ai-followup-filter-withnotes").TextContent);
        var row = Assert.Single(cut.FindAll(".ai-followup-row"));

        // A row opens in place, without leaving the analysis on screen.
        await row.ClickAsync(new MouseEventArgs());
        Assert.Equal("true", cut.Find($"#ai-fu-{oldRec.Id}").GetAttribute("aria-expanded"));
        Assert.Equal("Pedí 4 paquetes.", cut.Find(".ai-followup-detail .ai-note-text").TextContent);
        Assert.Empty(cut.FindAll($"#ai-rec-{oldRec.Id}"));

        await cut.Find(".ai-followup-show").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("ai-rec-open", cut.Find($"#ai-rec-{oldRec.Id}").ClassName));
        Assert.Equal($"ai-rec-{oldRec.Id}", JSInterop.VerifyInvoke("scrollToId").Arguments[0]);

        // And from the card back to its row, with every filter shown so it is not hidden.
        await cut.Find($"#ai-rec-{oldRec.Id} .ai-rec-followup-link").ClickAsync(new MouseEventArgs());

        Assert.Equal("true", cut.Find(".ai-followup-filter-all").GetAttribute("aria-pressed"));
        Assert.Equal(2, cut.FindAll(".ai-followup-row").Count);
        Assert.Equal("true", cut.Find($"#ai-fu-{oldRec.Id}").GetAttribute("aria-expanded"));
        Assert.Equal($"ai-fu-{oldRec.Id}", JSInterop.VerifyInvoke("scrollToId", calledTimes: 2)[1].Arguments[0]);
    }

    [Fact]
    public async Task NotConfigured_SaysWhatIsMissing_AndCannotRun()
    {
        Services.AddSingleton(T.NewAi(TestDb.AiTestSettings(TestDb.AiTestAccount with { ApiKey = null })));
        await AsAdmin();

        var cut = Open();

        Assert.Contains("AiProviders", cut.Find(".ai-not-configured").TextContent);
        Assert.True(cut.Find(".ai-run").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("#ai-model"));
        Assert.Equal(0, T.AiClient.Lists);
    }

    [Fact]
    public async Task TheProviderListsTheModels_TheAdminChoosesOne_WithItsPrice()
    {
        await AsAdmin();
        await SellMany(AiAnalysisService.MinSales);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("#ai-model option").Count));
        Assert.Contains("US$ 4 / 20", cut.FindAll("#ai-model option")[0].TextContent);
        Assert.Contains("sin precio", cut.FindAll("#ai-model option")[2].TextContent);
        Assert.Contains("Modelo de prueba", cut.Find(".ai-selected-model").TextContent);

        cut.Find("#ai-model").Change("Claude|modelo-barato");
        await cut.Find(".ai-run").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Análisis listo", cut.Find(".ai-message").TextContent));
        Assert.Equal("modelo-barato", Assert.Single(T.AiClient.Requests).Model);
        Assert.Contains("Modelo barato", cut.Find(".ai-selected-model").TextContent);
    }

    [Fact]
    public async Task ModelList_ThatCannotBeRead_SaysWhy_AndIsAskedAgainWithTheButton()
    {
        await AsAdmin();
        T.AiClient.ListThrows = new AiException(AiErrorCode.InvalidKey, "La clave no es válida.");
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("La clave no es válida.", cut.Find(".ai-models-problem").TextContent));

        T.AiClient.ListThrows = null;
        await cut.Find(".ai-models-refresh").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("#ai-model option").Count));
        Assert.Empty(cut.FindAll(".ai-models-problem"));
        Assert.Equal(2, T.AiClient.Lists);
    }

    [Fact]
    public async Task AccountOfAnUnknownProvider_IsShownAsNotUsable()
    {
        Services.AddSingleton(T.NewAi(TestDb.AiTestSettings(TestDb.AiTestAccount, TestDb.AiTestAccount with { Provider = "DeepSeek" })));
        await AsAdmin();

        var cut = Open();

        Assert.Contains("DeepSeek", cut.Find(".ai-unsupported").TextContent);
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("#ai-model option").Count));
    }

    [Fact]
    public async Task CheckConnection_ShowsTheResult()
    {
        await AsAdmin();
        var cut = Open();

        await cut.Find(".ai-check").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Conexión correcta", cut.Find(".ai-message").TextContent));
        Assert.Equal(1, T.AiClient.Checks);
    }

    [Fact]
    public async Task Preview_ShowsWhatIsSent_WithoutCustomerNames()
    {
        AsEmployee();
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta Gómez" })).customer!;
        await SellMany(3, marta.Id);
        var cut = Open();

        await cut.Find(".ai-preview").ClickAsync(new MouseEventArgs());

        var json = cut.WaitForElement(".ai-json").TextContent;
        Assert.Contains("\"customer\": \"C1\"", json);
        Assert.DoesNotContain("Marta", json);
        Assert.Empty(T.AiClient.Requests);
    }

    [Fact]
    public async Task Tabs_LinkBothScreens()
    {
        AsEmployee();
        var cut = Open();

        var tabs = cut.FindAll(".insights-tabs a");
        Assert.Equal(["insights", "insights/ia"], tabs.Select(t => t.GetAttribute("href")));
        Assert.Contains("active", tabs[1].ClassName);
    }
}

public class InsightsAiResultPageTests : PageTest
{
    // Baby diaper sales spread over three months, so the trends have something to draw.
    private async Task SellOverThreeMonths()
    {
        var p = await T.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 100, cost: 80, price: 100);
        for (var i = 0; i < AiAnalysisService.MinSales; i++)
            await T.Sell(p, 1, date: DateTime.Now.AddMonths(-(i % 3)).AddHours(-i));
    }

    private IRenderedComponent<InsightsAi> Open()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("dueño");
        auth.SetRoles("Admin");
        var cut = Render<InsightsAi>();
        cut.WaitForElement(".ai-result");
        return cut;
    }

    [Fact]
    public async Task Result_HasTiles_ChartOfTheFirstTrend_AndWhatToApplyAtTheEnd()
    {
        await SellOverThreeMonths();
        await T.Ai.RunAsync(null, null);

        var cut = Open();

        Assert.Equal("2", cut.Find(".ai-tile-recs .ai-tile-value").TextContent.Trim());
        Assert.Contains("1 alta", cut.Find(".ai-tile-recs").TextContent);
        Assert.Contains("▲ 1 sube", cut.Find(".ai-tile-trends").TextContent);
        Assert.Contains("■ 1 estable", cut.Find(".ai-tile-trends").TextContent);
        Assert.Equal("2", cut.Find(".ai-tile-apply .ai-tile-value").TextContent.Trim());

        Assert.Contains("Pañal bebé: Unidades vendidas", cut.Find(".ai-chart-title").TextContent);
        Assert.Equal(3, cut.FindAll(".ai-chart svg .trend-point").Count);
        Assert.Contains("ai-trend-selected", cut.FindAll(".ai-trend-row")[0].ClassName);
        var legend = Assert.Single(cut.FindAll(".ai-legend-item"));
        Assert.Equal("true", legend.GetAttribute("aria-pressed"));

        var apply = cut.FindAll(".ai-apply li").Select(li => li.TextContent).ToList();
        Assert.Equal(["Pedí 10 PAÑAL MARCA esta semana.", "Revisá el precio de las toallitas."], apply);
        Assert.NotNull(cut.Find(".ai-export-pdf"));
    }

    // Two trends with a series in different units (units and %) and one without.
    private const string TwoChartsAnswer = """
        {"summary":"Resumen.","recommendations":[],
         "trends":[
           {"subject":"Pañal bebé","metric":"Unidades por mes","direction":"Sube","confidence":"Media","evidence":"","chart":{"scope":"type","name":"Pañal bebé","metric":"units"}},
           {"subject":"Clientes","metric":"% con cliente","direction":"Estable","confidence":"Baja","evidence":"","chart":{"scope":"none","name":"","metric":"units"}},
           {"subject":"Margen","metric":"Margen","direction":"Baja","confidence":"Media","evidence":"","chart":{"scope":"total","name":"","metric":"marginPct"}}],
         "dataWarnings":[],"toApply":[]}
        """;

    [Fact]
    public async Task Legend_AddsAndRemovesLines_RightUnderTheChart()
    {
        await SellOverThreeMonths();
        T.AiClient.Response = FakeAiClient.Answer(TwoChartsAnswer);
        await T.Ai.RunAsync(null, null);
        var cut = Open();

        // Both lines start shown; with different units they are compared as an index.
        var items = cut.FindAll(".ai-legend-item");
        Assert.Equal(2, items.Count);
        Assert.Contains("2 tendencias", cut.Find(".ai-chart-title").TextContent);
        Assert.Contains("Cambio relativo", cut.Find(".ai-chart-note").TextContent);
        Assert.Equal(6, cut.FindAll(".ai-chart svg .trend-point").Count);

        await items[0].ClickAsync(new MouseEventArgs());

        Assert.Equal("false", cut.FindAll(".ai-legend-item")[0].GetAttribute("aria-pressed"));
        Assert.Contains("Margen", cut.Find(".ai-chart-title").TextContent);
        Assert.Equal(3, cut.FindAll(".ai-chart svg .trend-point").Count);
        Assert.DoesNotContain("ai-trend-selected", cut.FindAll(".ai-trend-row")[0].ClassName);

        await cut.FindAll(".ai-legend-item")[1].ClickAsync(new MouseEventArgs());

        Assert.Empty(cut.FindAll(".ai-chart svg"));
        Assert.Contains("Elegí abajo", cut.Find(".ai-chart-title").TextContent);

        // The table rows toggle too; a trend without a series does nothing.
        await cut.FindAll(".ai-trend-row")[1].ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".ai-chart svg"));
        await cut.FindAll(".ai-trend-row")[0].ClickAsync(new MouseEventArgs());
        Assert.Equal(3, cut.FindAll(".ai-chart svg .trend-point").Count);
        Assert.Equal("true", cut.FindAll(".ai-legend-item")[0].GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task Recommendation_FoldedShowsWhatToDo_OpenShowsTheDetail()
    {
        await SellOverThreeMonths();
        await T.Ai.RunAsync(null, null);
        var cut = Open();

        var first = cut.FindAll(".ai-rec")[0];
        Assert.Contains("Alta", first.QuerySelector(".ai-badge")!.TextContent);
        Assert.Equal("Reponer PAÑAL MARCA", first.QuerySelector(".ai-rec-title")!.TextContent);
        Assert.Equal("Pedir 10 unidades esta semana.", first.QuerySelector(".ai-rec-do")!.TextContent);
        Assert.DoesNotContain("Qué hacer", first.TextContent);
        Assert.DoesNotContain("Evidencia", first.TextContent);
        Assert.Equal(3, first.QuerySelectorAll("button.ai-fb").Length);
        Assert.All(first.QuerySelectorAll("button.ai-fb"), b => Assert.Equal("", b.TextContent.Trim()));

        await cut.FindAll(".ai-rec-toggle")[0].ClickAsync(new MouseEventArgs());

        first = cut.FindAll(".ai-rec")[0];
        Assert.Equal("true", first.QuerySelector(".ai-rec-toggle")!.GetAttribute("aria-expanded"));
        Assert.Contains("Evidencia: 12 unidades en 60 días", first.QuerySelector(".ai-rec-body")!.TextContent);
        Assert.Contains("Qué hacer: Pedir 10 unidades esta semana.", first.QuerySelector(".ai-rec-action")!.TextContent);
        Assert.Contains("Faltantes", first.QuerySelector(".ai-rec-head")!.TextContent);
        Assert.Null(first.QuerySelector(".ai-rec-do"));
        Assert.Equal(3, first.QuerySelectorAll("button.ai-fb").Length);
        Assert.Null(cut.FindAll(".ai-rec")[1].QuerySelector(".ai-rec-body"));

        await cut.Find(".ai-recs-all").ClickAsync(new MouseEventArgs());
        Assert.Equal(2, cut.FindAll(".ai-rec-body").Count);
        await cut.Find(".ai-recs-all").ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".ai-rec-body"));
    }

    [Fact]
    public async Task Recommendation_Share_HandsTheWholeRecommendationToWhatsApp_AndCopiesIt()
    {
        await SellOverThreeMonths();
        var analysis = await T.Ai.RunAsync(null, null);
        var cut = Open();

        await cut.FindAll(".ai-rec")[0].QuerySelector(".ai-share")!.ClickAsync(new MouseEventArgs());

        var link = Assert.Single(WhatsAppLinks);
        Assert.StartsWith("whatsapp://send?text=", link);
        var text = Uri.UnescapeDataString(link["whatsapp://send?text=".Length..]);
        var recommendation = analysis.Findings.Single(f => f.Title == "Reponer PAÑAL MARCA");
        Assert.Equal(AiRecommendationShare.Text(analysis, recommendation), text);
        Assert.StartsWith("Recomendación del análisis con IA – prioridad alta\nReponer PAÑAL MARCA\nFaltantes · PAÑAL MARCA", text);
        Assert.Contains("Evidencia: 12 unidades en 60 días, stock 1", text);
        Assert.Contains("Qué hacer: Pedir 10 unidades esta semana.", text);
        Assert.Equal(text, JSInterop.VerifyInvoke("navigator.clipboard.writeText").Arguments[0]);

        // Sharing does not open the card nor change the opinion.
        Assert.Empty(cut.FindAll(".ai-rec-body"));
        Assert.Empty(cut.FindAll(".ai-fb-active"));
    }

    [Fact]
    public async Task OlderAnalysis_WhatToApplyComesFromTheHighPriorityRecommendations()
    {
        await SellOverThreeMonths();
        T.AiClient.Response = FakeAiClient.Answer("""
            {"summary":"Resumen viejo.","recommendations":[
              {"category":"Faltantes","priority":"Alta","title":"Reponer","detail":"","evidence":"","action":"Pedir 10 unidades.","subject":""},
              {"category":"Otro","priority":"Baja","title":"Otra","detail":"","evidence":"","action":"Nada urgente.","subject":""}],
             "trends":[],"dataWarnings":[]}
            """);
        await T.Ai.RunAsync(null, null);

        var cut = Open();

        Assert.Equal(["Pedir 10 unidades."], cut.FindAll(".ai-apply li").Select(li => li.TextContent));
        Assert.Contains("prioridad Alta", cut.Find(".ai-apply").TextContent);
        Assert.Empty(cut.FindAll(".ai-chart"));
    }

    [Fact]
    public async Task FailedAnalysis_NoTilesNoPdf()
    {
        await SellOverThreeMonths();
        T.AiClient.Throw = new AiException(AiErrorCode.Overloaded, "Saturado.");
        await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        var cut = Open();

        Assert.NotNull(cut.Find(".ai-failed"));
        Assert.Empty(cut.FindAll(".ai-tiles"));
        Assert.Empty(cut.FindAll(".ai-export-pdf"));
    }
}

public class InsightsMonthsPageTests : PageTest
{
    [Fact]
    public async Task Numbers_ShowTheMonthByMonthTable()
    {
        // The table runs from the first sale to today, so the dates follow the calendar: last month
        // and this one (a fixed date added a row every new month).
        var thisMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var lastMonth = thisMonth.AddMonths(-1);
        var p = await T.NewProduct("PAÑAL MARCA", stock: 10, cost: 80, price: 100);
        await T.Sell(p, 1, date: lastMonth.AddDays(4).AddHours(10));
        await T.Sell(p, 2, date: DateTime.Today);

        var cut = Render<Insights>();
        cut.WaitForElement(".months-table");

        var rows = cut.FindAll(".months-table tbody tr");
        Assert.Equal(2, rows.Count);
        string[] names = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];
        Assert.StartsWith($"{names[lastMonth.Month - 1]} {lastMonth.Year}", rows[0].TextContent.Trim());
        Assert.Contains("active", cut.FindAll(".insights-tabs a")[0].ClassName);
    }
}
