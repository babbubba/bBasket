using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed partial class ReceiptExtractionTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Two_layouts_preserve_printed_grouping_payments_and_safe_overlap_evidence()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        using var foreign = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(foreign, await CreateOwnerAsync());
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (input, _) => Task.FromResult(Replay(input.Text.Contains("segmentId=p0-s0", StringComparison.Ordinal)
            ? CompactLayout() : throw new InvalidOperationException("Compact fixture must have one segment."))));
        var compact = await StartAsync(client, token, Jpeg(220, 170));
        await WaitAsync(owner, compact, "Succeeded");
        var first = await ReadReviewAsync(client, compact);
        Assert.True(first.GetProperty("coverageComplete").GetBoolean());
        using var concealed = await foreign.GetAsync(ReviewUrl(compact));
        Assert.Equal(HttpStatusCode.NotFound, concealed.StatusCode);

        await using var scope = Scoped(owner);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == compact.DraftId);
        Assert.Equal(3.00m, draft.DeclaredTotal);
        Assert.Equal(new DateOnly(2026, 11, 30), draft.PurchaseDate);
        Assert.Equal("EUR", draft.Currency);
        Assert.Equal("S01", draft.ReceiptNumber);
        Assert.Equal("TEST MARKET", draft.MerchantName);
        Assert.Equal("VIA SINT. 1", draft.MerchantAddress);
        Assert.NotNull(draft.FiscalFingerprint);
        Assert.Null(draft.StoreId);
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == draft.Id).ToArrayAsync();
        var line = Assert.Single(lines);
        Assert.Equal("POMOD.PEL.\n6 X 0,59\n3,54 4%", line.RawText);
        Assert.Equal(6m, line.Quantity);
        Assert.Equal(3.54m, line.PrintedAmount);
        Assert.Equal(4m, line.VatRate);
        Assert.Null(line.ProductId);
        Assert.Null(line.FormatId);
        var components = await db.EconomicComponents.AsNoTracking().Where(row => row.DraftId == draft.Id).ToArrayAsync();
        Assert.Equal(2, components.Length);
        Assert.All(components, row => Assert.Equal(EconomicInclusion.Counted, row.Inclusion));
        Assert.Equal(3m, components.Sum(row => row.SignedAmount));
        Assert.Equal(3m, (await db.ReceiptPayments.AsNoTracking().SingleAsync(row => row.DraftId == draft.Id)).AppliedAmount);
        var baseComponentId = components.Single(item => item.Kind == EconomicComponentKind.Base).Id;
        Assert.Equal(3, await db.EconomicEvidence.CountAsync(row => row.ComponentId == baseComponentId));
        var sources = Assert.Single(first.GetProperty("review").GetProperty("lineSources").EnumerateArray());
        Assert.Equal(line.LineIdentityId, sources.GetProperty("lineIdentityId").GetGuid());
        Assert.Equal(line.Id, sources.GetProperty("lineVersionId").GetGuid());
        Assert.Equal(3, sources.GetProperty("fragmentIds").GetArrayLength());
        var compactVersion = first.GetProperty("appliedDraftVersion").GetInt64();
        using var confirmed = await SendDraftAsync(client, HttpMethod.Post, DraftUrl(compact) + "/confirm", new { }, token, compactVersion);
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        var published = await client.GetFromJsonAsync<JsonElement>(confirmed.Headers.Location);
        Assert.Equal("3.00", published.GetProperty("computedDue").GetString());
        Assert.Equal("Reconciled", published.GetProperty("reconciliationStatus").GetString());

        fixtures.Set(owner.WorkspaceId.Value, (input, _) => Task.FromResult(Replay(TallLayout(input))));
        var tall = await StartAsync(client, token, Jpeg(220, 2100));
        await WaitAsync(owner, tall, "Succeeded");
        var second = await ReadReviewAsync(client, tall);
        Assert.False(second.GetProperty("coverageComplete").GetBoolean());
        Assert.Equal(3, second.GetProperty("review").GetProperty("segments").GetArrayLength());
        var twice = second.GetProperty("fragments").EnumerateArray().Where(row => row.GetProperty("rawText").GetString() == "BISC. 2,50");
        Assert.Equal(2, twice.Count());
        var tallLedger = await db.EconomicComponents.Where(row => row.DraftId == tall.DraftId).ToArrayAsync();
        Assert.Equal(2, tallLedger.Count(row => row.Inclusion == EconomicInclusion.Counted));
        Assert.Contains(tallLedger, row => row.Inclusion == EconomicInclusion.Unknown && row.SignedAmount == null);
        Assert.Contains(second.GetProperty("review").GetProperty("warnings").EnumerateArray(), row => row.GetString() == "IncompleteCoverage");
        var sourcesBeforeEdit = second.GetProperty("review").GetProperty("lineSources").EnumerateArray().ToArray();
        Assert.Equal(3, sourcesBeforeEdit.Length);
        var retained = sourcesBeforeEdit[0];
        var retainedId = retained.GetProperty("lineIdentityId").GetGuid();
        using var revisedLines = await SendDraftAsync(client, HttpMethod.Patch, DraftUrl(tall), new
        {
            lines = new[] { new { lineIdentityId = (Guid?)retainedId, description = "Edited synthetic line", kind = "Product", lineAmount = "2.50" },
                new { lineIdentityId = (Guid?)null, description = "New manual line", kind = "Product", lineAmount = "1.00" } }
        }, token, second.GetProperty("appliedDraftVersion").GetInt64());
        Assert.Equal(HttpStatusCode.OK, revisedLines.StatusCode);
        var editedSources = (await ReadReviewAsync(client, tall)).GetProperty("review").GetProperty("lineSources");
        var retainedSource = Assert.Single(editedSources.EnumerateArray());
        Assert.Equal(retainedId, retainedSource.GetProperty("lineIdentityId").GetGuid());
        Assert.Equal(retained.GetProperty("fragmentIds")[0].GetGuid(), retainedSource.GetProperty("fragmentIds")[0].GetGuid());
        fixtures.Remove(owner.WorkspaceId.Value);
    }

    [PostgresFact]
    public async Task Assembled_references_reconcile_cash_from_tender_and_change_and_trailing_minus_discount()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        var assembled = ReceiptReferenceAssemblerTests.AssembleSynthetic(new ReceiptSegmentGeometry(0, 0, 170, 0, 170, 1));
        fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult(JsonSerializer.Serialize(assembled, WireJson), null)));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var review = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.True(review.GetProperty("canConfirmNormally").GetBoolean(), review.ToString());
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == run.DraftId);
            Assert.Equal(59.90m, draft.DeclaredTotal);
            Assert.Equal(new DateOnly(2026, 11, 18), draft.PurchaseDate);
            Assert.Equal("BAR SINTETICO", draft.MerchantName);
            var payment = await db.ReceiptPayments.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            Assert.Equal((PaymentKind.Cash, 59.90m, 70.00m, 10.10m), (payment.Kind, payment.AppliedAmount, payment.Tendered, payment.Change));
            var discount = await db.EconomicComponents.AsNoTracking()
                .SingleAsync(row => row.DraftId == run.DraftId && row.Kind == EconomicComponentKind.Discount);
            Assert.Equal((-1.00m, EconomicInclusion.Counted), (discount.SignedAmount, discount.Inclusion));
            Assert.Null((await db.ReceiptLineVersions.AsNoTracking().FirstAsync(row => row.DraftId == run.DraftId && row.Sequence == 0)).Quantity);

            // A review edit of the lines keeps the standalone printed discount in the ledger.
            var shown = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            using var edited = await SendDraftAsync(client, HttpMethod.Patch, DraftUrl(run), new
            {
                lines = shown.GetProperty("lines").EnumerateArray().Select((line, index) => new
                {
                    lineIdentityId = line.GetProperty("lineIdentityId").GetGuid(),
                    description = index == 0 ? "Voce rivista" : line.GetProperty("description").GetString(),
                    kind = line.GetProperty("kind").GetString(), quantity = (string?)null, saleUnit = (string?)null,
                    unitPrice = (string?)null, lineAmount = line.GetProperty("lineAmount").GetString()
                }).ToArray()
            }, token, shown.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            var afterEdit = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.Equal("59.90", afterEdit.GetProperty("computedDue").GetString());
            Assert.Equal(-1.00m, (await db.EconomicComponents.AsNoTracking()
                .SingleAsync(row => row.DraftId == run.DraftId && row.Kind == EconomicComponentKind.Discount)).SignedAmount);

            // The same receipt photographed again is a duplicate candidate of the first, not a second purchase.
            var again = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, again, "Succeeded");
            var duplicate = (await client.GetFromJsonAsync<JsonElement>(DraftUrl(again))).GetProperty("duplicate");
            Assert.True(duplicate.GetProperty("pending").GetBoolean());
            Assert.Equal(run.ReceiptId, Assert.Single(duplicate.GetProperty("candidateReceiptIds").EnumerateArray()).GetGuid());
            Assert.False((await client.GetFromJsonAsync<JsonElement>(DraftUrl(again) + "/review")).GetProperty("canConfirmNormally").GetBoolean());
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Banner_legal_name_annotations_payments_and_box_quality_reach_the_owner_views()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;

        // Invented receipt: a banner, the legal name with the VAT number, a two-row address, a table with one annotation row,
        // a total, two payments and a repeated payment detail.
        AiLayoutLine Text(string text, decimal y) => new(text, new AiBoundingBox(.1m, y, .6m, .04m));
        AiLayoutLine Row(decimal y, params string[] cells) => new(string.Join(' ', cells.Where(cell => cell.Length > 0)),
            new AiBoundingBox(.1m, y, .8m, .04m), AiBoxQuality.Estimated, AiLayoutRole.TableRow, cells);
        var layout = new AiReceiptLayout([
            Text("BANCO SINTETICO", .02m), Text("BANCO SINTETICO SRL P.I. 01234567890", .06m), Text("VIA SINTETICA 1", .10m),
            Text("10100 CITTA (TO)", .14m), new("DESCRIZIONE IVA PREZZO", new AiBoundingBox(.1m, .2m, .8m, .04m), AiBoxQuality.Estimated,
                AiLayoutRole.TableHeader, ["DESCRIZIONE", "IVA", "PREZZO"]),
            Row(.25m, "ARTICOLO UNO", "10,0%", "1,50"), Row(.30m, "Offerte Articolo generica", "", ""), Row(.35m, "ARTICOLO DUE", "22,0%", "2,50"),
            Text("TOTALE COMPLESSIVO EUR 4,00", .45m), Text("Ticket 3,00", .50m), Text("Satispay 1,00", .55m),
            Text("DETTAGLIO FORME DI PAGAMENTO", .60m), Text("Ticket 3,00", .65m), Text("Satispay 1,00", .70m),
            Text("03/12/2026 19:23", .80m), Text("DOC. 0001-0002", .85m)], false);
        var evidence = ReceiptReferenceAssembler.Prepare(layout)!;
        string F(int index) => $"L{index + 1}";
        string Tok(int fragment, string printed) => evidence.Tokens.Values.Single(item => item.FragmentId == F(fragment) && item.Printed == printed).Id;
        AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? method = null, string? parent = null)
            => new(kind, refs, amount, null, null, null, method, parent);
        var answer = new AiReceiptReferences([new("Merchant", [F(0)], null), new("LegalName", [F(1)], null),
            new("VatNumber", [F(1)], Tok(1, "01234567890")), new("Address", [F(2), F(3)], null),
            new("Total", [F(8)], Tok(8, "4,00")), new("Date", [F(14)], Tok(14, "03/12/2026")), new("Time", [F(14)], Tok(14, "19:23")),
            new("Number", [F(15)], Tok(15, "0001-0002")), new("Currency", [F(8)], Tok(8, "EUR"))],
            [Event("Item", [F(5)], Tok(5, "1,50")), Event("Note", [F(6)], null, parent: F(5)), Event("Item", [F(7)], Tok(7, "2,50")),
             Event("AppliedPayment", [F(9)], Tok(9, "3,00"), "Voucher"), Event("AppliedPayment", [F(10)], Tok(10, "1,00"), "Card"),
             Event("Info", [F(12)], null), Event("Info", [F(13)], null)]);
        var assembled = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 170, 0, 170, 1));
        Assert.Empty(assembled.Anomalies!);
        fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult(JsonSerializer.Serialize(assembled, WireJson), null)));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == run.DraftId);
            // The shop name is the banner; the VAT number keeps its leading zero; the address joins both printed rows.
            Assert.Equal(("BANCO SINTETICO", "01234567890", "VIA SINTETICA 1 10100 CITTA (TO)", 4.00m),
                (draft.MerchantName, draft.MerchantVatNumber, draft.MerchantAddress, draft.DeclaredTotal));
            Assert.Equal((new DateOnly(2026, 12, 3), new TimeOnly(19, 23), "0001-0002"), (draft.PurchaseDate, draft.PurchaseTime, draft.ReceiptNumber));

            var view = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            var payments = view.GetProperty("payments").EnumerateArray().Select(item =>
                (item.GetProperty("kind").GetString(), item.GetProperty("appliedAmount").GetString())).ToArray();
            Assert.Equal([("Card", "1.00"), ("Voucher", "3.00")], payments.Order());
            var review = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.Equal("4.00", review.GetProperty("appliedPaymentTotal").GetString());
            Assert.DoesNotContain(review.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "PaymentMismatch");

            var details = (await ReadReviewAsync(client, run)).GetProperty("review");
            Assert.Equal("BANCO SINTETICO SRL P.I. 01234567890", details.GetProperty("merchantLegalName").GetString());
            var firstLine = view.GetProperty("lines").EnumerateArray().First(line => line.GetProperty("lineAmount").GetString() == "1.50");
            var annotation = Assert.Single(details.GetProperty("lineAnnotations").EnumerateArray());
            Assert.Equal(firstLine.GetProperty("lineIdentityId").GetGuid(), annotation.GetProperty("lineIdentityId").GetGuid());
            var noteFragment = Assert.Single(annotation.GetProperty("fragmentIds").EnumerateArray()).GetGuid();
            var extraction = await client.GetFromJsonAsync<JsonElement>(ReviewUrl(run));
            Assert.Equal("Offerte Articolo generica", extraction.GetProperty("fragments").EnumerateArray()
                .Single(fragment => fragment.GetProperty("id").GetGuid() == noteFragment).GetProperty("rawText").GetString());
            // The box of a table row is an estimate, and says so; a banner line is a detected box.
            var qualities = details.GetProperty("evidence").EnumerateArray().Where(item => item.GetProperty("fieldPath").GetString() == "rawText")
                .Select(item => (item.GetProperty("printedText").GetString(), item.GetProperty("boxQuality").GetString())).ToArray();
            Assert.Contains(("ARTICOLO UNO 10,0% 1,50", "Estimated"), qualities);
            Assert.Contains(("BANCO SINTETICO", "Detected"), qualities);
            Assert.Contains(details.GetProperty("evidence").EnumerateArray(), item => item.GetProperty("fieldPath").GetString() == "document.localDate" &&
                item.GetProperty("boxQuality").GetString() == "Detected");
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Lines_of_multi_fragment_items_round_trip_through_a_review_edit()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Set(workspace, (_, _) => Task.FromResult(Replay(CompactLayout())));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var draft = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            var line = Assert.Single(draft.GetProperty("lines").EnumerateArray());
            Assert.Equal("POMOD.PEL. 6 X 0,59 3,54 4%", line.GetProperty("description").GetString());
            Assert.Contains('\n', line.GetProperty("rawText").GetString()!);
            // The PWA sends every line back as shown, here with the reviewer's change of kind only.
            using var edit = await SendDraftAsync(client, HttpMethod.Patch, DraftUrl(run), new
            {
                lines = new[] { new { lineIdentityId = line.GetProperty("lineIdentityId").GetGuid(),
                    description = line.GetProperty("description").GetString(), kind = "Service", quantity = line.GetProperty("quantity").GetString(), saleUnit = (string?)null,
                    unitPrice = line.GetProperty("unitPrice").GetString(), lineAmount = line.GetProperty("lineAmount").GetString() } }
            }, token, draft.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Missing_or_unrelated_fiscal_fragment_references_leave_header_for_review()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        var layout = CompactLayout();
        var invalidHeader = layout with
        {
            Merchant = layout.Merchant with { Evidence = ["missing", "h"] },
            Document = layout.Document with { Evidence = new("h", "missing", "c") }
        };
        fixtures.Set(workspace, (_, _) => Task.FromResult(Replay(invalidHeader)));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var review = await ReadReviewAsync(client, run);
            Assert.Contains(review.GetProperty("review").GetProperty("warnings").EnumerateArray(),
                row => row.GetString() == "UnverifiedFiscalHeader");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == run.DraftId);
            Assert.Null(draft.MerchantName);
            Assert.Null(draft.PurchaseDate);
            Assert.Null(draft.DeclaredTotal);
            Assert.Null(draft.Currency);
            Assert.Null(draft.FiscalFingerprint);
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Draft_edit_requires_new_coverage_or_an_explicit_attestation_before_normal_confirmation()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Set(workspace, (_, _) => Task.FromResult(Replay(CompactLayout())));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var url = DraftUrl(run);
            var before = await client.GetFromJsonAsync<JsonElement>(url + "/review");
            Assert.True(before.GetProperty("coverageComplete").GetBoolean());
            Assert.True(before.GetProperty("canConfirmNormally").GetBoolean());
            var extractedVersion = before.GetProperty("draftVersion").GetInt64();
            using var edit = await SendDraftAsync(client, HttpMethod.Patch, url, new
            {
                header = new { merchantName = "TEST MARKET", merchantAddress = "Reviewed synthetic address", receiptNumber = "S01",
                    purchaseDate = "2026-11-30", currency = "EUR", declaredTotal = "3.00" }
            }, token, extractedVersion);
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);

            var after = await client.GetFromJsonAsync<JsonElement>(url + "/review");
            var editedVersion = after.GetProperty("draftVersion").GetInt64();
            Assert.Equal(extractedVersion + 1, editedVersion);
            Assert.False(after.GetProperty("coverageComplete").GetBoolean());
            Assert.False(after.GetProperty("canConfirmNormally").GetBoolean());
            Assert.Equal(extractedVersion, (await ReadReviewAsync(client, run)).GetProperty("appliedDraftVersion").GetInt64());

            using var stale = await SendDraftAsync(client, HttpMethod.Post, url + "/confirm", new { }, token, extractedVersion);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            using var missingCoverage = await SendDraftAsync(client, HttpMethod.Post, url + "/confirm", new { }, token, editedVersion);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, missingCoverage.StatusCode);
            const string attestation = "Reviewed all printed pages of the synthetic receipt";
            using var confirmed = await SendDraftAsync(client, HttpMethod.Post, url + "/confirm",
                new { coverageAttestation = attestation }, token, editedVersion);
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(attestation, await db.ReceiptLifecycleAudits.Where(row => row.ReceiptId == run.ReceiptId)
                .Select(row => row.CoverageAttestation).SingleAsync());
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Transient_retry_reuses_checkpoint_and_charges_only_new_calls()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var calls = new ConcurrentDictionary<int, int>();
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (input, _) =>
        {
            var index = input.Text.Contains("segmentId=p0-s0", StringComparison.Ordinal) ? 0
                : input.Text.Contains("segmentId=p0-s1", StringComparison.Ordinal) ? 1 : 2;
            var count = calls.AddOrUpdate(index, 1, (_, previous) => previous + 1);
            return Task.FromResult(index == 1 && count == 1
                ? AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Transient: true))
                : Replay(TallLayout(input)));
        });
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 2100));
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(25));
            Assert.Equal(new[] { 1, 2, 1 }, calls.OrderBy(item => item.Key).Select(item => item.Value));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal(4, job.CallsUsed);
            Assert.Equal(3, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
        }
        finally
        {
            fixtures.Remove(owner.WorkspaceId.Value);
        }
    }

    [PostgresFact]
    public async Task Result_after_draft_version_changes_cannot_apply_checkpoint_or_review()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, async (_, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Replay(CompactLayout());
        });
        try
        {
            var receipt = await StartAsync(client, token, Jpeg(100, 100));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await db.ReceiptDrafts.Where(row => row.Id == receipt.DraftId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Version, row => row.Version + 1));
            release.TrySetResult();
            await WaitAsync(owner, receipt, "Cancelled");
            Assert.False(await db.ReceiptExtractionSegments.AnyAsync(row => row.JobId == receipt.JobId));
            Assert.False(await db.RawPrintedFragments.AnyAsync(row => row.DraftId == receipt.DraftId));
            using var hidden = await client.GetAsync(ReviewUrl(receipt));
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }
        finally
        {
            release.TrySetResult();
            fixtures.Remove(owner.WorkspaceId.Value);
        }
    }

    [PostgresFact]
    public async Task Unusable_responses_go_to_manual_review_without_fabricating_lines()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var layout = CompactLayout();
        var controlled = layout with { Fragments = [layout.Fragments[0] with { RawText = "UNSUPPORTED\0CONTROL" }] };
        (string Code, AiProviderResult Response)[] examples =
        [
            (nameof(AiFailureCode.MalformedOutput), new AiProviderResult("{", null)),
            (nameof(AiFailureCode.Truncated), AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))),
            ("UnsupportedPrintedControlCharacter", Replay(controlled))
        ];
        foreach (var (code, response) in examples)
        {
            fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(response));
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            // Nothing was read: no review row exists (it would shadow a good extraction); the failed segment is the diagnostic.
            using var noReview = await client.GetAsync(ReviewUrl(run));
            Assert.Equal(HttpStatusCode.NotFound, noReview.StatusCode);
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(ReceiptDraftStatus.Failed, await db.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            Assert.Equal(0, await db.ReceiptLineVersions.CountAsync(row => row.DraftId == run.DraftId));
            Assert.Contains(code, (await db.ReceiptExtractionSegments.Where(row => row.JobId == run.JobId).Select(row => row.ParsedJson).ToArrayAsync())
                .Select(json => JsonSerializer.Deserialize<ReceiptSegmentObservation>(json, JsonSerializerOptions.Web)!.Error));
        }
        fixtures.Remove(owner.WorkspaceId!.Value);
    }

    [PostgresFact]
    public async Task A_data_policy_refusal_fails_the_job_with_its_own_cause_and_no_retry()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var calls = 0;
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.NoCompliantEndpoint, Detail: "openrouter http=404")));
        });
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal((ProcessingError?)ProcessingError.NoCompliantEndpoint, job.LastError);
            Assert.Equal(1, job.Attempt);
            Assert.Equal(1, calls);
            var observed = await db.ReceiptExtractionSegments.Where(row => row.JobId == run.JobId).Select(row => row.ParsedJson).SingleAsync();
            Assert.Equal(nameof(AiFailureCode.NoCompliantEndpoint),
                JsonSerializer.Deserialize<ReceiptSegmentObservation>(observed, JsonSerializerOptions.Web)!.Error);
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [PostgresFact]
    public async Task Anomalies_reach_only_the_owner_review_and_block_normal_confirmation()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        using var foreign = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(foreign, await CreateOwnerAsync());
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        var geometry = new ReceiptSegmentGeometry(0, 0, 170, 0, 170, 1);
        var assembled = ReceiptReferenceAssemblerTests.AssembleSynthetic(geometry,
            item => item.Kind == "Discount" ? item with { Refs = ["L99"] } : item);
        fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult(JsonSerializer.Serialize(assembled, WireJson), null)));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var view = await ReadReviewAsync(client, run);
            Assert.False(view.GetProperty("coverageComplete").GetBoolean());
            var anomaly = Assert.Single(view.GetProperty("review").GetProperty("anomalies").EnumerateArray());
            Assert.Equal(("DroppedEvent", "Discount", "SCONTO 1,00-", "1,00-", "InvalidFragmentReference"),
                (anomaly.GetProperty("code").GetString(), anomaly.GetProperty("eventKind").GetString(), anomaly.GetProperty("rawText").GetString(),
                    anomaly.GetProperty("amountText").GetString(), anomaly.GetProperty("reason").GetString()));
            Assert.Equal((0, 0), (anomaly.GetProperty("pageIndex").GetInt32(), anomaly.GetProperty("segmentIndex").GetInt32()));
            Assert.Contains(view.GetProperty("review").GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == "IncompleteCoverage");

            // The printed text is the owner's: another workspace cannot read the anomaly, and the discount is not in the ledger.
            using var concealed = await foreign.GetAsync(ReviewUrl(run));
            Assert.Equal(HttpStatusCode.NotFound, concealed.StatusCode);
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(ReceiptDraftStatus.NeedsReview, await db.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            Assert.False(await db.EconomicComponents.AnyAsync(row => row.DraftId == run.DraftId && row.Kind == EconomicComponentKind.Discount));
            var review = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.False(review.GetProperty("canConfirmNormally").GetBoolean());
            Assert.Contains(review.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "IncompleteCoverage");
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Six_segment_receipt_completes_within_the_proportional_budget()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Charges[workspace] = IReceiptExtractor.CallsPerSegment;
        fixtures.Set(workspace, (input, _) => Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            var run = await StartPagesAsync(client, token, 3);
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(30));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            // Six segments at two calls each, plus the repair and resolution reserves: more than the old fixed 8; the routing
            // step made no provider call here (no AI configuration pinned), so only the segments were charged.
            Assert.Equal((20, 12, (ProcessingError?)null), (job.CallBudget, job.CallsUsed, job.LastError));
            Assert.Equal(6, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
            var view = await ReadReviewAsync(client, run);
            Assert.True(view.GetProperty("coverageComplete").GetBoolean());
            Assert.Empty(view.GetProperty("review").GetProperty("anomalies").EnumerateArray());
            Assert.DoesNotContain(view.GetProperty("review").GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == "BudgetExceeded");
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Segments_beyond_the_cap_keep_the_processed_part_and_become_anomalies()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Charges[workspace] = IReceiptExtractor.CallsPerSegment;
        fixtures.Set(workspace, (input, _) => Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            // Ten pages of two segments: 20 segments, 48 calls proportionally, capped at 30 (11 segments plus both reserves).
            var run = await StartPagesAsync(client, token, 10);
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(60));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal((30, 22), (job.CallBudget, job.CallsUsed));
            Assert.Equal(11, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
            Assert.Equal(ReceiptDraftStatus.NeedsReview, await db.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            Assert.Equal(11, await db.ReceiptLineVersions.CountAsync(row => row.DraftId == run.DraftId));

            var view = await ReadReviewAsync(client, run);
            Assert.False(view.GetProperty("coverageComplete").GetBoolean());
            var anomalies = view.GetProperty("review").GetProperty("anomalies").EnumerateArray().ToArray();
            Assert.All(anomalies, item => Assert.Equal("BudgetExhaustedSegment", item.GetProperty("code").GetString()));
            Assert.Equal(["5.1", "6.0", "6.1", "7.0", "7.1", "8.0", "8.1", "9.0", "9.1"],
                anomalies.Select(item => $"{item.GetProperty("pageIndex").GetInt32()}.{item.GetProperty("segmentIndex").GetInt32()}"));
            Assert.Contains(view.GetProperty("review").GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == "BudgetExceeded");
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Retry_of_a_long_receipt_finishes_inside_the_budget_fixed_for_the_job()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        var failed = 0;
        fixtures.Charges[workspace] = IReceiptExtractor.CallsPerSegment;
        fixtures.Set(workspace, (input, _) => input.Text.Contains("segmentId=p2-s0", StringComparison.Ordinal) && Interlocked.Increment(ref failed) == 1
            ? Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Transient: true)))
            : Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            var run = await StartPagesAsync(client, token, 3);
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(40));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            // The failed segment spent its two calls; the retry reuses the four checkpoints and the reserve, never a larger budget.
            Assert.Equal((2, 20, 14), (job.Attempt, job.CallBudget, job.CallsUsed));
            Assert.Equal(6, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
            Assert.Empty((await ReadReviewAsync(client, run)).GetProperty("review").GetProperty("anomalies").EnumerateArray());
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Tall_segments_cost_one_call_per_transcription_tile_plus_the_interpretation()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        // 100 px wide, 700 px tall: one segment taller than five times its width, so two transcription tiles plus one interpretation.
        fixtures.Charges[workspace] = 3;
        fixtures.Set(workspace, (input, _) => Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            var run = await StartPagesAsync(client, token, 3, width: 100, height: 700);
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(30));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            // Three segments at three calls each, plus the repair and resolution reserves.
            Assert.Equal((17, 9, (ProcessingError?)null), (job.CallBudget, job.CallsUsed, job.LastError));
            Assert.Equal(3, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
            var view = await ReadReviewAsync(client, run);
            Assert.True(view.GetProperty("coverageComplete").GetBoolean());
            Assert.DoesNotContain(view.GetProperty("review").GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == "BudgetExceeded");
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Tall_segments_beyond_the_cap_stay_unprocessed_and_become_anomalies()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Charges[workspace] = 3;
        fixtures.Set(workspace, (input, _) => Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            // Nine one-segment pages of three calls each: 27 plus both reserves exceeds the cap of 30, which leaves room for seven.
            var run = await StartPagesAsync(client, token, 9, width: 100, height: 700);
            await WaitAsync(owner, run, "Succeeded", TimeSpan.FromSeconds(60));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal((30, 21), (job.CallBudget, job.CallsUsed));
            Assert.Equal(7, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == run.JobId));
            var view = await ReadReviewAsync(client, run);
            Assert.False(view.GetProperty("coverageComplete").GetBoolean());
            var anomalies = view.GetProperty("review").GetProperty("anomalies").EnumerateArray().ToArray();
            Assert.All(anomalies, item => Assert.Equal("BudgetExhaustedSegment", item.GetProperty("code").GetString()));
            Assert.Equal(["7.0", "8.0"],
                anomalies.Select(item => $"{item.GetProperty("pageIndex").GetInt32()}.{item.GetProperty("segmentIndex").GetInt32()}"));
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    private async Task<IdentityDatabase.TestAccount> CreateOwnerAsync()
    {
        var account = IdentityDatabase.TestAccount.Create(withWorkspace: true);
        await using var scope = Scoped(account);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>();
        Assert.True((await users.CreateAsync(new BasketUser { Id = account.Id, UserName = account.Email, Email = account.Email }, account.Password)).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var id = account.WorkspaceId!.Value;
        db.Workspaces.Add(new Workspace { Id = id, Name = "Synthetic vision workspace" });
        db.WorkspaceAccesses.Add(new WorkspaceAccess { UserId = account.Id, WorkspaceId = id });
        await db.SaveChangesAsync();
        return account;
    }

    private AsyncServiceScope Scoped(IdentityDatabase.TestAccount account)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(account.WorkspaceId!.Value);
        return scope;
    }

    private async Task WaitAsync(IdentityDatabase.TestAccount owner, Started run, string status, TimeSpan? timeout = null)
    {
        await using var scope = Scoped(owner);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        ProcessingJobStatus observed;
        do
        {
            observed = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == run.JobId).Select(row => row.Status).SingleAsync(deadline.Token);
            if (observed is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled) break;
            await Task.Delay(75, deadline.Token);
        } while (true);
        Assert.Equal(status, observed.ToString());
    }

    private static async Task<Started> StartAsync(HttpClient client, string token, byte[] image)
    {
        using var create = await ReceiptStorageTests.CreateAsync(client, token, Guid.NewGuid().ToString("N"));
        var location = create.Headers.Location!.OriginalString;
        using var put = await ReceiptStorageTests.PutAsync(client, location, image, token);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, location + "/complete")
        {
            Content = JsonContent.Create(new { mode = "Ai", pageHashes = new[] { Convert.ToHexStringLower(SHA256.HashData(image)) } })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.Add("If-Match", "\"2\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new Started(body.RootElement.GetProperty("receiptId").GetGuid(), body.RootElement.GetProperty("draftId").GetGuid(),
            body.RootElement.GetProperty("jobId").GetGuid());
    }

    /// <summary>Uploads pages (by default two segments each, 1100 px tall) and starts AI extraction.</summary>
    private static async Task<Started> StartPagesAsync(HttpClient client, string token, int pages, int width = 220, int height = 1100)
    {
        var images = Enumerable.Range(0, pages).Select(index => Jpeg(width + index, height)).ToArray();
        using var create = await ReceiptStorageTests.CreateAsync(client, token, Guid.NewGuid().ToString("N"));
        var location = create.Headers.Location!.OriginalString;
        for (var index = 0; index < pages; index++)
        {
            using var put = await ReceiptStorageTests.PutAsync(client, location, images[index], token, $"\"{index + 1}\"", pageIndex: index);
            Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, location + "/complete")
        {
            Content = JsonContent.Create(new { mode = "Ai", pageHashes = images.Select(image => Convert.ToHexStringLower(SHA256.HashData(image))).ToArray() })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.Add("If-Match", $"\"{pages + 1}\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new Started(body.RootElement.GetProperty("receiptId").GetGuid(), body.RootElement.GetProperty("draftId").GetGuid(),
            body.RootElement.GetProperty("jobId").GetGuid());
    }

    /// <summary>One printed priced line per segment, unique to its page and segment, read from the prompt's segment id.</summary>
    private static AiReceiptWireExtraction SegmentLayout(AiInput input)
    {
        var match = System.Text.RegularExpressions.Regex.Match(input.Text, @"segmentId=p(?<page>[0-9]+)-s(?<segment>[0-9]+)");
        var page = int.Parse(match.Groups["page"].Value);
        var segment = $"p{page}-s{match.Groups["segment"].Value}";
        var text = $"ITEM P{page}S{match.Groups["segment"].Value} 1,00";
        return new(new AiReceiptWireMerchant(null, null, null, null, null, []),
            new AiReceiptWireDocument(null, null, null, null, null, null, null, new(null, null)), new AiReceiptCoverage([page], false),
            [new AiReceiptWireFragment("x", page, segment, 0, text, null)],
            [new AiReceiptWireLine(1, text, "Product", null, "Unknown", null, null, "Unknown", "1.00", null, null, page, ["x"])], [], [], []);
    }

    private static async Task<JsonElement> ReadReviewAsync(HttpClient client, Started run)
    {
        using var response = await client.GetAsync(ReviewUrl(run));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> SendDraftAsync(HttpClient client, HttpMethod method, string url, object body,
        string token, long version)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.Add("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private static string DraftUrl(Started run) => $"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}";
    private static string ReviewUrl(Started run) => DraftUrl(run) + "/extraction";
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerOptions.Web) { Converters = { new WireBoundingBox() } };
    private static AiProviderResult Replay(AiReceiptWireExtraction value) => new(JsonSerializer.Serialize(value, WireJson), null);

    /// <summary>Writes canonical boxes the way a model emits them: bbox_2d integers on a 0..1000 grid.</summary>
    private sealed class WireBoundingBox : System.Text.Json.Serialization.JsonConverter<AiBoundingBox>
    {
        public override AiBoundingBox Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, AiBoundingBox value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var corner in new[] { value.X, value.Y, value.X + value.Width, value.Y + value.Height })
                writer.WriteNumberValue((int)Math.Round(corner * 1000m, MidpointRounding.AwayFromZero));
            writer.WriteEndArray();
        }
    }
    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    private static AiReceiptWireExtraction CompactLayout()
    {
        var merchant = new AiReceiptWireMerchant("TEST MARKET", null, null, "VIA SINT. 1", null, ["a", "b"]);
        var document = new AiReceiptWireDocument("2026-11-30", null, null, "S01", "EUR", "3.00", null, new("c", "h", "c"));
        AiReceiptWireFragment[] fragments = [Fragment("a", 0, "TEST MARKET"), Fragment("b", 1, "VIA SINT. 1"),
            Fragment("c", 2, "30-11-26 S01"), Fragment("d", 3, "POMOD.PEL."),
            Fragment("e", 4, "6 X 0,59"), Fragment("f", 5, "3,54 4%"), Fragment("g", 6, "SC. -0,54"),
            Fragment("h", 7, "TOTALE 3,00 €"), Fragment("p", 8, "CONT. 3,00")];
        return new AiReceiptWireExtraction(merchant, document, new AiReceiptCoverage([0], false), fragments,
            [Line(1, "POMOD.PEL.", "3.54", ["d", "e", "f"]) with
                { Quantity = "6", QuantitySource = "Printed", UnitPrice = "0.59", UnitPriceSource = "Printed", VatRate = 4m }],
            [new(["g"], "SC. -0,54", null, "-0.54", "Discount", "Counted", "Unknown")],
            [new(["p"], "Cash", "3.00", null, null, "CONT. 3,00")], []);
    }

    private static AiReceiptWireExtraction TallLayout(AiInput input)
    {
        const string row = "BISC. 2,50";
        var header = new AiReceiptWireMerchant(null, null, null, null, null, []);
        var document = new AiReceiptWireDocument(null, null, null, null, null, null, null, new(null, null));
        using var tile = SKBitmap.Decode(input.Images[0].Bytes.ToArray());
        if (input.Text.Contains("segmentId=p0-s0", StringComparison.Ordinal))
        {
            Assert.Equal(1024, tile.Height);
            return new(header, document, new AiReceiptCoverage([0], false),
                [Fragment("x", 0, row) with { Bbox = Box(930m / 1024) }],
                [Line(1, row, "2.50", ["x"])], [], [], []);
        }
        if (input.Text.Contains("segmentId=p0-s1", StringComparison.Ordinal))
        {
            Assert.Equal(1024, tile.Height);
            return new(header, document, new AiReceiptCoverage([0], false),
                [Fragment("x", 0, row, "p0-s1") with { Bbox = Box(34m / 1024) },
                 Fragment("y", 1, row, "p0-s1") with { Bbox = Box(604m / 1024) }],
                [Line(1, row, "2.50", ["x"]), Line(2, row, "2.50", ["y"])], [], [], []);
        }
        Assert.Equal(308, tile.Height);
        return new(header, document, new AiReceiptCoverage([0], true), [Fragment("z", 0, "ILLEG. 7,00", "p0-s2")],
            [Line(1, "ILLEG. 7,00", "42.00", ["z"])], [], [], []);
    }

    private static AiReceiptWireFragment Fragment(string id, int order, string text, string segment = "p0-s0")
        => new(id, 0, segment, order, text, null);
    private static AiBoundingBox Box(decimal y) => new(.1m, y, .4m, 20m / 1024);
    private static AiReceiptWireLine Line(int sequence, string text, string amount, string[] refs)
        => new(sequence, text, "Product", null, "Unknown", null, null, "Unknown", amount, null, null, 0, refs);
    private sealed record Started(Guid ReceiptId, Guid DraftId, Guid JobId);
}

internal sealed class ReceiptExtractionFixtures
{
    public ConcurrentDictionary<Guid, Func<AiInput, CancellationToken, Task<AiProviderResult>>> Results { get; } = new();
    /// <summary>Provider calls a replayed segment charges to the job budget (default one; the real pipeline charges two).</summary>
    public ConcurrentDictionary<Guid, int> Charges { get; } = new();
    public void Set(Guid workspace, Func<AiInput, CancellationToken, Task<AiProviderResult>> fixture) => Results[workspace] = fixture;
    public void Remove(Guid workspace)
    {
        Results.TryRemove(workspace, out _);
        Charges.TryRemove(workspace, out _);
    }
}

/// <summary>Replays an assembled extraction per segment, one charged call, below the two model calls.</summary>
internal sealed class FixtureReceiptExtractor(ReceiptExtractionFixtures fixtures, AiHarness harness, ProcessingJobStore jobs) : IReceiptExtractor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new AiBoundingBoxJsonConverter() } };

    public async Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, ReceiptSegmentGeometry geometry,
        AiInput input, int? planningWidth, CancellationToken ct)
    {
        if (!fixtures.Results.TryGetValue(execution.WorkspaceId, out var fixture))
            return await new HarnessReceiptExtractor(harness).ExtractAsync(execution, geometry, input, planningWidth, ct);
        for (var call = fixtures.Charges.GetValueOrDefault(execution.WorkspaceId, 1); call > 0; call--)
            if (!await jobs.ReserveCallAsync(execution, ct))
                return AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
        var response = await fixture(input, ct);
        if (response.Failure is { } failure) return AiResult<AiReceiptExtraction>.Fail(failure);
        try
        {
            return JsonSerializer.Deserialize<AiReceiptWireExtraction>(response.Text!, Json) is { } value
                ? AiResult<AiReceiptExtraction>.Success(ReceiptExtractionWireMapper.ToCheckpoint(value))
                : AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        }
        catch (JsonException)
        {
            return AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        }
    }
}
