using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

public sealed partial class ReceiptExtractionTests
{
    /// <summary>
    /// GEO-G3 end to end: the extraction review exposes the discount and the quantity detail linked to their article (lineLinks),
    /// and the ledger the same answer writes is exactly the one written before the links existed. The expected ledger snapshot
    /// below was produced by this same scenario on dev bcaa78d (before GEO-G3) and must never change because of the links: the
    /// discount stays a document-level Counted component without line, and the uncited detail row keeps its UncoveredAmount
    /// anomaly (a visual link resolves nothing).
    /// Invented receipt: fictional articles and amounts.
    /// </summary>
    [PostgresFact]
    public async Task Discount_and_quantity_detail_links_reach_the_review_without_changing_the_ledger()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        var assembled = LinkedReceipt();
        fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult(JsonSerializer.Serialize(assembled, WireJson), null)));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();

            Assert.Equal(LinkedReceiptLedger, await LedgerSnapshotAsync(db, run.DraftId));

            var extraction = await ReadReviewAsync(client, run);
            var fragments = extraction.GetProperty("fragments").EnumerateArray()
                .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("rawText").GetString());
            var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == run.DraftId).ToArrayAsync();
            var links = extraction.GetProperty("review").GetProperty("lineLinks").EnumerateArray().Select(item =>
                (Line: lines.Single(line => line.LineIdentityId == item.GetProperty("lineIdentityId").GetGuid()).PrintedAmount,
                    Linked: item.GetProperty("linkedLineIdentityId").ValueKind, Kind: item.GetProperty("kind").GetString(),
                    Text: string.Join('|', item.GetProperty("fragmentIds").EnumerateArray().Select(id => fragments[id.GetGuid()]))))
                .OrderBy(item => item.Kind, StringComparer.Ordinal).ToArray();
            Assert.Equal([(1.50m, JsonValueKind.Null, "Discount", "SCONTO 0,30-"), (1.78m, JsonValueKind.Null, "QuantityDetail", "2 x 0,89")],
                links.Select(item => (item.Line!.Value, item.Linked, item.Kind!, item.Text)));
            // The annotations are unchanged (none here) and the line sources still name only each line's own fragments.
            Assert.Equal(JsonValueKind.Null, extraction.GetProperty("review").GetProperty("lineAnnotations").ValueKind);
            Assert.All(extraction.GetProperty("review").GetProperty("lineSources").EnumerateArray(), source =>
                Assert.DoesNotContain(source.GetProperty("fragmentIds").EnumerateArray(), id => fragments[id.GetGuid()] is "SCONTO 0,30-" or "2 x 0,89"));
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    private const string LinkedReceiptLedger = """
        draft total=3.00 coverage=False
        line 0 Product amount=1.50 qty= unit= assoc=Verified
        line 1 Product amount=1.78 qty= unit= assoc=Verified
        component Base 1.50 Counted Unknown line=0 parent=False
        component Base 1.78 Counted Unknown line=1 parent=False
        component Discount -0.30 Counted Unknown line= parent=False
        payment Card 3.00
        anomalies=UncoveredAmount:UncoveredPrintedAmount
        """;

    // Ledger and economic state of a draft as plain text: lines, components, payments, coverage, anomalies. Ids are left out
    // (fresh at every run); a component names its line by sequence.
    private static async Task<string> LedgerSnapshotAsync(BasketDbContext db, Guid draftId)
    {
        static string N(decimal? value) => value?.ToString("0.00##", CultureInfo.InvariantCulture) ?? "";
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == draftId);
        var extraction = await db.ReceiptDraftExtractions.AsNoTracking().Where(row => row.DraftId == draftId)
            .OrderByDescending(row => row.AppliedDraftVersion).FirstAsync();
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == draftId).OrderBy(row => row.Sequence).ToArrayAsync();
        var components = await db.EconomicComponents.AsNoTracking().Where(row => row.DraftId == draftId).ToArrayAsync();
        var payments = await db.ReceiptPayments.AsNoTracking().Where(row => row.DraftId == draftId).ToArrayAsync();
        var review = JsonSerializer.Deserialize<ReceiptReviewDetails>(extraction.ReviewJson, JsonSerializerOptions.Web)!;
        var text = new StringBuilder();
        text.AppendLine($"draft total={N(draft.DeclaredTotal)} coverage={extraction.CoverageComplete}");
        foreach (var line in lines)
            text.AppendLine($"line {line.Sequence} {line.Kind} amount={N(line.PrintedAmount)} qty={N(line.Quantity)} unit={N(line.PrintedUnitPrice)} assoc={line.AmountAssociation}");
        foreach (var row in components.Select(row => $"component {row.Kind} {N(row.SignedAmount)} {row.Inclusion} {row.Attribution} " +
                     $"line={lines.SingleOrDefault(line => line.Id == row.LineVersionId)?.Sequence} parent={row.ParentComponentId.HasValue}").Order(StringComparer.Ordinal))
            text.AppendLine(row);
        foreach (var row in payments.Select(row => $"payment {row.Kind} {N(row.AppliedAmount)}").Order(StringComparer.Ordinal))
            text.AppendLine(row);
        text.Append($"anomalies={string.Join(',', (review.Anomalies ?? []).Select(item => $"{item.Code}:{item.Reason}").Order(StringComparer.Ordinal))}");
        return text.ToString();
    }

    // An article, its discount on the next row, a second article with its quantity detail on the row below, total and payment.
    private static AiReceiptWireExtraction LinkedReceipt()
    {
        AiLayoutLine Text(string text, decimal y) => new(text, new AiBoundingBox(.1m, y, .6m, .04m));
        AiLayoutLine Row(decimal y, params string[] cells) => new(string.Join(' ', cells.Where(cell => cell.Length > 0)),
            new AiBoundingBox(.1m, y, .8m, .04m), AiBoxQuality.Estimated, AiLayoutRole.TableRow, cells);
        var layout = new AiReceiptLayout([
            Text("BANCO SINTETICO", .02m), Text("VIA SINTETICA 1", .06m),
            new("DESCRIZIONE PREZZO", new AiBoundingBox(.1m, .12m, .8m, .04m), AiBoxQuality.Estimated, AiLayoutRole.TableHeader, ["DESCRIZIONE", "PREZZO"]),
            Row(.17m, "ARTICOLO UNO", "1,50"), Row(.22m, "SCONTO", "0,30-"), Row(.27m, "ARTICOLO DUE", "1,78"), Text("2 x 0,89", .32m),
            Text("TOTALE EUR 3,00", .40m), Text("CARTA 3,00", .45m), Text("03/12/2026 19:23", .55m), Text("DOC. 0001-0002", .60m)], false);
        var evidence = ReceiptReferenceAssembler.Prepare(layout)!;
        string F(int index) => $"L{index + 1}";
        string Tok(int fragment, string printed) => evidence.Tokens.Values.Single(item => item.FragmentId == F(fragment) && item.Printed == printed).Id;
        AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? method = null)
            => new(kind, refs, amount, null, null, null, method);
        var answer = new AiReceiptReferences([new("Merchant", [F(0)], null), new("Address", [F(1)], null),
                new("Total", [F(7)], Tok(7, "3,00")), new("Date", [F(9)], Tok(9, "03/12/2026")), new("Time", [F(9)], Tok(9, "19:23")),
                new("Number", [F(10)], Tok(10, "0001-0002")), new("Currency", [F(7)], Tok(7, "EUR"))],
            [Event("Item", [F(3)], Tok(3, "1,50")), Event("Discount", [F(4)], Tok(4, "0,30-")), Event("Item", [F(5)], Tok(5, "1,78")),
             Event("AppliedPayment", [F(8)], Tok(8, "3,00"), "Card")]);
        return ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 170, 0, 170, 1));
    }
}
