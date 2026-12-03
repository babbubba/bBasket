using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Classification;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Resolution;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// T25: routing of the extracted draft (store, exact lookups, ProductResolver, MerchandiseClassifier) inside the receipt job.
/// Fake specialists with call counters sit below the real ProductResolver/MerchandiseClassifier; the extraction is the
/// fixture extractor. Everything is synthetic.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptResolutionTests(IdentityDatabase factory)
{
    private const string Classified = "d0000000-0000-4000-8000-000000000001";

    [PostgresFact]
    public async Task Known_verified_alias_with_a_classified_product_sets_the_identity_and_calls_no_specialist()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        var format = await world.FormatAsync(product, 400m, "g");
        await world.AliasAsync($"PELATI SINT {world.Tag}", product, format);

        var run = await world.RunAsync(Layout(world.ChainName, new Item($"PELATI SINT {world.Tag} 1,29", "1.29")));

        var line = Assert.Single(await world.LinesAsync(run));
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, format, ValueOrigin.VerifiedAlias), Identity(line));
        Assert.Equal(400m, line.FormatNetQuantity);
        Assert.Equal((0, 0), (world.Script.ProductCalls, world.Script.MerchandiseCalls));
        var resolution = await world.ResolutionAsync(run);
        Assert.Equal("Complete", resolution.GetProperty("status").GetString());
        var entry = Assert.Single(resolution.GetProperty("lines").EnumerateArray());
        Assert.Equal(("VerifiedAlias", "VerifiedAlias", "VerifiedAlias"),
            (entry.GetProperty("kind").GetString(), entry.GetProperty("provenance").GetString(), entry.GetProperty("formatSource").GetString()));
        Assert.False(entry.GetProperty("needsReview").GetBoolean());
        var calls = resolution.GetProperty("calls");
        Assert.Equal((1, 1, 0, 0, 0, 0), (calls.GetProperty("matchedLines").GetInt32(), calls.GetProperty("knownClassifiedSkipped").GetInt32(),
            calls.GetProperty("resolverLines").GetInt32(), calls.GetProperty("resolverCalls").GetInt32(),
            calls.GetProperty("classifierItems").GetInt32(), calls.GetProperty("classifierCalls").GetInt32()));
        // Only the two extraction calls were charged, against a budget that already holds the resolution reserve (2 + 2 + 4).
        var job = await world.JobAsync(run);
        Assert.Equal((10, 2, ProcessingJobStatus.Succeeded), (job.CallBudget, job.CallsUsed, job.Status));
        Assert.Equal(ReceiptDraftStatus.NeedsReview, (await world.DraftAsync(run)).Status);
    }

    [PostgresFact]
    public async Task Known_alias_with_an_unclassified_product_calls_only_the_classifier()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Fusilli sintetici", classified: false);
        await world.AliasAsync($"FUSILLI SINT {world.Tag}", product);
        world.Script.Merchandise = (input, _) => Task.FromResult(AiResult<AiMerchandiseClassification>.Success(new(
            input.AllowedSubjectIds!.Select(id => new AiMerchandiseDecision(id, "Propose", null, "Pasta secca sintetica", null, "famiglia")).ToArray())));

        var run = await world.RunAsync(Layout(world.ChainName, new Item($"FUSILLI SINT {world.Tag} 1,10", "1.10")));

        var line = Assert.Single(await world.LinesAsync(run));
        Assert.Equal<(Guid?, ValueOrigin)>((product, ValueOrigin.VerifiedAlias), (line.ProductId, line.ResolutionSource));
        Assert.Equal((0, 1), (world.Script.ProductCalls, world.Script.MerchandiseCalls));
        var resolution = await world.ResolutionAsync(run);
        var entry = Assert.Single(resolution.GetProperty("lines").EnumerateArray());
        // A merchandise family is a suggestion for the owner: the product stays as the verified alias made it.
        Assert.Equal(("Propose", "AiProposal"), (entry.GetProperty("merchandise").GetProperty("decision").GetString(),
            entry.GetProperty("merchandise").GetProperty("provenance").GetString()));
        Assert.Equal(1, resolution.GetProperty("calls").GetProperty("classifierCalls").GetInt32());
        Assert.Equal(3, (await world.JobAsync(run)).CallsUsed);
    }

    [PostgresFact]
    public async Task Unknown_lines_are_resolved_in_one_deduplicated_batch_and_only_become_suggestions()
    {
        await using var world = await World.CreateAsync(factory);
        var rice = await world.ProductAsync("Riso chicco sint", classified: true);
        world.Script.Product = (input, _) =>
        {
            using var document = JsonDocument.Parse(input.Text);
            var decisions = document.RootElement.GetProperty("lines").EnumerateArray().Select(row =>
            {
                var id = row.GetProperty("lineId").GetString()!;
                if (!row.GetProperty("text").GetString()!.Contains("RISO", StringComparison.OrdinalIgnoreCase))
                    return new AiProductDecision(id, "NewProposal", null, null, "Prodotto sintetico", null, null, ["text"], "nuovo", null);
                var candidate = row.GetProperty("products").EnumerateArray().Select(item => item.GetString()!.Split('|')[1]).First();
                return new AiProductDecision(id, "Candidate", candidate, null, null, null, null, ["text", "candidate"], "simile", null);
            }).ToArray();
            return Task.FromResult(AiResult<AiProductResolution>.Success(new(decisions)));
        };
        world.Script.Merchandise = (input, _) => Task.FromResult(AiResult<AiMerchandiseClassification>.Success(new(
            input.AllowedSubjectIds!.Select(id => new AiMerchandiseDecision(id, "Propose", null, "Famiglia sintetica", null, "famiglia")).ToArray())));

        var run = await world.RunAsync(Layout(world.ChainName,
            new Item($"RISO CHICCO SINT {world.Tag} 2,10", "2.10"),
            new Item($"ZZQQ IGNOTO {world.Tag} 3,00", "3.00"),
            new Item($"ZZQQ IGNOTO {world.Tag} 3,00", "3.00")));

        // One resolver call for the two distinct texts (the repeated line is not sent twice), one classifier call for the proposal.
        Assert.Equal(1, world.Script.ProductCalls);
        Assert.Equal([2], world.Script.ProductBatches.ToArray());
        Assert.Equal(1, world.Script.MerchandiseCalls);
        Assert.Equal([1], world.Script.MerchandiseBatches.ToArray());
        var lines = await world.LinesAsync(run);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.Equal<(Guid?, Guid?, ValueOrigin)>((null, null, ValueOrigin.Unknown), Identity(line)));
        var resolution = await world.ResolutionAsync(run);
        var entries = resolution.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal("Candidates", entries[0].GetProperty("kind").GetString());
        var suggestion = entries[0].GetProperty("suggestion");
        Assert.Equal((rice, "ProductResolver", "AiProposal"), (suggestion.GetProperty("productId").GetGuid(),
            suggestion.GetProperty("source").GetString(), suggestion.GetProperty("provenance").GetString()));
        foreach (var entry in entries.Skip(1))
        {
            Assert.Equal("Prodotto sintetico", entry.GetProperty("proposal").GetProperty("name").GetString());
            Assert.Equal("Propose", entry.GetProperty("merchandise").GetProperty("decision").GetString());
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("productId").ValueKind);
        }
        Assert.All(entries, entry => Assert.True(entry.GetProperty("needsReview").GetBoolean()));
        var calls = resolution.GetProperty("calls");
        Assert.Equal((2, 1, 1, 1), (calls.GetProperty("resolverLines").GetInt32(), calls.GetProperty("resolverCalls").GetInt32(),
            calls.GetProperty("classifierItems").GetInt32(), calls.GetProperty("classifierCalls").GetInt32()));
        Assert.Equal(4, (await world.JobAsync(run)).CallsUsed);
    }

    [PostgresFact]
    public async Task A_verified_format_is_reused_without_a_printed_weight_and_a_different_printed_weight_goes_to_review()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        var format = await world.FormatAsync(product, 400m, "g");
        await world.AliasAsync($"PELATI SINT {world.Tag}", product, format);

        var run = await world.RunAsync(Layout(world.ChainName,
            new Item($"PELATI SINT {world.Tag} 1,29", "1.29"), new Item($"PELATI SINT {world.Tag} 380G 2,58", "2.58")));

        var lines = await world.LinesAsync(run);
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, format, ValueOrigin.VerifiedAlias), Identity(lines[0]));
        // The 380 g is printed: the verified product is kept, the format is withheld and never replaced by a new SKU.
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, null, ValueOrigin.VerifiedAlias), Identity(lines[1]));
        var entries = (await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray().ToArray();
        Assert.False(entries[0].GetProperty("needsReview").GetBoolean());
        Assert.True(entries[1].GetProperty("needsReview").GetBoolean());
        Assert.Contains("FormatEvidenceConflict", entries[1].GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal((0, 0), (world.Script.ProductCalls, world.Script.MerchandiseCalls));
    }

    [PostgresFact]
    public async Task An_ambiguous_alias_never_matches_and_calls_no_specialist()
    {
        await using var world = await World.CreateAsync(factory);
        var first = await world.ProductAsync("Primo ambiguo", classified: true);
        var second = await world.ProductAsync("Secondo ambiguo", classified: true);
        await world.AliasAsync($"PELATI AMB {world.Tag}", first);
        await world.AliasAsync($"PELATI AMB {world.Tag}", second, printedCode: "K1");

        var run = await world.RunAsync(Layout(world.ChainName, new Item([$"PELATI AMB {world.Tag}", "COD K1 1,29"], "1.29", "K1")));

        var line = Assert.Single(await world.LinesAsync(run));
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((null, null, ValueOrigin.Unknown), Identity(line));
        var entry = Assert.Single((await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray());
        Assert.Equal("Ambiguous", entry.GetProperty("kind").GetString());
        Assert.True(entry.GetProperty("needsReview").GetBoolean());
        Assert.Contains("AliasCollision", entry.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(2, entry.GetProperty("candidates").GetArrayLength());
        Assert.Equal((0, 0), (world.Script.ProductCalls, world.Script.MerchandiseCalls));
    }

    [PostgresFact]
    public async Task A_rejected_model_item_keeps_its_reason_code_in_the_persisted_resolver_state()
    {
        await using var world = await World.CreateAsync(factory);
        // The model names a product reference the request never offered: the line stays unresolved and says why.
        world.Script.Product = (input, _) => Task.FromResult(AiResult<AiProductResolution>.Success(new(input.AllowedSubjectIds!.Select(id =>
            new AiProductDecision(id, "Candidate", "P99", null, null, null, null, ["text"], "inventato", null)).ToArray())));
        var run = await world.RunAsync(Layout(world.ChainName, new Item($"IGNOTO REJ {world.Tag} 1,00", "1.00")));

        var entry = Assert.Single((await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray());
        Assert.Equal("Unknown:InvalidCandidate", entry.GetProperty("resolverState").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("suggestion").ValueKind);
        Assert.True(entry.GetProperty("needsReview").GetBoolean());
        Assert.Null(Assert.Single(await world.LinesAsync(run)).ProductId);
    }

    [PostgresFact]
    public async Task Provider_errors_leave_lines_unresolved_for_review_and_never_fail_the_job()
    {
        await using var world = await World.CreateAsync(factory);
        world.Script.Product = (_, _) => Task.FromResult(AiResult<AiProductResolution>.Fail(new AiFailure(AiFailureCode.Timeout, true)));
        var run = await world.RunAsync(Layout(world.ChainName, new Item($"SCONOSCIUTO {world.Tag} 1,00", "1.00")));

        Assert.Equal(1, world.Script.ProductCalls);
        var job = await world.JobAsync(run);
        Assert.Equal((ProcessingJobStatus.Succeeded, (ProcessingError?)null), (job.Status, job.LastError));
        Assert.Equal(ReceiptDraftStatus.NeedsReview, (await world.DraftAsync(run)).Status);
        Assert.Null(Assert.Single(await world.LinesAsync(run)).ProductId);
        var resolution = await world.ResolutionAsync(run);
        Assert.Equal("Partial", resolution.GetProperty("status").GetString());
        var entry = Assert.Single(resolution.GetProperty("lines").EnumerateArray());
        Assert.Equal("Failed:Timeout", entry.GetProperty("resolverState").GetString());
        Assert.Contains("ResolverFailed", entry.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));
        Assert.True(entry.GetProperty("needsReview").GetBoolean());

        // An exception thrown by the specialist runner is contained the same way.
        world.Script.Product = (_, _) => throw new InvalidOperationException("synthetic outage");
        var again = await world.RunAsync(Layout(world.ChainName, new Item($"ALTRO IGNOTO {world.Tag} 1,00", "1.00")));
        Assert.Equal(ProcessingJobStatus.Succeeded, (await world.JobAsync(again)).Status);
        Assert.Equal("Failed:ProviderFailure", Assert.Single((await world.ResolutionAsync(again)).GetProperty("lines").EnumerateArray())
            .GetProperty("resolverState").GetString());
    }

    [PostgresFact]
    public async Task An_exhausted_budget_ends_in_a_partial_outcome_with_review_reasons()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        await world.AliasAsync($"PELATI SINT {world.Tag}", product);

        // The extraction spends the whole fixed budget (10): nothing is left for the specialists.
        world.Charges = 10;
        var run = await world.RunAsync(Layout(world.ChainName,
            new Item($"PELATI SINT {world.Tag} 1,29", "1.29"), new Item($"QQVV IGNOTO {world.Tag} 1,00", "1.00")));

        var job = await world.JobAsync(run);
        Assert.Equal((10, 10, ProcessingJobStatus.Succeeded, (ProcessingError?)null), (job.CallBudget, job.CallsUsed, job.Status, job.LastError));
        Assert.Equal(0, world.Script.ProductCalls);
        var lines = await world.LinesAsync(run);
        // The deterministic lookup needs no call and still applies; the untouched line stays unresolved.
        Assert.Equal(ValueOrigin.VerifiedAlias, lines[0].ResolutionSource);
        Assert.Null(lines[1].ProductId);
        var view = await world.ReadExtractionAsync(run);
        var resolution = view.GetProperty("review").GetProperty("resolution");
        Assert.Equal("Partial", resolution.GetProperty("status").GetString());
        Assert.Contains("ResolutionBudgetExhausted", resolution.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));
        var entries = resolution.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal("BudgetExhausted", entries[1].GetProperty("resolverState").GetString());
        Assert.True(entries[1].GetProperty("needsReview").GetBoolean());
        Assert.Contains(view.GetProperty("review").GetProperty("warnings").EnumerateArray(), item => item.GetString() == "ResolutionPartial");
        Assert.Equal(ReceiptDraftStatus.NeedsReview, (await world.DraftAsync(run)).Status);
    }

    [PostgresFact]
    public async Task A_partially_affordable_batch_sends_what_the_budget_pays_for_and_flags_the_rest()
    {
        await using var world = await World.CreateAsync(factory);
        // One resolver call is left (10 - 9): it carries one batch (10 lines by default), the other 11 distinct texts are flagged.
        world.Charges = 9;
        var items = Enumerable.Range(0, 21).Select(index => new Item($"ART{index:00} IGNOTO {world.Tag} 1,00", "1.00")).ToArray();
        var run = await world.RunAsync(Layout(world.ChainName, items));

        Assert.Equal([ProductResolverOptions.DefaultBatchSize], world.Script.ProductBatches.ToArray());
        var job = await world.JobAsync(run);
        Assert.Equal((10, 10, ProcessingJobStatus.Succeeded), (job.CallBudget, job.CallsUsed, job.Status));
        var resolution = await world.ResolutionAsync(run);
        Assert.Equal("Partial", resolution.GetProperty("status").GetString());
        var entries = resolution.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(10, entries.Count(entry => entry.GetProperty("resolverState").GetString() == "Unknown"));
        Assert.Equal(11, entries.Count(entry => entry.GetProperty("resolverState").GetString() == "BudgetExhausted"));
        Assert.Equal("BudgetExhausted", entries[20].GetProperty("resolverState").GetString());
        Assert.Equal((10, 1), (resolution.GetProperty("calls").GetProperty("resolverLines").GetInt32(),
            resolution.GetProperty("calls").GetProperty("resolverCalls").GetInt32()));
    }

    [PostgresFact]
    public async Task Recovery_after_the_extraction_checkpoint_repeats_no_call_and_a_stale_draft_rejects_the_late_result()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        await world.AliasAsync($"PELATI SINT {world.Tag}", product);
        var storeId = await world.StoreAsync("ST" + world.Tag, "Via Prova 3");
        var extractions = 0;
        factory.Services.GetRequiredService<ReceiptExtractionFixtures>().Set(world.Owner.WorkspaceId!.Value, (_, _) =>
        {
            Interlocked.Increment(ref extractions);
            throw new InvalidOperationException("The extraction checkpoint must be reused.");
        });
        var layout = Build(world.ChainName, "ST" + world.Tag, null, null,
            new Item($"PELATI SINT {world.Tag} 1,29", "1.29"), new Item($"MAI VISTO {world.Tag} 1,00", "1.00"));
        await using var scope = world.Scope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var jobs = scope.ServiceProvider.GetRequiredService<ProcessingJobStore>();
        var execution = await CreateRunningJobAsync(scope, world.Owner);

        // First commit of the pipeline: the extraction checkpoint.
        var observation = new ReceiptSegmentObservation(new ReceiptSegmentGeometry(0, 0, 100, 0, 100, 1),
            ReceiptExtractionWireMapper.ToCheckpoint(layout), null);
        Assert.True(await jobs.ApplyExtractionAsync(execution, new ReceiptExtractionOutput([observation], true), default));

        // A crash now is recovered by running the pipeline again: it goes straight to the routing step, twice, with one specialist call in all.
        var stage = scope.ServiceProvider.GetRequiredService<IReceiptProcessingStage>();
        var first = await stage.ExecuteAsync(execution, default);
        var second = await stage.ExecuteAsync(execution, default);
        Assert.Equal(0, extractions);
        Assert.Equal(1, world.Script.ProductCalls);
        Assert.Equal(ProcessingOutcome.Succeeded, first.Outcome);
        Assert.Equal("Complete", first.Resolution!.Status);
        Assert.Equal(ResolutionStatus.Complete, second.Resolution!.Status);
        Assert.Equal(storeId, first.Resolution.Store.StoreId);
        Assert.Equal(1, second.Resolution.Calls.ResolverCalls);

        // The user changed the draft meanwhile: the late result is rejected and neither the store nor a product is applied.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE personal.receipt_drafts SET version = version + 1 WHERE id = {execution.DraftId} AND workspace_id = {execution.WorkspaceId}");
        Assert.False(await jobs.CompleteAsync(execution, first, default));
        var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == execution.JobId);
        Assert.Equal((ProcessingJobStatus.Cancelled, (ProcessingError?)ProcessingError.TargetChanged), (job.Status, job.LastError));
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == execution.DraftId);
        Assert.Null(draft.StoreId);
        Assert.All(await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == execution.DraftId).ToArrayAsync(),
            line => Assert.Equal<(Guid?, ValueOrigin)>((null, ValueOrigin.Unknown), (line.ProductId, line.ResolutionSource)));
        var review = await db.ReceiptDraftExtractions.AsNoTracking().Where(row => row.JobId == execution.JobId).Select(row => row.ReviewJson).SingleAsync();
        Assert.Equal(ResolutionStatus.InProgress, JsonSerializer.Deserialize<ReceiptReviewDetails>(review, JsonSerializerOptions.Web)!.Resolution!.Status);
        factory.Services.GetRequiredService<ReceiptExtractionFixtures>().Remove(world.Owner.WorkspaceId!.Value);
    }

    [PostgresFact]
    public async Task A_verified_store_code_in_the_chain_sets_the_store_and_a_vat_number_alone_never_does()
    {
        await using var world = await World.CreateAsync(factory);
        var code = "PV" + world.Tag[..6];
        var byCode = await world.StoreAsync(code, "Via Codice 1");
        var other = await world.StoreAsync("ALT" + world.Tag[..6], "Via Altra 9");

        var matched = await world.RunAsync(Build(world.ChainName, code, null, null, new Item($"VOCE {world.Tag} 1,00", "1.00")));
        var draft = await world.DraftAsync(matched);
        Assert.Equal(byCode, draft.StoreId);
        var store = (await world.ResolutionAsync(matched)).GetProperty("store");
        Assert.Equal(("Matched", byCode), (store.GetProperty("kind").GetString(), store.GetProperty("storeId").GetGuid()));

        // The printed VAT belongs to a legal entity that operates the stores: it identifies the company, not a store.
        var vat = "0" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();
        var legal = await world.LegalEntityAsync(vat);
        await world.StoreAsync("LE" + world.Tag[..6], "Via Societa 2", legal);
        var vatOnly = await world.RunAsync(Build(world.ChainName, null, null, vat, new Item($"VOCE {world.Tag} 1,00", "1.00")));
        Assert.Equal(vat, (await world.DraftAsync(vatOnly)).MerchantVatNumber);
        Assert.Null((await world.DraftAsync(vatOnly)).StoreId);
        var unresolved = (await world.ResolutionAsync(vatOnly)).GetProperty("store");
        Assert.Equal("Unresolved", unresolved.GetProperty("kind").GetString());
        Assert.Empty(unresolved.GetProperty("candidates").EnumerateArray());

        // An unknown chain name never yields a store, whatever else is printed.
        var unknown = await world.RunAsync(Build("Insegna sconosciuta " + world.Tag, code, null, null, new Item($"VOCE {world.Tag} 1,00", "1.00")));
        Assert.Null((await world.DraftAsync(unknown)).StoreId);
        Assert.Equal("Unresolved", (await world.ResolutionAsync(unknown)).GetProperty("store").GetProperty("kind").GetString());

        // A unique exact address of the chain assigns; an address shared by two stores only offers candidates.
        var shared = "Via Comune 7";
        var one = await world.StoreAsync("C1" + world.Tag[..6], shared);
        var two = await world.StoreAsync("C2" + world.Tag[..6], shared);
        var ambiguous = await world.RunAsync(Build(world.ChainName, null, "VIA COMUNE 7", null, new Item($"VOCE {world.Tag} 1,00", "1.00")));
        Assert.Null((await world.DraftAsync(ambiguous)).StoreId);
        var candidates = (await world.ResolutionAsync(ambiguous)).GetProperty("store");
        Assert.Equal("Candidates", candidates.GetProperty("kind").GetString());
        Assert.Equal(new[] { one, two }.Order(), candidates.GetProperty("candidates").EnumerateArray().Select(item => item.GetProperty("storeId").GetGuid()).Order());
        var byAddress = await world.RunAsync(Build(world.ChainName, null, "VIA ALTRA 9", null, new Item($"VOCE {world.Tag} 1,00", "1.00")));
        Assert.Equal(other, (await world.DraftAsync(byAddress)).StoreId);
    }

    [PostgresFact]
    public async Task A_verified_chain_alias_and_store_resolve_every_later_receipt_without_any_specialist_call()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        await world.AliasAsync($"PELATI SINT {world.Tag}", product);
        var code = "PV" + world.Tag[..6];
        var store = await world.StoreAsync(code, "Via Insegna 4");
        var banner = $"Ins Alias {world.Tag}";
        await world.AddChainAliasAsync(banner);

        // The printed banner is only known through the verified alias; the printed code and the verified alias answer the rest.
        foreach (var attempt in new[] { 1, 2 })
        {
            var run = await world.RunAsync(Build(banner, code, null, null, new Item($"PELATI SINT {world.Tag} 1,29", "1.29")));
            Assert.Equal(store, (await world.DraftAsync(run)).StoreId);
            var resolved = (await world.ResolutionAsync(run)).GetProperty("store");
            Assert.Equal(("Matched", world.ChainId, store), (resolved.GetProperty("kind").GetString(), resolved.GetProperty("chainId").GetGuid(),
                resolved.GetProperty("storeId").GetGuid()));
            Assert.Equal(product, Assert.Single(await world.LinesAsync(run)).ProductId);
            Assert.Equal((0, 0), (world.Script.ProductCalls, world.Script.MerchandiseCalls));
        }
    }

    [PostgresFact]
    public async Task Editing_a_line_discards_its_alias_identity_and_suggestions_in_the_review()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        await world.AliasAsync($"PELATI SINT {world.Tag}", product);
        var run = await world.RunAsync(Layout(world.ChainName, new Item($"PELATI SINT {world.Tag} 1,29", "1.29"),
            new Item($"ALTRO TESTO {world.Tag} 2,00", "2.00")));

        var shown = await world.Client.GetFromJsonAsync<JsonElement>(world.DraftUrl(run));
        var lines = shown.GetProperty("lines").EnumerateArray().ToArray();
        // The editor sends every line back as shown: nothing changed, the identity stays.
        using (var same = await world.PatchLinesAsync(run, shown, lines.Select((line, index) => (line, (string?)null)).ToArray()))
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(product, (await world.LinesAsync(run))[0].ProductId);
        Assert.False((await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray().First().GetProperty("stale").GetBoolean());

        // Changing the description of the first line invalidates what was computed for the old text.
        var afterSame = await world.Client.GetFromJsonAsync<JsonElement>(world.DraftUrl(run));
        using (var edited = await world.PatchLinesAsync(run, afterSame,
                   afterSame.GetProperty("lines").EnumerateArray().Select((line, index) => (line, index == 0 ? "Altro prodotto" : null)).ToArray()))
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var after = await world.LinesAsync(run);
        Assert.Equal<(Guid?, ValueOrigin)>((null, ValueOrigin.Unknown), (after[0].ProductId, after[0].ResolutionSource));
        var entries = (await world.ResolutionAsync(run)).GetProperty("lines").EnumerateArray().ToArray();
        Assert.True(entries[0].GetProperty("stale").GetBoolean());
        Assert.Equal(JsonValueKind.Null, entries[0].GetProperty("productId").ValueKind);
        Assert.Equal("None", entries[0].GetProperty("provenance").GetString());
        Assert.False(entries[1].GetProperty("stale").GetBoolean());
    }

    [PostgresFact]
    public async Task The_owner_sets_and_clears_a_manual_product_and_format_on_a_draft_line_with_checks()
    {
        await using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", classified: true);
        var format = await world.FormatAsync(product, 400, "g");
        var other = await world.ProductAsync("Altro sintetico", classified: true);
        var otherFormat = await world.FormatAsync(other, 500, "g");
        var run = await world.RunAsync(Layout(world.ChainName, new Item($"VOCE IGNOTA {world.Tag} 1,29", "1.29")));

        async Task<(HttpStatusCode, JsonElement)> Send(Func<JsonElement, object> change)
        {
            var shown = await world.Client.GetFromJsonAsync<JsonElement>(world.DraftUrl(run));
            using var response = await world.PatchRawAsync(run, shown, change(shown.GetProperty("lines").EnumerateArray().First()));
            var text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }
        object Row(JsonElement line, object? extra) => new
        {
            lineIdentityId = line.GetProperty("lineIdentityId").GetGuid(), description = line.GetProperty("description").GetString(),
            kind = line.GetProperty("kind").GetString(), quantity = line.GetProperty("quantity").GetString(),
            saleUnit = line.GetProperty("saleUnit").GetString(), unitPrice = line.GetProperty("unitPrice").GetString(),
            lineAmount = line.GetProperty("lineAmount").GetString(), extra
        };
        object Pick(JsonElement line, Guid? productId, Guid? formatId) => new
        {
            lineIdentityId = line.GetProperty("lineIdentityId").GetGuid(), description = line.GetProperty("description").GetString(),
            kind = line.GetProperty("kind").GetString(), quantity = line.GetProperty("quantity").GetString(),
            saleUnit = line.GetProperty("saleUnit").GetString(), unitPrice = line.GetProperty("unitPrice").GetString(),
            lineAmount = line.GetProperty("lineAmount").GetString(), resolutionChange = true, productId, formatId
        };

        // A format of another product, and a product without ResolutionChange, are refused: nothing changes.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(line => Pick(line, product, otherFormat))).Item1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(line => Pick(line, null, format))).Item1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await Send(line => Pick(line, Guid.NewGuid(), null))).Item1);
        Assert.Null((await world.LinesAsync(run))[0].ProductId);

        var (status, view) = await Send(line => Pick(line, product, format));
        Assert.Equal(HttpStatusCode.OK, status);
        var shownLine = view.GetProperty("lines").EnumerateArray().First();
        Assert.Equal(product, shownLine.GetProperty("productId").GetGuid());
        Assert.Equal(format, shownLine.GetProperty("formatId").GetGuid());
        Assert.Equal("Manual", shownLine.GetProperty("resolutionSource").GetString());
        var stored = (await world.LinesAsync(run))[0];
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, format, ValueOrigin.Manual), Identity(stored));

        // A plain save without the flag keeps the manual choice, even when the description is edited.
        Assert.Equal(HttpStatusCode.OK, (await Send(line => Row(line, null))).Item1);
        Assert.Equal(product, (await world.LinesAsync(run))[0].ProductId);

        Assert.Equal(HttpStatusCode.OK, (await Send(line => Pick(line, null, null))).Item1);
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((null, null, ValueOrigin.Unknown), Identity((await world.LinesAsync(run))[0]));
    }

    [Fact]
    public void The_store_key_matches_the_catalog_key_used_when_chains_and_stores_are_written()
    {
        // One name key for the resolver and the catalog writes (Domain), the API wrapper only adds input validation.
        Assert.Equal("CAFFE ROMA 1", bBasket.Domain.Catalog.RetailerNormalizer.NameKey("  Caffè  Roma, 1 "));
        Assert.Null(bBasket.Domain.Catalog.RetailerNormalizer.NameKey("  "));
        Assert.Equal("VIA ROMA 10 A", bBasket.Domain.Catalog.RetailerNormalizer.NameKey("Via Roma 10/A"));
    }

    // ---------------------------------------------------------------- helpers

    internal sealed record Item(string[] Fragments, string Amount, string? Code = null)
    {
        public Item(string text, string amount) : this([text], amount) { }
    }

    private static (Guid?, Guid?, ValueOrigin) Identity(ReceiptLineVersion line) => (line.ProductId, line.FormatId, line.ResolutionSource);

    private static AiReceiptWireExtraction Layout(string chainName, params Item[] items) => Build(chainName, null, null, null, items);

    /// <summary>Printed merchant block (chain, optional address, store code and VAT) followed by one fragment group per item.</summary>
    internal static AiReceiptWireExtraction Build(string chainName, string? code, string? address, string? vat, params Item[] items)
        => BuildOn("2026-11-30", chainName, code, address, vat, items);

    internal static AiReceiptWireExtraction BuildOn(string date, string chainName, string? code, string? address, string? vat, params Item[] items)
    {
        var order = 0;
        var fragments = new List<AiReceiptWireFragment>
        {
            Fragment("a", order++, chainName.ToUpperInvariant()), Fragment("b", order++, address ?? "VIA PROVA 1"),
            Fragment("k", order++, code is null ? "PUNTO VENDITA" : $"PUNTO VENDITA {code}"),
            Fragment("v", order++, vat is null ? "P.IVA" : $"P.IVA {vat}"), Fragment("c", order++, $"{date[8..]}-{date[5..7]}-{date[2..4]} S01")
        };
        var lines = new List<AiReceiptWireLine>();
        for (var index = 0; index < items.Length; index++)
        {
            var ids = items[index].Fragments.Select((text, part) =>
            {
                var id = $"i{index}f{part}";
                fragments.Add(Fragment(id, order++, text));
                return id;
            }).ToArray();
            lines.Add(new AiReceiptWireLine(index + 1, items[index].Fragments[0], "Product", null, "Unknown", null, null, "Unknown",
                items[index].Amount, null, items[index].Code, 0, ids));
        }
        fragments.Add(Fragment("h", order, "TOTALE 9,99 EUR"));
        var merchant = new AiReceiptWireMerchant(chainName.ToUpperInvariant(), null, vat, address, code, ["a", "b", "k", "v"]);
        var document = new AiReceiptWireDocument(date, null, null, "S01", "EUR", "9.99", null, new("c", "h", "c"));
        return new AiReceiptWireExtraction(merchant, document, new AiReceiptCoverage([0], false), fragments, lines, [], [], []);
    }

    internal static AiReceiptWireFragment Fragment(string id, int order, string text) => new(id, 0, "p0-s0", order, text, null);

    /// <summary>Same running-job preparation as the budget store tests: a Processing draft with a Running job.</summary>
    private static async Task<ProcessingExecution> CreateRunningJobAsync(AsyncServiceScope scope, IdentityDatabase.TestAccount actor)
    {
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var workspace = scope.ServiceProvider.GetRequiredService<WorkspaceScope>();
        var profiles = scope.ServiceProvider.GetRequiredService<AiConfigurationStore>();
        var jobs = scope.ServiceProvider.GetRequiredService<ProcessingJobStore>();
        using var scheduling = new ServiceCollection().AddLogging().AddQuartz().BuildServiceProvider();
        var dispatcher = new ProcessingJobDispatcher(scheduling.GetRequiredService<ISchedulerFactory>(), jobs,
            NullLogger<ProcessingJobDispatcher>.Instance);
        var queue = new ReceiptProcessingQueue(db, workspace, dispatcher, jobs, TimeProvider.System, profiles);
        var now = DateTimeOffset.UtcNow;
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = actor.WorkspaceId!.Value, CreatedAt = now };
        var draft = new ReceiptDraft
        {
            Id = Guid.NewGuid(), ReceiptId = receipt.Id, WorkspaceId = receipt.WorkspaceId, Status = ReceiptDraftStatus.Processing,
            CreatedAt = now, UpdatedAt = now
        };
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        db.ReceiptDrafts.Add(draft);
        await db.SaveChangesAsync();
        receipt.WorkingDraftId = draft.Id;
        var jobId = await queue.AddAsync(draft, actor.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        var deadline = now.AddMinutes(10);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE processing.jobs SET status = 'Running', checkpoint = 'Started', execution_generation = 1,
                next_attempt_at = NULL, deadline_at = {deadline}, call_budget = 8
            WHERE id = {jobId} AND workspace_id = {actor.WorkspaceId}
            """);
        var pinned = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == jobId).Select(row => row.ConfigurationVersion).SingleAsync();
        return new ProcessingExecution(jobId, receipt.WorkspaceId, draft.Id, 1, 1, 0, deadline, pinned, ProcessingCheckpoint.Started, 8);
    }

    internal sealed record Run(Guid ReceiptId, Guid DraftId, Guid JobId);

    internal sealed class World : IAsyncDisposable
    {
        private readonly IdentityDatabase factory;
        private readonly HttpClient curator;
        private readonly string curatorToken;
        private readonly string token;

        private World(IdentityDatabase factory, IdentityDatabase.TestAccount owner, HttpClient client, string token, HttpClient curator,
            string curatorToken)
        {
            this.factory = factory;
            Owner = owner;
            Client = client;
            this.token = token;
            this.curator = curator;
            this.curatorToken = curatorToken;
        }

        public string Tag { get; } = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        public IdentityDatabase.TestAccount Owner { get; }
        public HttpClient Client { get; }
        public Guid ChainId { get; set; }
        public string ChainName => "Mercato " + Tag;
        public ResolutionScript Script { get; } = new();
        public int Charges { get; set; } = IReceiptExtractor.CallsPerSegment;

        public static async Task<World> CreateAsync(IdentityDatabase factory)
        {
            var owner = IdentityDatabase.TestAccount.Create(withWorkspace: true);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(owner.WorkspaceId!.Value);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>();
                Assert.True((await users.CreateAsync(new BasketUser { Id = owner.Id, UserName = owner.Email, Email = owner.Email }, owner.Password)).Succeeded);
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                db.Workspaces.Add(new Workspace { Id = owner.WorkspaceId.Value, Name = "Synthetic routing workspace" });
                db.WorkspaceAccesses.Add(new WorkspaceAccess { UserId = owner.Id, WorkspaceId = owner.WorkspaceId.Value });
                await db.SaveChangesAsync();
            }
            var client = factory.CreateBrowser();
            await IdentityHttpTests.LoginAsync(client, owner);
            var curator = factory.CreateBrowser();
            await IdentityHttpTests.LoginAsync(curator, factory.AccountB);
            var world = new World(factory, owner, client, await IdentityHttpTests.GetCsrfAsync(client), curator,
                await IdentityHttpTests.GetCsrfAsync(curator));
            world.ChainId = (await world.CreatedAsync("/api/v1/catalog/retail-chains", new { canonicalName = world.ChainName, country = "IT" }))
                .GetProperty("id").GetGuid();
            factory.Services.GetRequiredService<ResolutionFixtures>().Scripts[owner.WorkspaceId!.Value] = world.Script;
            return world;
        }

        public ValueTask DisposeAsync()
        {
            var workspace = Owner.WorkspaceId!.Value;
            factory.Services.GetRequiredService<ReceiptExtractionFixtures>().Remove(workspace);
            factory.Services.GetRequiredService<ResolutionFixtures>().Scripts.TryRemove(workspace, out _);
            Client.Dispose();
            curator.Dispose();
            return ValueTask.CompletedTask;
        }

        public AsyncServiceScope Scope()
        {
            var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(Owner.WorkspaceId!.Value);
            return scope;
        }

        public async Task<Guid> ProductAsync(string name, bool classified)
            => (await CreatedAsync("/api/v1/catalog/products", new
            {
                canonicalName = $"{name} {Tag}", merchandiseProductId = classified ? Guid.Parse(Classified) : (Guid?)null
            })).GetProperty("id").GetGuid();

        public async Task<Guid> FormatAsync(Guid product, decimal quantity, string unit)
            => (await CreatedAsync($"/api/v1/catalog/products/{product}/formats", new { netQuantity = quantity, netUnit = unit, saleUnit = "pz", validFrom = "2026-01-01" }))
                .GetProperty("id").GetGuid();

        public async Task AliasAsync(string rawExample, Guid product, Guid? format = null, string? printedCode = null)
            => await CreatedAsync("/api/v1/catalog/aliases", new
            {
                chainId = ChainId, printedCode, rawExample, productId = product, formatId = format, validFrom = "2026-01-01"
            });

        public async Task<Guid> StoreAsync(string code, string address, Guid? legalEntityId = null)
            => (await CreatedAsync("/api/v1/catalog/stores", new { chainId = ChainId, storeCode = code, address, legalEntityId }))
                .GetProperty("id").GetGuid();

        public async Task<Guid> LegalEntityAsync(string vat)
            => (await CreatedAsync("/api/v1/catalog/legal-entities", new { legalName = "Societa sintetica " + Tag, country = "IT", vatNumber = vat }))
                .GetProperty("id").GetGuid();

        /// <summary>Starts an AI receipt whose extraction replays the layout, and waits for the job to end.</summary>
        public async Task<Run> RunAsync(AiReceiptWireExtraction layout)
        {
            var json = JsonSerializer.Serialize(layout, JsonSerializerOptions.Web);
            var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
            var workspace = Owner.WorkspaceId!.Value;
            fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult(json, null)));
            fixtures.Charges[workspace] = Charges;
            using var create = await ReceiptStorageTests.CreateAsync(Client, token, Guid.NewGuid().ToString("N"));
            var location = create.Headers.Location!.OriginalString;
            var image = Jpeg(220 + Random.Shared.Next(1, 40), 170);
            using var put = await ReceiptStorageTests.PutAsync(Client, location, image, token);
            Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
            using var request = new HttpRequestMessage(HttpMethod.Post, location + "/complete")
            {
                Content = JsonContent.Create(new { mode = "Ai", pageHashes = new[] { Convert.ToHexStringLower(SHA256.HashData(image)) } })
            };
            request.Headers.Add("X-CSRF-TOKEN", token);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Headers.Add("If-Match", "\"2\"");
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var run = new Run(body.RootElement.GetProperty("receiptId").GetGuid(), body.RootElement.GetProperty("draftId").GetGuid(),
                body.RootElement.GetProperty("jobId").GetGuid());

            await using var scope = Scope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            ProcessingJobStatus status;
            do
            {
                status = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == run.JobId).Select(row => row.Status).SingleAsync(deadline.Token);
                if (status is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled) break;
                await Task.Delay(75, deadline.Token);
            } while (true);
            return run;
        }

        public async Task<ProcessingJob> JobAsync(Run run)
        {
            await using var scope = Scope();
            return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ProcessingJobs.AsNoTracking()
                .SingleAsync(row => row.Id == run.JobId);
        }

        public async Task<ReceiptDraft> DraftAsync(Run run)
        {
            await using var scope = Scope();
            return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ReceiptDrafts.AsNoTracking()
                .SingleAsync(row => row.Id == run.DraftId);
        }

        public async Task<ReceiptLineVersion[]> LinesAsync(Run run)
        {
            await using var scope = Scope();
            return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ReceiptLineVersions.AsNoTracking()
                .Where(row => row.DraftId == run.DraftId).OrderBy(row => row.Sequence).ToArrayAsync();
        }

        public string DraftUrl(Run run) => $"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}";

        public async Task<JsonElement> ReadExtractionAsync(Run run)
        {
            using var response = await Client.GetAsync(DraftUrl(run) + "/extraction");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.Clone();
        }

        public async Task<JsonElement> ResolutionAsync(Run run)
            => (await ReadExtractionAsync(run)).GetProperty("review").GetProperty("resolution");

        public async Task<HttpResponseMessage> PatchLinesAsync(Run run, JsonElement draft, (JsonElement Line, string? Description)[] lines)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, DraftUrl(run))
            {
                Content = JsonContent.Create(new
                {
                    lines = lines.Select(item => new
                    {
                        lineIdentityId = item.Line.GetProperty("lineIdentityId").GetGuid(),
                        description = item.Description ?? item.Line.GetProperty("description").GetString(),
                        kind = item.Line.GetProperty("kind").GetString(), quantity = item.Line.GetProperty("quantity").GetString(),
                        saleUnit = item.Line.GetProperty("saleUnit").GetString(), unitPrice = item.Line.GetProperty("unitPrice").GetString(),
                        lineAmount = item.Line.GetProperty("lineAmount").GetString()
                    }).ToArray()
                })
            };
            request.Headers.Add("X-CSRF-TOKEN", token);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Headers.Add("If-Match", $"\"{draft.GetProperty("draftVersion").GetInt64()}\"");
            return await Client.SendAsync(request);
        }

        public async Task<HttpResponseMessage> PatchRawAsync(Run run, JsonElement draft, object line)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, DraftUrl(run)) { Content = JsonContent.Create(new { lines = new[] { line } }) };
            request.Headers.Add("X-CSRF-TOKEN", token);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Headers.Add("If-Match", $"\"{draft.GetProperty("draftVersion").GetInt64()}\"");
            return await Client.SendAsync(request);
        }

        /// <summary>Adds a banner alias to the chain (curator, If-Match with the version the chain was created at).</summary>
        public async Task AddChainAliasAsync(string alias)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/catalog/retail-chains/{ChainId}/aliases") { Content = JsonContent.Create(new { alias }) };
            request.Headers.Add("X-CSRF-TOKEN", curatorToken);
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            using var response = await curator.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private async Task<JsonElement> CreatedAsync(string url, object payload)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            request.Headers.Add("X-CSRF-TOKEN", curatorToken);
            using var response = await curator.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.Clone();
        }

        private static byte[] Jpeg(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            return encoded.ToArray();
        }
    }
}

/// <summary>Scripted specialist behaviour of one workspace, with call counters (an invocation is one call to the runner).</summary>
internal sealed class ResolutionScript
{
    private int product;
    private int merchandise;
    public int ProductCalls => Volatile.Read(ref product);
    public int MerchandiseCalls => Volatile.Read(ref merchandise);
    public ConcurrentQueue<int> ProductBatches { get; } = new();
    public ConcurrentQueue<int> MerchandiseBatches { get; } = new();
    public Func<AiInput, CancellationToken, Task<AiResult<AiProductResolution>>> Product { get; set; } = (input, _) =>
        Task.FromResult(AiResult<AiProductResolution>.Success(new(input.AllowedSubjectIds!.Select(id =>
            new AiProductDecision(id, "Unknown", null, null, null, null, null, ["text"], "sconosciuto", null)).ToArray())));
    public Func<AiInput, CancellationToken, Task<AiResult<AiMerchandiseClassification>>> Merchandise { get; set; } = (input, _) =>
        Task.FromResult(AiResult<AiMerchandiseClassification>.Success(new(input.AllowedSubjectIds!.Select(id =>
            new AiMerchandiseDecision(id, "Unknown", null, null, null, "sconosciuto")).ToArray())));

    public void CountProduct(int lines) { Interlocked.Increment(ref product); ProductBatches.Enqueue(lines); }
    public void CountMerchandise(int items) { Interlocked.Increment(ref merchandise); MerchandiseBatches.Enqueue(items); }
}

internal sealed class ResolutionFixtures
{
    public ConcurrentDictionary<Guid, ResolutionScript> Scripts { get; } = new();
}

/// <summary>Like the harness: charges one call to the job budget, then answers from the script of the workspace.</summary>
internal sealed class FixtureProductRunner(ResolutionFixtures fixtures, AiHarness harness, ProcessingJobStore jobs) : IProductModelRunner
{
    public async Task<AiResult<AiProductResolution>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct)
    {
        if (!fixtures.Scripts.TryGetValue(execution.WorkspaceId, out var script))
            return await new HarnessProductRunner(harness).RunAsync(execution, input, ct);
        script.CountProduct(input.AllowedSubjectIds?.Count ?? 0);
        if (!await jobs.ReserveCallAsync(execution, ct)) return AiResult<AiProductResolution>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
        return await script.Product(input, ct);
    }
}

internal sealed class FixtureMerchandiseRunner(ResolutionFixtures fixtures, AiHarness harness, ProcessingJobStore jobs) : IMerchandiseModelRunner
{
    public async Task<AiResult<AiMerchandiseClassification>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct)
    {
        if (!fixtures.Scripts.TryGetValue(execution.WorkspaceId, out var script))
            return await new HarnessMerchandiseRunner(harness).RunAsync(execution, input, ct);
        script.CountMerchandise(input.AllowedSubjectIds?.Count ?? 0);
        if (!await jobs.ReserveCallAsync(execution, ct)) return AiResult<AiMerchandiseClassification>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
        return await script.Merchandise(input, ct);
    }
}
