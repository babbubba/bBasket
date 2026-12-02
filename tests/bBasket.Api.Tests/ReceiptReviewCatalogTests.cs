using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static bBasket.Api.Tests.ReceiptResolutionTests;

namespace bBasket.Api.Tests;

/// <summary>
/// X3: review of a draft (identity text, edits that do not invalidate the routing, propagation to equivalent rows, anomalies by
/// line), proposals from lines reaching the curator and being recognised on the next receipt, and the resolution-only recompute.
/// Everything is synthetic; the specialists are the scripted fixtures of the routing tests.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptReviewCatalogTests(IdentityDatabase factory)
{
    private const string Classified = "d0000000-0000-4000-8000-000000000001";

    // ---- B, C, D: what keeps and what discards the routing of a line ------------------------------------------------------

    [PostgresFact]
    public async Task A_price_correction_and_a_cleaned_description_keep_the_identity_and_a_product_change_discards_it()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Zero sintetica", classified: true);
        await world.AliasAsync($"COCA COLA ZERO {world.Tag}", product);
        var run = await world.RunAsync(Layout(world, new Item($"COCA COLA ZERO {world.Tag} 1,49 A", "1.49")));
        var shown = await ReadDraftAsync(world, run);
        var line = shown.GetProperty("lines")[0];
        Assert.Equal(product, line.GetProperty("productId").GetGuid());
        // The view separates the printed name from its tail and names the product from the catalog.
        Assert.Equal($"COCA COLA ZERO {world.Tag}", line.GetProperty("printedDescription").GetString());
        Assert.Equal(($"Zero sintetica {world.Tag}", "Catalog", false), (line.GetProperty("displayName").GetString(),
            line.GetProperty("nameSource").GetString(), line.GetProperty("descriptionEdited").GetBoolean()));
        var resolution = await world.ResolutionAsync(run);
        Assert.False(string.IsNullOrEmpty(resolution.GetProperty("lines")[0].GetProperty("identityHash").GetString()));

        // B: the owner corrects the price. Nothing about the product changes.
        var (status, view) = await SaveAsync(world, run, shown, new() { [0] = new() { ["lineAmount"] = "1.39", ["unitPrice"] = "1.39" } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(product, view.GetProperty("lines")[0].GetProperty("productId").GetGuid());
        Assert.False((await world.ResolutionAsync(run)).GetProperty("lines")[0].GetProperty("stale").GetBoolean());

        // C: the owner removes the price tail from the description. The same product text: still resolved, not stale.
        (status, view) = await SaveAsync(world, run, view, new() { [0] = new() { ["description"] = $"COCA COLA ZERO {world.Tag}" } });
        Assert.Equal(HttpStatusCode.OK, status);
        line = view.GetProperty("lines")[0];
        Assert.Equal(product, line.GetProperty("productId").GetGuid());
        Assert.True(line.GetProperty("descriptionEdited").GetBoolean());
        Assert.False((await world.ResolutionAsync(run)).GetProperty("lines")[0].GetProperty("stale").GetBoolean());

        // D: Zero becomes Light. The identity assigned for the old text and its suggestions are gone, and the new text is the name.
        (status, view) = await SaveAsync(world, run, view, new() { [0] = new() { ["description"] = $"COCA COLA LIGHT {world.Tag}" } });
        Assert.Equal(HttpStatusCode.OK, status);
        line = view.GetProperty("lines")[0];
        Assert.Equal(JsonValueKind.Null, line.GetProperty("productId").ValueKind);
        Assert.Equal(($"COCA COLA LIGHT {world.Tag}", "Manual"), (line.GetProperty("displayName").GetString(), line.GetProperty("nameSource").GetString()));
        var entry = (await world.ResolutionAsync(run)).GetProperty("lines")[0];
        Assert.True(entry.GetProperty("stale").GetBoolean());
        Assert.Equal("None", entry.GetProperty("provenance").GetString());
    }

    [PostgresFact]
    public async Task An_alias_written_with_the_legacy_text_is_still_found_when_the_cleaned_text_finds_nothing()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Panna sintetica", classified: true);
        // Written before line-text-v2: the VAT rate printed before the price was part of the alias text.
        await world.AliasAsync($"PANNA SINT {world.Tag} 22%", product);
        var legacy = await world.RunAsync(Layout(world, new Item($"PANNA SINT {world.Tag} 22% 1,29", "1.29")));
        Assert.Equal(product, (await world.LinesAsync(legacy))[0].ProductId);
        // An alias written with the cleaned text is found first.
        var other = await world.ProductAsync("Besciamella sintetica", classified: true);
        await world.AliasAsync($"BESCIAMELLA SINT {world.Tag}", other);
        var cleaned = await world.RunAsync(Layout(world, new Item($"BESCIAMELLA SINT {world.Tag} 22% 1,29", "1.29")));
        Assert.Equal(other, (await world.LinesAsync(cleaned))[0].ProductId);
        Assert.Equal(0, world.Script.ProductCalls);
    }

    // ---- E: anomalies by line ---------------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task Identical_unread_amounts_are_resolved_one_line_at_a_time_and_stay_resolved_after_a_refresh()
    {
        await using var world = await World.CreateAsync(factory);
        var text = $"ORZO SINT {world.Tag} *,**";
        var layout = ReceiptResolutionTests.Build(world.ChainName, null, null, null, new Item(text, "0.00"), new Item(text, "0.00"));
        layout = layout with
        {
            Lines = layout.Lines.Select(line => line with { LineAmount = null }).ToArray(), Warnings = ["LineAmountMissing"],
            Anomalies =
            [
                new ReceiptAnomaly(ReceiptAnomalyCodes.UnreadAmount, "Item", text, null, 0, 0, ["i0f0"], "MissingToken"),
                new ReceiptAnomaly(ReceiptAnomalyCodes.UnreadAmount, "Item", text, null, 0, 0, ["i1f0"], "MissingToken")
            ]
        };
        var run = await world.RunAsync(layout);
        var fragmentsBefore = (await world.ReadExtractionAsync(run)).GetProperty("fragments").GetArrayLength();

        var review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        var anomalies = review.GetProperty("anomalies").EnumerateArray().ToArray();
        Assert.Equal(2, anomalies.Length);
        // The new extraction links every unread amount to its own line and to the real fragments; the original text is kept.
        Assert.Equal(2, anomalies.Select(row => row.GetProperty("lineIdentityId").GetGuid()).Distinct().Count());
        Assert.All(anomalies, row => Assert.Equal(("Open", text, 1), (row.GetProperty("status").GetString(), row.GetProperty("rawText").GetString(),
            row.GetProperty("sourceFragmentIds").GetArrayLength())));
        Assert.Contains("LineAmountMissing", review.GetProperty("activeWarnings").EnumerateArray().Select(row => row.GetString()));

        var shown = await ReadDraftAsync(world, run);
        // First line corrected: one stays open, the warning is still active.
        var (status, view) = await SaveAsync(world, run, shown, new() { [0] = new() { ["lineAmount"] = "1.49" } });
        Assert.Equal(HttpStatusCode.OK, status);
        review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        Assert.Equal(["ResolvedManual", "Open"], review.GetProperty("anomalies").EnumerateArray().Select(row => row.GetProperty("status").GetString()!).ToArray());
        Assert.Contains("LineAmountMissing", review.GetProperty("activeWarnings").EnumerateArray().Select(row => row.GetString()));

        // Second line corrected: both resolved, the warning is no longer active but the historical list keeps it.
        (status, view) = await SaveAsync(world, run, view, new() { [1] = new() { ["lineAmount"] = "1.49" } });
        Assert.Equal(HttpStatusCode.OK, status);
        review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        Assert.All(review.GetProperty("anomalies").EnumerateArray(), row => Assert.Equal("ResolvedManual", row.GetProperty("status").GetString()));
        Assert.DoesNotContain("LineAmountMissing", review.GetProperty("activeWarnings").EnumerateArray().Select(row => row.GetString()));
        Assert.Contains("LineAmountMissing", review.GetProperty("warnings").EnumerateArray().Select(row => row.GetString()));
        Assert.Equal(fragmentsBefore, (await world.ReadExtractionAsync(run)).GetProperty("fragments").GetArrayLength());

        // An extraction stored before X3 has no line link: the k-th anomaly is the k-th identical line, resolved by its own amount.
        await RewriteReviewAsync(world, run, node =>
        {
            foreach (var anomaly in node["anomalies"]!.AsArray())
            {
                anomaly!.AsObject().Remove("lineIdentityId");
                anomaly.AsObject().Remove("sourceFragmentIds");
            }
        });
        review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        Assert.All(review.GetProperty("anomalies").EnumerateArray(), row => Assert.Equal("ResolvedManual", row.GetProperty("status").GetString()));
        // The owner clears the amount of the first one again: only that one is open (order, not amount, tells them apart).
        (status, view) = await SaveAsync(world, run, view, new() { [0] = new() { ["lineAmount"] = null } });
        Assert.Equal(HttpStatusCode.OK, status);
        review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        Assert.Equal(["Open", "ResolvedManual"], review.GetProperty("anomalies").EnumerateArray().Select(row => row.GetProperty("status").GetString()!).ToArray());
        // A line removed since the extraction makes the match ambiguous: never resolved by guessing.
        (status, _) = await SaveAsync(world, run, view, null, keep: [1]);
        Assert.Equal(HttpStatusCode.OK, status);
        review = (await world.ReadExtractionAsync(run)).GetProperty("review");
        Assert.All(review.GetProperty("anomalies").EnumerateArray(), row => Assert.Equal("NeedsVerification", row.GetProperty("status").GetString()));
    }

    // ---- F: propagation to equivalent rows --------------------------------------------------------------------------------

    [PostgresFact]
    public async Task An_edited_description_reaches_equivalent_rows_but_never_amounts_or_personalized_rows()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Barretta sintetica", classified: true);
        var other = await world.ProductAsync("Altra sintetica", classified: true);
        var item = (string price) => new Item($"BARRETTA {world.Tag} 33_LOW 10,0% {price}", price.Replace(',', '.'));
        var run = await world.RunAsync(ReceiptResolutionTests.Build(world.ChainName, null, null, null,
            item("1,49"), item("1,59"), item("1,69"), item("1,79"), item("1,89")));
        var lines = await world.LinesAsync(run);
        // Personalization of the 4th row (an older edit) and another verified product on the 3rd row.
        await using (var scope = world.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await db.ReceiptLineVersions.Where(row => row.Id == lines[3].Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ManualDescription, "Mia personalizzata"));
            await db.ReceiptLineVersions.Where(row => row.Id == lines[2].Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ProductId, other).SetProperty(row => row.ResolutionSource, ValueOrigin.Manual));
        }
        var shown = await ReadDraftAsync(world, run);
        var keys = shown.GetProperty("lines").EnumerateArray().Select(row => row.GetProperty("occurrenceKey").GetString()).ToArray();
        Assert.Single(keys.Distinct());
        Assert.NotNull(keys[0]);

        var (status, view) = await SaveAsync(world, run, shown, new()
        {
            [0] = new() { ["description"] = $"Barretta Protein {world.Tag} 33 Low", ["resolutionChange"] = true, ["productId"] = product }
        });
        Assert.Equal(HttpStatusCode.OK, status);
        var saved = view.GetProperty("lines").EnumerateArray().ToArray();
        var name = $"Barretta Protein {world.Tag} 33 Low";
        // Source and the untouched equivalent row: description and product.
        Assert.Equal((name, product), (saved[0].GetProperty("description").GetString(), saved[0].GetProperty("productId").GetGuid()));
        Assert.Equal((name, product), (saved[1].GetProperty("description").GetString(), saved[1].GetProperty("productId").GetGuid()));
        // Amounts, quantities and the printed text of every row stay their own.
        Assert.Equal(["1.49", "1.59", "1.69", "1.79", "1.89"], saved.Select(row => row.GetProperty("lineAmount").GetString()!).ToArray());
        Assert.Equal(shown.GetProperty("lines").EnumerateArray().Select(row => row.GetProperty("rawText").GetString()).ToArray(),
            saved.Select(row => row.GetProperty("rawText").GetString()).ToArray());
        // A row with another verified product, a personalized row: untouched.
        Assert.Equal(other, saved[2].GetProperty("productId").GetGuid());
        Assert.NotEqual(name, saved[2].GetProperty("description").GetString());
        Assert.Equal("Mia personalizzata", saved[3].GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, saved[3].GetProperty("productId").ValueKind);
        // The last equivalent row (no product, not personalized) follows too.
        Assert.Equal(name, saved[4].GetProperty("description").GetString());

        // Two sources of the same article with different texts: nothing propagates, the owner decides.
        var run2 = await world.RunAsync(ReceiptResolutionTests.Build(world.ChainName, null, null, null, item("1,49"), item("1,59"), item("1,69")));
        var shown2 = await ReadDraftAsync(world, run2);
        (status, view) = await SaveAsync(world, run2, shown2, new()
        {
            [0] = new() { ["description"] = "Prima lettura" }, [1] = new() { ["description"] = "Seconda lettura" }
        });
        Assert.Equal(HttpStatusCode.OK, status);
        var second = view.GetProperty("lines").EnumerateArray().Select(row => row.GetProperty("description").GetString()).ToArray();
        Assert.Equal(("Prima lettura", "Seconda lettura"), (second[0], second[1]));
        Assert.Contains("BARRETTA", second[2], StringComparison.Ordinal);
    }

    // ---- H, I, J: the proposal from a line, the curator, the next receipt ---------------------------------------------------

    [PostgresFact]
    public async Task A_proposal_from_an_extracted_line_is_saved_linked_reread_submitted_approved_and_recognises_the_next_receipt()
    {
        await using var world = await World.CreateAsync(factory);
        var storeCode = "ST" + world.Tag;
        await world.StoreAsync(storeCode, "Via Prova 7");
        var owner = new Session(world.Client, await IdentityHttpTests.GetCsrfAsync(world.Client));
        using var curatorHttp = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(curatorHttp, factory.AccountB);
        var curator = new Session(curatorHttp, await IdentityHttpTests.GetCsrfAsync(curatorHttp));
        await Decide(owner, "Catalog");
        await Decide(owner, "Alias");

        string Printed(string price) => $"BARRETTA PROTEIN {world.Tag} 33_LOW 10,0% {price}";
        var run = await world.RunAsync(ReceiptResolutionTests.Build(world.ChainName, storeCode, null, null,
            new Item(Printed("1,49"), "1.49"), new Item(Printed("1,59"), "1.59"), new Item($"ALTRO IGNOTO {world.Tag} 2,00", "2.00")));
        var shown = await ReadDraftAsync(world, run);
        var version = shown.GetProperty("draftVersion").GetInt64();
        var first = shown.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        var second = shown.GetProperty("lines")[1].GetProperty("lineIdentityId").GetGuid();
        var third = shown.GetProperty("lines")[2].GetProperty("lineIdentityId").GetGuid();
        Assert.NotEqual(JsonValueKind.Null, shown.GetProperty("header").GetProperty("storeId").ValueKind);

        // The suggestion keeps the owner's variant and merchandise product (a proposal is never a generic family name).
        var name = $"Barretta Protein {world.Tag} 33 Low";
        var suggestion = new { name, variant = "33 Low", merchandiseProductId = Guid.Parse(Classified) };
        var body = new { receiptId = run.ReceiptId, draftId = run.DraftId, lineIdentityId = first, expectedDraftVersion = version, suggestion };
        var key = Guid.NewGuid().ToString("N");
        using var created = await Send(owner, HttpMethod.Post, "/api/v1/catalog/proposals/from-line", body, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var from = await created.Content.ReadFromJsonAsync<JsonElement>();
        var bundle = from.GetProperty("bundle").GetProperty("id").GetGuid();
        var proposal = from.GetProperty("link").GetProperty("proposalId").GetGuid();
        Assert.Equal(["CommercialProduct", "GlobalReceiptAlias"],
            from.GetProperty("bundle").GetProperty("items").EnumerateArray().Select(row => row.GetProperty("type").GetString()!).Order().ToArray());
        Assert.Equal([second], from.GetProperty("link").GetProperty("equivalentLineIdentityIds").EnumerateArray().Select(row => row.GetGuid()).ToArray());
        Assert.Equal(version + 1, from.GetProperty("link").GetProperty("draftVersion").GetInt64());

        // The saved proposal carries the variant and the merchandise product; its alias is the printed name without any price or VAT.
        await using (var scope = world.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var rows = await db.CatalogProposals.AsNoTracking().Where(row => row.BundleId == bundle).ToArrayAsync();
            var productJson = rows.Single(row => row.TargetType == ProposalTargetType.CommercialProduct).PayloadJson;
            Assert.Contains("33 Low", productJson, StringComparison.Ordinal);
            Assert.Contains(Classified, productJson, StringComparison.OrdinalIgnoreCase);
            var aliasJson = rows.Single(row => row.TargetType == ProposalTargetType.GlobalReceiptAlias).PayloadJson;
            Assert.Contains($"BARRETTA PROTEIN {world.Tag} 33_LOW", aliasJson, StringComparison.Ordinal);
            Assert.DoesNotContain("1,49", aliasJson, StringComparison.Ordinal);
            Assert.DoesNotContain("10,0%", aliasJson, StringComparison.Ordinal);
        }

        // The owner's reads point each receipt-line proposal back to its receipt (list and single bundle).
        var listed = await owner.Http.GetFromJsonAsync<JsonElement>("/api/v1/catalog/proposals?limit=100");
        var listedItems = listed.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == bundle).GetProperty("items").EnumerateArray().ToArray();
        Assert.All(listedItems.Where(row => row.GetProperty("evidenceKind").GetString() == "ReceiptLine"),
            row => Assert.Equal(run.ReceiptId, row.GetProperty("evidenceReceiptId").GetGuid()));
        Assert.Contains(listedItems, row => row.GetProperty("evidenceKind").GetString() == "ReceiptLine");
        var single = await owner.Http.GetFromJsonAsync<JsonElement>($"/api/v1/catalog/proposal-bundles/{bundle}");
        Assert.Contains(single.GetProperty("items").EnumerateArray(), row =>
            row.TryGetProperty("evidenceReceiptId", out var receipt) && receipt.ValueKind == JsonValueKind.String && receipt.GetGuid() == run.ReceiptId);

        // The same key replays the answer without a second link (the version moved once); an old version is refused; a missing name is refused.
        using var replay = await Send(owner, HttpMethod.Post, "/api/v1/catalog/proposals/from-line", body, key);
        Assert.Equal(created.StatusCode, replay.StatusCode);
        Assert.Equal(bundle, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bundle").GetProperty("id").GetGuid());
        using var stale = await Send(owner, HttpMethod.Post, "/api/v1/catalog/proposals/from-line", body, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var nameless = await Send(owner, HttpMethod.Post, "/api/v1/catalog/proposals/from-line",
            new { receiptId = run.ReceiptId, draftId = run.DraftId, lineIdentityId = third, expectedDraftVersion = version + 1, suggestion = new { name = " " } },
            Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nameless.StatusCode);

        // Re-reading the draft: both equivalent rows show the proposal and its state, the third row is untouched.
        shown = await ReadDraftAsync(world, run);
        var rowsShown = shown.GetProperty("lines").EnumerateArray().ToArray();
        Assert.All(rowsShown.Take(2), row => Assert.Equal((proposal, bundle, "Draft"), (row.GetProperty("proposalId").GetGuid(),
            row.GetProperty("proposalBundleId").GetGuid(), row.GetProperty("proposalStatus").GetString())));
        Assert.Equal(JsonValueKind.Null, rowsShown[2].GetProperty("proposalId").ValueKind);
        // A repeated save of the unchanged lines keeps the link (the identity text did not change).
        var (saveStatus, saved) = await SaveAsync(world, run, shown, new() { [0] = new() { ["lineAmount"] = "1.45" } });
        Assert.Equal(HttpStatusCode.OK, saveStatus);
        Assert.All(saved.GetProperty("lines").EnumerateArray().Take(2), row => Assert.Equal(proposal, row.GetProperty("proposalId").GetGuid()));

        // Submitted, then approved by the curator: the open draft rows are linked to the canonical product automatically.
        using var submitted = await Send(owner, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var bundleVersion = (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64();
        Assert.Equal("Submitted", (await ReadDraftAsync(world, run)).GetProperty("lines")[0].GetProperty("proposalStatus").GetString());
        using var approved = await Send(curator, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = bundleVersion });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var canonical = (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mappings").EnumerateArray()
            .Single(row => row.GetProperty("type").GetString() == "CommercialProduct").GetProperty("canonicalId").GetGuid();
        shown = await ReadDraftAsync(world, run);
        rowsShown = shown.GetProperty("lines").EnumerateArray().ToArray();
        Assert.All(rowsShown.Take(2), row => Assert.Equal((canonical, "Approved"), (row.GetProperty("productId").GetGuid(), row.GetProperty("proposalStatus").GetString())));
        Assert.Equal(JsonValueKind.Null, rowsShown[2].GetProperty("productId").ValueKind);

        // J: a new receipt with the same printed name and another price is recognised by the verified alias: no resolver call.
        var calls = world.Script.ProductCalls;
        var next = await world.RunAsync(ReceiptResolutionTests.BuildOn("2026-12-01", world.ChainName, storeCode, null, null,
            new Item(Printed("1,99"), "1.99")));
        Assert.Equal(calls, world.Script.ProductCalls);
        var recognised = (await ReadDraftAsync(world, next)).GetProperty("lines")[0];
        Assert.Equal((canonical, "VerifiedAlias"), (recognised.GetProperty("productId").GetGuid(), recognised.GetProperty("resolutionSource").GetString()));
        Assert.Equal("Catalog", recognised.GetProperty("nameSource").GetString());
    }

    [PostgresFact]
    public async Task A_proposal_without_equivalent_rows_or_a_known_store_stays_on_its_line_and_has_no_alias()
    {
        await using var world = await World.CreateAsync(factory);
        var owner = new Session(world.Client, await IdentityHttpTests.GetCsrfAsync(world.Client));
        await Decide(owner, "Catalog");
        // The printed merchant matches no store: the proposal has no alias, and the other equal row is left alone on request.
        var run = await world.RunAsync(ReceiptResolutionTests.Build(world.ChainName, null, null, null,
            new Item($"MERCE RARA {world.Tag} 1,00", "1.00"), new Item($"MERCE RARA {world.Tag} 1,10", "1.10")));
        var shown = await ReadDraftAsync(world, run);
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("header").GetProperty("storeId").ValueKind);
        var first = shown.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        using var created = await Send(owner, HttpMethod.Post, "/api/v1/catalog/proposals/from-line", new
        {
            receiptId = run.ReceiptId, draftId = run.DraftId, lineIdentityId = first, expectedDraftVersion = shown.GetProperty("draftVersion").GetInt64(),
            suggestion = new { name = $"Merce rara {world.Tag}" }, includeEquivalent = false
        }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["CommercialProduct"], body.GetProperty("bundle").GetProperty("items").EnumerateArray().Select(row => row.GetProperty("type").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("link").GetProperty("equivalentLineIdentityIds").ValueKind);
        var lines = (await ReadDraftAsync(world, run)).GetProperty("lines").EnumerateArray().ToArray();
        Assert.NotEqual(JsonValueKind.Null, lines[0].GetProperty("proposalId").ValueKind);
        Assert.Equal(JsonValueKind.Null, lines[1].GetProperty("proposalId").ValueKind);
    }

    // ---- Recompute --------------------------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task Recompute_runs_only_the_resolution_keeps_the_draft_editable_and_stores_the_result_in_the_current_extraction()
    {
        await using var world = await World.CreateAsync(factory);
        var run = await world.RunAsync(ReceiptResolutionTests.Build(world.ChainName, null, null, null,
            new Item($"BARRETTA PROTEIN {world.Tag} 33_LOW 10,0% 1,49", "1.49"), new Item($"ZZ ALTRO {world.Tag} 2,00", "2.00")));
        Assert.Equal(1, world.Script.ProductCalls);
        var shown = await ReadDraftAsync(world, run);
        Assert.Equal(JsonValueKind.Null, (await world.ResolutionAsync(run)).GetProperty("lines")[0].GetProperty("proposal").ValueKind);
        var extractions = await ExtractionRowsAsync(world, run);

        // The specialist now proposes a readable name for the lines the owner asks for; the other line keeps its outcome.
        string? received = null;
        world.Script.Product = (input, _) =>
        {
            using var document = JsonDocument.Parse(input.Text);
            received = document.RootElement.GetProperty("lines")[0].GetProperty("text").GetString();
            return Task.FromResult(AiResult<AiProductResolution>.Success(new(input.AllowedSubjectIds!.Select(id =>
                new AiProductDecision(id, "NewProposal", null, null, "Barretta Protein 33 Low", null, null, ["text"], "nuovo", null, "33 Low")).ToArray())));
        };
        var firstLine = shown.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        var owner = new Session(world.Client, await IdentityHttpTests.GetCsrfAsync(world.Client));
        var version = shown.GetProperty("draftVersion").GetInt64();
        var url = world.DraftUrl(run) + "/resolution/recompute";
        var key = Guid.NewGuid().ToString("N");

        using var stale = await Send(owner, HttpMethod.Post, url, new { lineIdentityIds = new[] { firstLine } }, key, version - 1);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var unknown = await Send(owner, HttpMethod.Post, url, new { lineIdentityIds = new[] { Guid.NewGuid() } }, Guid.NewGuid().ToString("N"), version);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        using var accepted = await Send(owner, HttpMethod.Post, url, new { lineIdentityIds = new[] { firstLine } }, key, version);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var started = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        var jobId = started.GetProperty("jobId").GetGuid();
        Assert.Equal(version + 1, started.GetProperty("draftVersion").GetInt64());
        // The same request again is the same job (idempotent).
        using var replay = await Send(owner, HttpMethod.Post, url, new { lineIdentityIds = new[] { firstLine } }, key, version);
        Assert.Equal(jobId, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetGuid());

        var job = await WaitJobAsync(world, jobId);
        Assert.Equal((ProcessingJobStatus.Succeeded, ProcessingJobKind.Resolution), (job.Status, job.Kind));
        // One more provider call, for the one requested line; no extraction or transcription happened.
        Assert.Equal(2, world.Script.ProductCalls);
        Assert.Equal(extractions, await ExtractionRowsAsync(world, run));
        Assert.Equal($"BARRETTA PROTEIN {world.Tag} 33_LOW", received);

        var entries = (await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(("Barretta Protein 33 Low", "33 Low"), (entries[0].GetProperty("proposal").GetProperty("name").GetString(),
            entries[0].GetProperty("proposal").GetProperty("variantHint").GetString()));
        Assert.False(entries[0].GetProperty("stale").GetBoolean());
        // The line the owner did not ask for keeps its previous outcome.
        Assert.Equal(JsonValueKind.Null, entries[1].GetProperty("proposal").ValueKind);

        // The draft stayed editable: the next save with the draft's current version works, and the AI name is what the line shows.
        var current = await ReadDraftAsync(world, run);
        Assert.Equal(("Barretta Protein 33 Low", "Ai"), (current.GetProperty("lines")[0].GetProperty("displayName").GetString(),
            current.GetProperty("lines")[0].GetProperty("nameSource").GetString()));
        var (status, _) = await SaveAsync(world, run, current, new() { [1] = new() { ["lineAmount"] = "2.05" } });
        Assert.Equal(HttpStatusCode.OK, status);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    private sealed record Session(HttpClient Http, string Token);

    private static AiReceiptWireExtraction Layout(World world, params Item[] items)
        => ReceiptResolutionTests.Build(world.ChainName, null, null, null, items);

    private static async Task<JsonElement> ReadDraftAsync(World world, Run run)
        => await world.Client.GetFromJsonAsync<JsonElement>(world.DraftUrl(run));

    /// <summary>
    /// Saves the draft the way the editor does: every line is sent back as shown, with the given changes per line position. <c>keep</c>
    /// sends only the lines at those positions (the others are removed).
    /// </summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(World world, Run run, JsonElement draft,
        Dictionary<int, Dictionary<string, object?>>? changes, int[]? keep = null)
    {
        var lines = draft.GetProperty("lines").EnumerateArray().ToArray();
        var rows = new List<Dictionary<string, object?>>();
        for (var index = 0; index < lines.Length; index++)
        {
            if (keep is not null && !keep.Contains(index)) continue;
            var line = lines[index];
            var row = new Dictionary<string, object?>
            {
                ["lineIdentityId"] = line.GetProperty("lineIdentityId").GetGuid(), ["description"] = line.GetProperty("description").GetString(),
                ["kind"] = line.GetProperty("kind").GetString(), ["quantity"] = line.GetProperty("quantity").GetString(),
                ["saleUnit"] = line.GetProperty("saleUnit").GetString(), ["unitPrice"] = line.GetProperty("unitPrice").GetString(),
                ["lineAmount"] = line.GetProperty("lineAmount").GetString()
            };
            if (changes is not null && changes.TryGetValue(index, out var change))
                foreach (var pair in change) row[pair.Key] = pair.Value;
            rows.Add(row);
        }
        using var request = new HttpRequestMessage(HttpMethod.Patch, world.DraftUrl(run)) { Content = JsonContent.Create(new { lines = rows }) };
        request.Headers.Add("X-CSRF-TOKEN", await IdentityHttpTests.GetCsrfAsync(world.Client));
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.Add("If-Match", $"\"{draft.GetProperty("draftVersion").GetInt64()}\"");
        using var response = await world.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task<HttpResponseMessage> Send(Session session, HttpMethod method, string url, object payload, string? key = null, long? version = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", session.Token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (version is { } value) request.Headers.Add("If-Match", $"\"{value}\"");
        return await session.Http.SendAsync(request);
    }

    private static async Task Decide(Session session, string type)
    {
        using var response = await Send(session, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task RewriteReviewAsync(World world, Run run, Action<JsonNode> change)
    {
        await using var scope = world.Scope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var row = await db.ReceiptDraftExtractions.SingleAsync(item => item.DraftId == run.DraftId);
        var node = JsonNode.Parse(row.ReviewJson)!;
        change(node);
        row.ReviewJson = node.ToJsonString();
        await db.SaveChangesAsync();
    }

    private static async Task<int> ExtractionRowsAsync(World world, Run run)
    {
        await using var scope = world.Scope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ReceiptDraftExtractions.CountAsync(item => item.DraftId == run.DraftId);
    }

    private static async Task<ProcessingJob> WaitJobAsync(World world, Guid jobId)
    {
        await using var scope = world.Scope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == jobId, deadline.Token);
            if (job.Status is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled) return job;
            await Task.Delay(75, deadline.Token);
        }
    }
}
