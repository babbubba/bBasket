using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>ADR-36 (EV04): pure rules of the per-line amount association and its mapping from the extraction (no database).</summary>
public sealed class PriceGatingRuleTests
{
    [Fact]
    public void A_plain_resave_never_lifts_an_unverified_or_conflicting_amount()
    {
        foreach (var prior in new[] { LineAmountAssociation.Unverified, LineAmountAssociation.Conflict, LineAmountAssociation.Verified,
                     LineAmountAssociation.NotAssessed, LineAmountAssociation.Attested, LineAmountAssociation.Manual })
            Assert.Equal(prior, LineAmountAssociations.AfterOwnerSave(prior, 2.50m, 2.50m, 2.50m));
        // Clearing the amount of an extracted line keeps its association: the line still shows the amount it describes.
        foreach (var prior in new[] { LineAmountAssociation.Unverified, LineAmountAssociation.Conflict, LineAmountAssociation.Verified,
                     LineAmountAssociation.NotAssessed })
            Assert.Equal(prior, LineAmountAssociations.AfterOwnerSave(prior, 2.50m, null, 2.50m));
    }

    [Fact]
    public void Clearing_the_owner_amount_takes_the_owner_word_away_from_the_extracted_amount_it_falls_back_to()
    {
        // Review F1 (2026-12-09): Manual 0.95 over a printed 1.32, then cleared: the line shows 1.32 again, which nobody typed or confirmed.
        Assert.Equal(LineAmountAssociation.Unverified, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Manual, 0.95m, null, 1.32m));
        Assert.Equal(LineAmountAssociation.Unverified, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Attested, 1.32m, null, 1.32m));
        // Nothing printed to fall back to: no amount at all, nothing the owner vouches for.
        Assert.Equal(LineAmountAssociation.NotAssessed, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Manual, 3.00m, null, null));
        // Typing the amount again is the owner's word once more.
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Unverified, 1.32m, 1.40m, 1.32m));
    }

    [Fact]
    public void A_stored_manual_line_that_shows_its_extracted_amount_is_read_as_unverified()
    {
        // The state the old clearing rule left behind (dev before the 2026-12-09 review): read fail-closed by every reader.
        Assert.Equal(LineAmountAssociation.Unverified, LineAmountAssociations.Effective(LineAmountAssociation.Manual, null, 1.32m));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.Effective(LineAmountAssociation.Manual, 0.95m, 1.32m));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.Effective(LineAmountAssociation.Manual, 3.00m, null));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.Effective(LineAmountAssociation.Manual, null, null));
        foreach (var other in new[] { LineAmountAssociation.NotAssessed, LineAmountAssociation.Verified, LineAmountAssociation.Unverified,
                     LineAmountAssociation.Conflict, LineAmountAssociation.Attested })
            Assert.Equal(other, LineAmountAssociations.Effective(other, null, 1.32m));
    }

    [Fact]
    public void A_changed_or_newly_entered_amount_is_manual()
    {
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Unverified, 2.50m, 2.60m, 2.50m));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Conflict, null, 1.20m, null));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(null, null, 3.00m, null));
        Assert.Equal(LineAmountAssociation.NotAssessed, LineAmountAssociations.AfterOwnerSave(null, null, null, null));
    }

    [Fact]
    public void With_extracted_amounts_trusted_attestation_lifts_only_unverified_or_conflicting_lines_that_show_an_amount()
    {
        Assert.Equal(AmountAttestationOutcome.Attested, LineAmountAssociations.Attest(LineAmountAssociation.Unverified, 1.00m, true));
        Assert.Equal(AmountAttestationOutcome.Attested, LineAmountAssociations.Attest(LineAmountAssociation.Conflict, 1.00m, true));
        Assert.Equal(AmountAttestationOutcome.AmountRequired, LineAmountAssociations.Attest(LineAmountAssociation.Conflict, null, true));
        Assert.Equal(AmountAttestationOutcome.AlreadyEligible, LineAmountAssociations.Attest(LineAmountAssociation.Attested, 1.00m, true));
        Assert.Equal(AmountAttestationOutcome.AlreadyEligible, LineAmountAssociations.Attest(LineAmountAssociation.Manual, 1.00m, true));
        Assert.Equal(AmountAttestationOutcome.NotRequired, LineAmountAssociations.Attest(LineAmountAssociation.Verified, 1.00m, true));
        Assert.Equal(AmountAttestationOutcome.NotRequired, LineAmountAssociations.Attest(LineAmountAssociation.NotAssessed, 1.00m, true));
    }

    [Fact]
    public void With_the_automatic_publication_suspended_verified_and_not_assessed_amounts_are_attestable_too()
    {
        // ADR-36 addendum (2026-12-09): the owner's word is the only way to a shared price, so every extracted amount can receive it.
        Assert.Equal(AmountAttestationOutcome.Attested, LineAmountAssociations.Attest(LineAmountAssociation.Verified, 1.00m, false));
        Assert.Equal(AmountAttestationOutcome.Attested, LineAmountAssociations.Attest(LineAmountAssociation.NotAssessed, 1.00m, false));
        Assert.Equal(AmountAttestationOutcome.AmountRequired, LineAmountAssociations.Attest(LineAmountAssociation.Verified, null, false));
        Assert.Equal(AmountAttestationOutcome.Attested, LineAmountAssociations.Attest(LineAmountAssociation.Unverified, 1.00m, false));
        Assert.Equal(AmountAttestationOutcome.AlreadyEligible, LineAmountAssociations.Attest(LineAmountAssociation.Attested, 1.00m, false));
        Assert.Equal(AmountAttestationOutcome.AlreadyEligible, LineAmountAssociations.Attest(LineAmountAssociation.Manual, 1.00m, false));
        // A value the rule does not know is never attestable (fail closed).
        Assert.Equal(AmountAttestationOutcome.NotRequired, LineAmountAssociations.Attest((LineAmountAssociation)99, 1.00m, false));
    }

    [Fact]
    public void An_attested_amount_changed_by_the_owner_is_manual_and_a_plain_resave_keeps_the_attestation()
    {
        // The attestation belongs to the amount it was given for: a different amount is the owner's own entry (Manual).
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Attested, 2.50m, 2.60m, 2.50m));
        Assert.Equal(LineAmountAssociation.Attested, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Attested, 2.50m, 2.50m, 2.50m));
    }

    [Theory]
    [InlineData(null, LineAmountAssociation.NotAssessed)]
    [InlineData("NotAssessed", LineAmountAssociation.NotAssessed)]
    [InlineData("Verified", LineAmountAssociation.Verified)]
    [InlineData("Unverified", LineAmountAssociation.Unverified)]
    [InlineData("Conflict", LineAmountAssociation.Conflict)]
    [InlineData("verified", LineAmountAssociation.Unverified)]
    [InlineData("Manual", LineAmountAssociation.Unverified)]
    [InlineData("", LineAmountAssociation.Unverified)]
    public void The_mapper_persists_the_assembler_association_and_never_trusts_an_unknown_value(string? claim, LineAmountAssociation expected)
        => Assert.Equal(expected, ReceiptExtractionMapper.AssociationOf(claim));

    [Fact]
    public void The_mapper_persists_every_assembler_value_by_name()
    {
        foreach (var value in Enum.GetValues<AiAmountAssociation>())
            Assert.Equal(value.ToString(), ReceiptExtractionMapper.AssociationOf(value.ToString()).ToString());
    }

    [Fact]
    public void A_line_read_twice_keeps_the_less_trusted_association()
    {
        Assert.Equal(LineAmountAssociation.Conflict, ReceiptExtractionMapper.Stricter(LineAmountAssociation.Verified, LineAmountAssociation.Conflict));
        Assert.Equal(LineAmountAssociation.Conflict, ReceiptExtractionMapper.Stricter(LineAmountAssociation.Conflict, LineAmountAssociation.Unverified));
        Assert.Equal(LineAmountAssociation.Unverified, ReceiptExtractionMapper.Stricter(LineAmountAssociation.Unverified, LineAmountAssociation.Verified));
        Assert.Equal(LineAmountAssociation.NotAssessed, ReceiptExtractionMapper.Stricter(LineAmountAssociation.Verified, LineAmountAssociation.NotAssessed));
        Assert.Equal(LineAmountAssociation.Verified, ReceiptExtractionMapper.Stricter(LineAmountAssociation.Verified, LineAmountAssociation.Verified));
    }

    [Fact]
    public void Amount_association_conflicts_are_linked_to_their_line_and_never_guessed()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), lineAb = Guid.NewGuid(), lineC = Guid.NewGuid();
        var lines = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            [string.Join(',', new[] { a, b }.Order())] = lineAb, [c.ToString()] = lineC
        };
        const string conflict = ReceiptAnomalyCodes.AmountAssociationConflict;
        Assert.Equal(lineAb, ReceiptExtractionMapper.LinkedLine(conflict, [b, a], lines));
        // The anomaly names the row and the foreign row its amount was printed on: the only line fully named is the one.
        var foreign = Guid.NewGuid();
        Assert.Equal(lineC, ReceiptExtractionMapper.LinkedLine(conflict, [c, foreign], lines));
        // Two lines fully named: ambiguous, never guessed.
        Assert.Null(ReceiptExtractionMapper.LinkedLine(conflict, [a, b, c], lines));
        Assert.Null(ReceiptExtractionMapper.LinkedLine(conflict, [a], lines));
        // UnreadAmount keeps the exact rule; other codes are not line-bound.
        Assert.Equal(lineC, ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.UnreadAmount, [c], lines));
        Assert.Null(ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.UnreadAmount, [c, foreign], lines));
        Assert.Null(ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.DroppedEvent, [c], lines));
    }
}

/// <summary>ADR-36 (EV04): the additive OpenAPI contract of the amount association and of the owner attestation.</summary>
public sealed class PriceGatingContractTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Line_view_exposes_the_amount_association_and_the_attestation_is_a_versioned_idempotent_post()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.True(root.GetProperty("components").GetProperty("schemas").GetProperty("ReceiptLineView").GetProperty("properties")
            .TryGetProperty("amountAssociation", out _));
        var attest = root.GetProperty("paths")
            .GetProperty("/api/v1/receipts/{receiptId}/drafts/{draftId}/lines/{lineIdentityId}/amount-attestation").GetProperty("post");
        Assert.Equal("AttestReceiptLineAmount", attest.GetProperty("operationId").GetString());
        var headers = attest.GetProperty("parameters").EnumerateArray().Where(parameter =>
            parameter.GetProperty("in").GetString() == "header" && parameter.GetProperty("required").GetBoolean());
        Assert.Equal(new[] { "Idempotency-Key", "If-Match" }, headers.Select(parameter => parameter.GetProperty("name").GetString()).Order().ToArray());
        Assert.True(attest.GetProperty("responses").TryGetProperty("200", out _));
    }
}

/// <summary>
/// ADR-36 (EV04, decisions D2/D4) against PostgreSQL: an Unverified or Conflict line never becomes a shared observation until the owner
/// edits or attests its amount; history (NotAssessed) keeps its eligibility; the eligibility-v2 rule change never creates a second
/// source for a line; the attestation is workspace-scoped, versioned and idempotent. Synthetic data only.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class PriceGatingTests(IdentityDatabase factory)
{
    private const string LegacyRule = "price-norm-v1+eligibility-v1";

    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private sealed record Catalog(Guid Store, Guid Product, Guid Format, string Name);
    private sealed record Draft(Guid Receipt, Guid Id, Guid Line, long Version);

    [PostgresFact]
    public async Task Unverified_line_stays_private_after_a_resave_and_is_published_only_after_the_owner_attests_it()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            var draft = await NewReceiptAsync(a, catalog);
            Assert.Equal("Manual", (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Unverified);

            // The editor sends every line on each save: the unchanged amount keeps the line Unverified.
            draft = await ResaveAsync(a, catalog, draft, "3.00");
            Assert.Equal("Unverified", (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());

            var (revision, receiptVersion) = await ConfirmAsync(a, draft);
            var pending = Assert.Single(await SourcesAsync(draft.Receipt));
            Assert.Equal((PriceSourceStatus.PendingReview, "AmountAssociationUnverified", null, PricePublicationPolicy.RuleVersion),
                (pending.Status, pending.Reason, pending.ObservationId, pending.RuleVersion));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            var published = await GetAsync(a, $"/api/v1/receipts/{draft.Receipt}/revisions/{revision}");
            Assert.Contains("\"amountAssociation\":\"Unverified\"", published.GetRawText(), StringComparison.Ordinal);

            // A later grant or backfill re-evaluates and still keeps it private.
            await DecideAsync(a, "Price", true);
            Assert.Equal(PriceSourceStatus.PendingReview, Assert.Single(await SourcesAsync(draft.Receipt)).Status);

            // Revision draft: the association travels with the line; the owner attests it.
            var next = await ReviseAsync(a, draft, receiptVersion);
            Assert.Equal("Unverified", (await LineAsync(a, next)).GetProperty("amountAssociation").GetString());

            // Another workspace cannot even see the draft; a missing or stale version is refused.
            using (var foreign = await AttestAsync(peer, next, next.Version)) Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using (var stale = await AttestAsync(a, next, next.Version + 7)) Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            using (var unversioned = await AttestAsync(a, next, null)) Assert.Equal((HttpStatusCode)428, unversioned.StatusCode);
            using (var unknownLine = await AttestAsync(a, next with { Line = Guid.NewGuid() }, next.Version))
                Assert.Equal(HttpStatusCode.NotFound, unknownLine.StatusCode);

            var key = Guid.NewGuid().ToString("N");
            using var attested = await AttestAsync(a, next, next.Version, key);
            Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
            var result = await BodyAsync(attested);
            Assert.Equal(("Attested", true, next.Version + 1), (result.GetProperty("amountAssociation").GetString(),
                result.GetProperty("changed").GetBoolean(), result.GetProperty("draftVersion").GetInt64()));

            // Replay with the same key returns the stored result; a new attestation of an attested line is a no-op.
            using (var replay = await AttestAsync(a, next, next.Version, key))
                Assert.Equal(result.GetRawText(), (await BodyAsync(replay)).GetRawText());
            using (var again = await AttestAsync(a, next, next.Version + 1))
            {
                var noOp = await BodyAsync(again);
                Assert.Equal((false, next.Version + 1), (noOp.GetProperty("changed").GetBoolean(), noOp.GetProperty("draftVersion").GetInt64()));
            }
            Assert.Equal("Attested", (await LineAsync(a, next)).GetProperty("amountAssociation").GetString());

            await ConfirmAsync(a, next with { Version = next.Version + 1 }, basePublishedRevisionId: revision);
            var sources = await SourcesAsync(draft.Receipt);
            Assert.Equal(2, sources.Count);
            Assert.Equal(PriceSourceStatus.Withdrawn, Assert.Single(sources, row => row.RevisionId == revision).Status);
            var live = Assert.Single(sources, row => row.Status == PriceSourceStatus.Published);
            Assert.Equal(("Eligible", PricePublicationPolicy.RuleVersion), (live.Reason, live.RuleVersion));
            Assert.Single(await ObservationsAsync(catalog.Product));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task Conflict_line_is_published_after_the_owner_edits_its_amount_and_a_verified_line_needs_no_attestation()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            var conflict = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(conflict, LineAmountAssociation.Conflict);
            conflict = await ResaveAsync(a, catalog, conflict, "3.10");
            Assert.Equal("Manual", (await LineAsync(a, conflict)).GetProperty("amountAssociation").GetString());
            await ConfirmAsync(a, conflict);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(Assert.Single(await SourcesAsync(conflict.Receipt))));

            var verified = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(verified, LineAmountAssociation.Verified);
            using (var refused = await AttestAsync(a, verified, verified.Version)) Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            await ConfirmAsync(a, verified);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(Assert.Single(await SourcesAsync(verified.Receipt))));

            // A Conflict line whose amount was dropped cannot be attested: the owner must enter the amount.
            var empty = await NewReceiptAsync(a, catalog);
            await ExecuteAsync("""
                UPDATE personal.receipt_line_versions SET amount_association = 'Conflict', manual_line_amount = NULL, printed_amount = NULL
                WHERE snapshot_id = @draft AND NOT is_published
                """, ("draft", empty.Id));
            using (var missing = await AttestAsync(a, empty, empty.Version)) Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task A_conflict_line_stays_pending_review_without_an_observation_and_a_verified_line_is_published()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            // A misassociated line (the amount is printed on another row) confirmed as is: private, with its reason, no observation.
            var conflict = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(conflict, LineAmountAssociation.Conflict);
            await ConfirmAsync(a, conflict);
            var pending = Assert.Single(await SourcesAsync(conflict.Receipt));
            Assert.Equal((PriceSourceStatus.PendingReview, "AmountAssociationUnverified", null),
                (pending.Status, pending.Reason, pending.ObservationId));
            Assert.Empty(await ObservationsAsync(catalog.Product));

            // A verified line confirmed with the general opt-in on is published.
            var verified = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(verified, LineAmountAssociation.Verified);
            await ConfirmAsync(a, verified);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(Assert.Single(await SourcesAsync(verified.Receipt))));
            Assert.Single(await ObservationsAsync(catalog.Product));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task History_keeps_its_eligibility_and_the_rule_change_never_creates_a_second_source_for_a_line()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", false);
        try
        {
            // A line confirmed before EV: NotAssessed, its source created under eligibility-v1 while the opt-in was off.
            var legacy = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(legacy, LineAmountAssociation.NotAssessed);
            await ConfirmAsync(a, legacy);
            var before = Assert.Single(await SourcesAsync(legacy.Receipt));
            Assert.Equal(PriceSourceStatus.PendingAuthorization, before.Status);
            await ExecuteAsync("UPDATE personal.price_observation_sources SET rule_version = @rule WHERE id = @id",
                ("rule", LegacyRule), ("id", before.Id));

            // A line confirmed before the projection existed: no source at all (backfill creates it under the current rule).
            var orphan = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(orphan, LineAmountAssociation.NotAssessed);
            await ConfirmAsync(a, orphan);
            await ExecuteAsync("DELETE FROM personal.price_observation_sources WHERE receipt_id = @receipt", ("receipt", orphan.Receipt));

            // Grant (backfill + re-evaluation), twice: one source per line, published once, the legacy one under its own rule.
            await DecideAsync(a, "Price", true);
            await DecideAsync(a, "Price", true);
            var kept = Assert.Single(await SourcesAsync(legacy.Receipt));
            Assert.Equal((before.Id, PriceSourceStatus.Published, "Eligible", LegacyRule), (kept.Id, kept.Status, kept.Reason, kept.RuleVersion));
            var created = Assert.Single(await SourcesAsync(orphan.Receipt));
            Assert.Equal((PriceSourceStatus.Published, PricePublicationPolicy.RuleVersion), (created.Status, created.RuleVersion));
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count);
            await AssertInvariantsAsync();

            // Revoke withdraws, grant reactivates the same observations: idempotent, still no parallel source.
            await DecideAsync(a, "Price", false);
            Assert.All(await ObservationsAsync(catalog.Product), row => Assert.False(row.IsActive));
            await DecideAsync(a, "Price", true);
            Assert.Equal(kept.ObservationId, Assert.Single(await SourcesAsync(legacy.Receipt)).ObservationId);
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count(row => row.IsActive));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync(); }
    }

    // ---- ADR-36 addendum (2026-12-09): automatic publication suspended (deploy default) ---------------------------

    [PostgresFact]
    public async Task Suspended_extracted_amounts_reach_the_market_only_after_the_owner_attests_them_line_by_line()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        factory.PricePublication.TrustExtractedAmounts = false;
        await DecideAsync(a, "Price", true);
        try
        {
            var verified = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(verified, LineAmountAssociation.Verified);
            var line = await LineAsync(a, verified);
            Assert.Equal(("Verified", true), (line.GetProperty("amountAssociation").GetString(), line.GetProperty("amountAttestationAvailable").GetBoolean()));
            // Review F4: the confirmation block shows what would be shared, from the values the projection reads (server-side).
            var shared = line.GetProperty("sharedPrice");
            Assert.Equal(("3.00", "1", "piece"), (shared.GetProperty("amount").GetString(), shared.GetProperty("quantity").GetString(),
                shared.GetProperty("saleUnit").GetString()));
            Assert.False(line.GetProperty("sharedPriceHeldForAdjustment").GetBoolean());

            // Confirmation, grant (backfill + re-evaluation) and the owner's "Rivaluta": a Verified amount stays private every time.
            var (revision, receiptVersion) = await ConfirmAsync(a, verified);
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended, (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(verified.Receipt))));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            await DecideAsync(a, "Price", true);
            using (var reevaluated = await SendAsync(a, HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate",
                       new { receiptIds = new[] { verified.Receipt } }))
                Assert.True(reevaluated.StatusCode == HttpStatusCode.OK, await reevaluated.Content.ReadAsStringAsync());
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended, (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(verified.Receipt))));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            var publishedLine = (await GetAsync(a, $"/api/v1/receipts/{verified.Receipt}/revisions/{revision}")).GetProperty("lines")[0].GetProperty("line");
            Assert.True(publishedLine.GetProperty("amountAttestationAvailable").GetBoolean());

            // Revision draft: the owner compares the line with the photo and attests it; only then the confirmation publishes it.
            var next = await ReviseAsync(a, verified, receiptVersion);
            Assert.True((await LineAsync(a, next)).GetProperty("amountAttestationAvailable").GetBoolean());
            using (var attested = await AttestAsync(a, next, next.Version))
            {
                Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
                var body = await BodyAsync(attested);
                Assert.Equal(("Attested", true), (body.GetProperty("amountAssociation").GetString(), body.GetProperty("changed").GetBoolean()));
            }
            var after = await LineAsync(a, next);
            Assert.Equal(("Attested", false), (after.GetProperty("amountAssociation").GetString(), after.GetProperty("amountAttestationAvailable").GetBoolean()));
            var (second, _) = await ConfirmAsync(a, next with { Version = next.Version + 1 }, basePublishedRevisionId: revision);
            var live = Assert.Single(await SourcesAsync(verified.Receipt), row => row.Status == PriceSourceStatus.Published);
            Assert.Equal((second, "Eligible"), (live.RevisionId, live.Reason));
            Assert.True(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            // The persisted audit names the owner who gave the word, linked to the revision that published it.
            var audit = Assert.Single(await AuditAsync(verified.Receipt));
            Assert.Equal((factory.AccountA.Id, (Guid?)second), (audit.ActorId, audit.RevisionId));

            // History (NotAssessed) is held the same way; an amount the owner typed (Manual) is published as before.
            var history = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(history, LineAmountAssociation.NotAssessed);
            await ConfirmAsync(a, history);
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended),
                Pair(Assert.Single(await SourcesAsync(history.Receipt))));
            var manual = await NewReceiptAsync(a, catalog);
            var typed = await LineAsync(a, manual);
            Assert.Equal(("Manual", false), (typed.GetProperty("amountAssociation").GetString(), typed.GetProperty("amountAttestationAvailable").GetBoolean()));
            Assert.False(typed.TryGetProperty("sharedPrice", out var none) && none.ValueKind != JsonValueKind.Null);
            await ConfirmAsync(a, manual);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(Assert.Single(await SourcesAsync(manual.Receipt))));
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count(row => row.IsActive));
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync();
        }
    }

    [PostgresFact]
    public async Task The_option_reaches_existing_prices_on_the_next_backfill_and_turning_it_back_on_reactivates_the_same_observation()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            // Published under eligibility-v2 (option on): a Verified line and an owner-entered one.
            var verified = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(verified, LineAmountAssociation.Verified);
            await ConfirmAsync(a, verified);
            var manual = await NewReceiptAsync(a, catalog);
            await ConfirmAsync(a, manual);
            var before = Assert.Single(await SourcesAsync(verified.Receipt));
            Assert.Equal(PriceSourceStatus.Published, before.Status);
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count(row => row.IsActive));

            // Deploy with the default: the backfill of --migrate/--backfill-prices (grant path) withdraws the Verified price only.
            factory.PricePublication.TrustExtractedAmounts = false;
            await DecideAsync(a, "Price", true);
            var held = Assert.Single(await SourcesAsync(verified.Receipt));
            Assert.Equal((before.Id, PriceSourceStatus.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended, before.ObservationId),
                (held.Id, held.Status, held.Reason, held.ObservationId));
            Assert.False(Assert.Single(await ObservationsAsync(catalog.Product), row => row.Id == before.ObservationId).IsActive);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(Assert.Single(await SourcesAsync(manual.Receipt))));
            Assert.Single(await ObservationsAsync(catalog.Product), row => row.IsActive);
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();

            // Rollback: option on again plus the backfill reactivates the same source and observation, no duplicate.
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", true);
            var again = Assert.Single(await SourcesAsync(verified.Receipt));
            Assert.Equal((before.Id, PriceSourceStatus.Published, before.ObservationId), (again.Id, again.Status, again.ObservationId));
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count);
            Assert.All(await ObservationsAsync(catalog.Product), row => Assert.True(row.IsActive));
            await AssertInvariantsAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync();
        }
    }

    [PostgresFact]
    public async Task A_suspended_attestation_belongs_to_its_amount_and_the_owner_cannot_attest_another_workspace_line()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        factory.PricePublication.TrustExtractedAmounts = false;
        try
        {
            var draft = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Verified);
            using (var foreign = await AttestAsync(peer, draft, draft.Version)) Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using (var stale = await AttestAsync(a, draft, draft.Version + 3)) Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            using (var attested = await AttestAsync(a, draft, draft.Version)) Assert.Equal(HttpStatusCode.OK, attested.StatusCode);

            // A plain re-save keeps the attestation of the unchanged amount; a different amount is the owner's own entry (Manual).
            draft = await ResaveAsync(a, catalog, draft with { Version = draft.Version + 1 }, "3.00");
            Assert.Equal("Attested", (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());
            draft = await ResaveAsync(a, catalog, draft, "3.40");
            var changed = await LineAsync(a, draft);
            Assert.Equal(("Manual", false), (changed.GetProperty("amountAssociation").GetString(), changed.GetProperty("amountAttestationAvailable").GetBoolean()));

            // A Verified line without an amount cannot be attested: the owner types the amount (422, as for Conflict).
            var empty = await NewReceiptAsync(a, catalog);
            await ExecuteAsync("""
                UPDATE personal.receipt_line_versions SET amount_association = 'Verified', manual_line_amount = NULL, printed_amount = NULL
                WHERE snapshot_id = @draft AND NOT is_published
                """, ("draft", empty.Id));
            using (var missing = await AttestAsync(a, empty, empty.Version)) Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);

            // With the option on the eligibility-v2 rule is back: a Verified line needs no attestation (409) and offers none.
            factory.PricePublication.TrustExtractedAmounts = true;
            var trusted = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(trusted, LineAmountAssociation.Verified);
            Assert.False((await LineAsync(a, trusted)).GetProperty("amountAttestationAvailable").GetBoolean());
            using (var notRequired = await AttestAsync(a, trusted, trusted.Version)) Assert.Equal(HttpStatusCode.Conflict, notRequired.StatusCode);
        }
        finally { factory.PricePublication.TrustExtractedAmounts = true; await WithdrawLeftoversAsync(); }
    }

    /// <summary>
    /// Invariant of the suspension (ADR-36 addendum, review 2026-12-09 F1/F2), for the workspace under test; the same query is in
    /// runbook §13. The label is not enough: every Published source must share exactly the amount its line shows, that amount must be
    /// the owner's (Manual with an owner amount, or Attested with its persisted attestation) and no line discount may change it.
    /// </summary>
    private async Task AssertOnlyOwnerAmountsPublishedAsync()
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""
            {OwnerAmountViolations}
              AND s.workspace_id = @workspace
            """, connection);
        command.Parameters.AddWithValue("workspace", factory.AccountA.WorkspaceId!.Value);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>Published sources whose shared amount is not exactly the owner's word (runbook §13, «Verifica»).</summary>
    private const string OwnerAmountViolations = """
        SELECT count(*)
        FROM personal.price_observation_sources s
        JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
        LEFT JOIN pricing.price_observations o ON o.id = s.observation_id
        WHERE s.status = 'Published'
          AND NOT (
            o.market_comparable_amount IS NOT DISTINCT FROM coalesce(l.manual_line_amount, l.printed_amount)
            AND NOT EXISTS (SELECT 1 FROM personal.economic_components c
                WHERE c.snapshot_id = l.snapshot_id AND c.is_published AND c.kind <> 'Base' AND c.line_version_id = l.id)
            AND ((l.amount_association = 'Manual' AND l.manual_line_amount IS NOT NULL)
              OR (l.amount_association = 'Attested' AND EXISTS (SELECT 1 FROM personal.receipt_amount_attestation_audit a
                  WHERE a.receipt_id = l.receipt_id AND a.line_identity_id = l.line_identity_id AND a.decision = 'Attested'))))
        """;

    // ---- Review 2026-12-09 F1: clearing an owner amount never publishes the extracted amount it falls back to ----------

    [PostgresTheory]
    [InlineData(false, LineAmountAssociation.Verified)]
    [InlineData(false, LineAmountAssociation.Attested)]
    [InlineData(true, LineAmountAssociation.Conflict)]
    [InlineData(true, LineAmountAssociation.Verified)]
    public async Task Clearing_the_owner_amount_makes_the_extracted_amount_unverified_again_in_both_modes(bool trusted, LineAmountAssociation extracted)
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        factory.PricePublication.TrustExtractedAmounts = trusted;
        await DecideAsync(a, "Price", true);
        try
        {
            // An extracted line: printed 3.00, no owner amount (Attested: the owner already confirmed that printed amount).
            var draft = await NewReceiptAsync(a, catalog);
            await ExecuteAsync("""
                UPDATE personal.receipt_line_versions SET printed_amount = 3.00, manual_line_amount = NULL, amount_association = @value
                WHERE snapshot_id = @draft AND NOT is_published
                """, ("value", extracted.ToString()), ("draft", draft.Id));
            Assert.Equal(extracted.ToString(), (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());

            // The owner types 2.50 (Manual), then clears the field: the line shows the extracted 3.00 again, nobody's word on it.
            draft = await ResaveAsync(a, catalog, draft, "2.50");
            Assert.Equal("Manual", (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());
            draft = await ResaveAsync(a, catalog, draft, null, declaredTotal: "3.00");
            var cleared = await LineAsync(a, draft);
            Assert.Equal(("3.00", "Unverified", true), (cleared.GetProperty("lineAmount").GetString(),
                cleared.GetProperty("amountAssociation").GetString(), cleared.GetProperty("amountAttestationAvailable").GetBoolean()));

            // A plain re-save of the shown amount does not lift it either; the confirmation keeps the price private.
            draft = await ResaveAsync(a, catalog, draft, "3.00");
            Assert.Equal("Unverified", (await LineAsync(a, draft)).GetProperty("amountAssociation").GetString());
            await ConfirmAsync(a, draft);
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.AmountAssociationUnverified, (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(draft.Receipt))));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync();
        }
    }

    [PostgresFact]
    public async Task A_stored_manual_line_showing_its_extracted_amount_is_withdrawn_by_the_backfill_and_read_as_unverified()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            // Published before the fix (the old clearing rule): Manual label, no owner amount, the extracted amount shared.
            var draft = await NewReceiptAsync(a, catalog);
            await ConfirmAsync(a, draft);
            var published = Assert.Single(await SourcesAsync(draft.Receipt));
            Assert.Equal(PriceSourceStatus.Published, published.Status);
            // Fixture only: published lines are immutable (trigger); the superuser test session bypasses it for this one update.
            await ExecuteAsync("""
                SET session_replication_role = replica;
                UPDATE personal.receipt_line_versions SET printed_amount = manual_line_amount, manual_line_amount = NULL
                WHERE receipt_id = @receipt;
                SET session_replication_role = origin;
                """, ("receipt", draft.Receipt));

            // The SQL check of runbook §13 sees it, the label-only check did not; the next backfill withdraws it in either mode.
            await using (var connection = new NpgsqlConnection(factory.Connection))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"{OwnerAmountViolations} AND s.receipt_id = @receipt", connection);
                command.Parameters.AddWithValue("receipt", draft.Receipt);
                Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
            }
            await DecideAsync(a, "Price", true);
            Assert.Equal((published.Id, PriceSourceStatus.PendingReview, PriceSourceReasons.AmountAssociationUnverified),
                (Assert.Single(await SourcesAsync(draft.Receipt)).Id, Assert.Single(await SourcesAsync(draft.Receipt)).Status,
                    Assert.Single(await SourcesAsync(draft.Receipt)).Reason));
            Assert.All(await ObservationsAsync(catalog.Product), row => Assert.False(row.IsActive));
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();
        }
        finally { await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task A_draft_manual_line_showing_its_extracted_amount_offers_the_attestation_and_a_resave_stores_it_unverified()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        try
        {
            var draft = await NewReceiptAsync(a, catalog);
            await ExecuteAsync("""
                UPDATE personal.receipt_line_versions SET printed_amount = 3.00, manual_line_amount = NULL, amount_association = 'Manual'
                WHERE snapshot_id = @draft AND NOT is_published
                """, ("draft", draft.Id));
            var line = await LineAsync(a, draft);
            Assert.Equal(("Unverified", true), (line.GetProperty("amountAssociation").GetString(), line.GetProperty("amountAttestationAvailable").GetBoolean()));
            draft = await ResaveAsync(a, catalog, draft, "3.00");
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(LineAmountAssociation.Unverified, (await db.ReceiptLineVersions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(row => row.SnapshotId == draft.Id && !row.IsPublished)).AmountAssociation);
        }
        finally { await WithdrawLeftoversAsync(); }
    }

    // ---- Review 2026-12-09 F2: a line discount keeps the price private while extracted amounts are not trusted ---------

    [PostgresFact]
    public async Task Suspended_mode_keeps_a_line_with_a_discount_private_without_blocking_the_ledger_and_the_option_lifts_it()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        factory.PricePublication.TrustExtractedAmounts = false;
        await DecideAsync(a, "Price", true);
        try
        {
            // The owner typed 3.00 (Manual); the extraction attached a general discount of -1.80; the receipt total is 1.20.
            var draft = await NewReceiptAsync(a, catalog, declaredTotal: "1.20");
            await AddLineDiscountAsync(draft, -1.80m);
            var line = await LineAsync(a, draft);
            Assert.Equal((true, false), (line.GetProperty("sharedPriceHeldForAdjustment").GetBoolean(), line.GetProperty("amountAttestationAvailable").GetBoolean()));
            Assert.False(line.TryGetProperty("sharedPrice", out var price) && price.ValueKind != JsonValueKind.Null);

            // No attestation either: it would not change the outcome (409, nothing written).
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Verified);
            using (var refused = await AttestAsync(a, draft, draft.Version))
            {
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                Assert.Contains("price_held_for_adjustment", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            Assert.Empty(await AuditAsync(draft.Receipt));
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Manual);

            // The receipt is confirmed and reconciled as usual (ledger untouched); only the shared price is held.
            var (revision, _) = await ConfirmAsync(a, draft);
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.DiscountPublicationSuspended, (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(draft.Receipt))));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            var revisionView = await GetAsync(a, $"/api/v1/receipts/{draft.Receipt}/revisions/{revision}");
            Assert.Equal("Reconciled", revisionView.GetProperty("reconciliationStatus").GetString());
            Assert.True(revisionView.GetProperty("lines")[0].GetProperty("line").GetProperty("sharedPriceHeldForAdjustment").GetBoolean());

            // Option on plus the backfill: exactly eligibility-v2 (a general promotion price); off again: the same observation is deactivated.
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", true);
            var live = Assert.Single(await SourcesAsync(draft.Receipt));
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(live));
            var observation = Assert.Single(await ObservationsAsync(catalog.Product));
            Assert.Equal((true, PromotionKind.GeneralPromotion, 1.20m), (observation.IsActive, observation.PromotionKind, observation.MarketComparableAmount));
            Assert.False((await LineAsync(a, draft)).TryGetProperty("sharedPriceHeldForAdjustment", out var held) && held.GetBoolean());
            factory.PricePublication.TrustExtractedAmounts = false;
            await DecideAsync(a, "Price", true);
            Assert.Equal((live.Id, PriceSourceStatus.PendingReview, PriceSourceReasons.DiscountPublicationSuspended, live.ObservationId),
                (Assert.Single(await SourcesAsync(draft.Receipt)).Id, Assert.Single(await SourcesAsync(draft.Receipt)).Status,
                    Assert.Single(await SourcesAsync(draft.Receipt)).Reason, Assert.Single(await SourcesAsync(draft.Receipt)).ObservationId));
            Assert.False(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            Assert.Empty((await GetAsync(peer, $"/api/v1/market/prices?productId={catalog.Product}&promo=Any")).GetProperty("items").EnumerateArray());
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync();
        }
    }

    // ---- Re-review 2026-12-10 N1: a rounding tied to the line keeps the price private while extracted amounts are not trusted -----

    [PostgresTheory]
    [InlineData("-1.80", "1.20")]
    [InlineData("0.40", "3.40")]
    public async Task Suspended_mode_keeps_a_line_with_a_rounding_private_and_the_option_lifts_it(string rounding, string total)
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        factory.PricePublication.TrustExtractedAmounts = false;
        await DecideAsync(a, "Price", true);
        try
        {
            // The owner typed 3.00 (Manual); the extraction tied a counted rounding to the line; the receipt total follows the net.
            var draft = await NewReceiptAsync(a, catalog, declaredTotal: total);
            await AddLineComponentAsync(draft, "Rounding", decimal.Parse(rounding, System.Globalization.CultureInfo.InvariantCulture), "Unknown");
            var line = await LineAsync(a, draft);
            Assert.Equal((true, false), (line.GetProperty("sharedPriceHeldForAdjustment").GetBoolean(), line.GetProperty("amountAttestationAvailable").GetBoolean()));
            Assert.False(line.TryGetProperty("sharedPrice", out var price) && price.ValueKind != JsonValueKind.Null);

            await SetDraftAssociationAsync(draft, LineAmountAssociation.Verified);
            using (var refused = await AttestAsync(a, draft, draft.Version))
            {
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                Assert.Contains("price_held_for_adjustment", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            Assert.Empty(await AuditAsync(draft.Receipt));
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Manual);

            // Confirmed and reconciled as usual; before the fix this published the net as the owner's regular price.
            var (revision, _) = await ConfirmAsync(a, draft);
            Assert.Equal((PriceSourceStatus.PendingReview, PriceSourceReasons.AdjustmentPublicationSuspended, (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(draft.Receipt))));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            Assert.Empty((await GetAsync(peer, $"/api/v1/market/prices?productId={catalog.Product}")).GetProperty("items").EnumerateArray());
            var revisionView = await GetAsync(a, $"/api/v1/receipts/{draft.Receipt}/revisions/{revision}");
            Assert.Equal("Reconciled", revisionView.GetProperty("reconciliationStatus").GetString());
            Assert.True(revisionView.GetProperty("lines")[0].GetProperty("line").GetProperty("sharedPriceHeldForAdjustment").GetBoolean());
            await AssertOnlyOwnerAmountsPublishedAsync();

            // Option on plus the backfill: eligibility-v2 unchanged (the net is published); off again: the same observation is deactivated.
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", true);
            var live = Assert.Single(await SourcesAsync(draft.Receipt));
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), Pair(live));
            Assert.Equal(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture),
                Assert.Single(await ObservationsAsync(catalog.Product)).MarketComparableAmount);
            factory.PricePublication.TrustExtractedAmounts = false;
            await DecideAsync(a, "Price", true);
            var held = Assert.Single(await SourcesAsync(draft.Receipt));
            Assert.Equal((live.Id, PriceSourceStatus.PendingReview, PriceSourceReasons.AdjustmentPublicationSuspended, live.ObservationId),
                (held.Id, held.Status, held.Reason, held.ObservationId));
            Assert.False(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            await AssertInvariantsAsync();
            await AssertOnlyOwnerAmountsPublishedAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await AssertNoStaleAuthorizationAsync(); await WithdrawLeftoversAsync();
        }
    }

    /// <summary>Fixture only (as in MarketPriceTests): a Base component of the line plus a general Discount attached to it, in the draft.</summary>
    private Task AddLineDiscountAsync(Draft draft, decimal discount) => AddLineComponentAsync(draft, "Discount", discount, "General");

    /// <summary>Fixture only: a Base component of the line plus one counted component of the given kind attached to it, in the draft.</summary>
    private async Task AddLineComponentAsync(Draft draft, string kind, decimal amount, string attribution)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var line = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.SnapshotId == draft.Id && !row.IsPublished);
        var workspace = line.WorkspaceId;
        var fragment = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO personal.raw_printed_fragments (id, workspace_id, receipt_id, snapshot_id, is_published, origin, sequence, raw_text, kind)
            VALUES ({fragment}, {workspace}, {draft.Receipt}, {draft.Id}, false, 'Manual', 100, {kind.ToUpperInvariant()}, {kind})
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO personal.economic_components (id, workspace_id, receipt_id, snapshot_id, is_published, primary_source_fragment_id, line_version_id,
                event_key, kind, signed_amount, inclusion, attribution)
            VALUES ({Guid.NewGuid()}, {workspace}, {draft.Receipt}, {draft.Id}, false, {line.ManualSourceFragmentId}, {line.Id},
                'fixture-base', 'Base', {line.ManualLineAmount ?? line.PrintedAmount}, 'Counted', 'Unknown'),
                ({Guid.NewGuid()}, {workspace}, {draft.Receipt}, {draft.Id}, false, {fragment}, {line.Id},
                'fixture-adjustment', {kind}, {amount}, 'Counted', {attribution})
            """);
    }

    private static (PriceSourceStatus, string?, Guid?) Triple(PriceObservationSource source) => (source.Status, source.Reason, source.ObservationId);

    // ---- Persisted audit of the manual amount confirmations (ADR-36) ---------------------------------------------

    [PostgresFact]
    public async Task An_attestation_writes_one_audit_row_once_and_the_confirmation_links_it_to_its_revision_only_once()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        try
        {
            var first = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(first, LineAmountAssociation.Unverified);
            var (revision, receiptVersion) = await ConfirmAsync(a, first);
            var next = await ReviseAsync(a, first, receiptVersion);
            Assert.Empty(await AuditAsync(first.Receipt));

            var key = Guid.NewGuid().ToString("N");
            var before = DateTimeOffset.UtcNow;
            using (var attested = await AttestAsync(a, next, next.Version, key)) Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
            var after = DateTimeOffset.UtcNow;

            var row = Assert.Single(await AuditAsync(first.Receipt));
            Assert.Equal((factory.AccountA.WorkspaceId, factory.AccountA.Id, next.Id, next.Version + 1, next.Line, AmountAttestationDecision.Attested, (Guid?)null),
                ((Guid?)row.WorkspaceId, row.ActorId, row.DraftId, row.DraftVersion, row.LineIdentityId, row.Decision, row.RevisionId));
            Assert.InRange(row.CreatedAt, before.AddSeconds(-1), after.AddSeconds(1));

            // Replay with the same key and a new attestation of the attested line add nothing.
            using (var replay = await AttestAsync(a, next, next.Version, key)) Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using (var again = await AttestAsync(a, next, next.Version + 1)) Assert.False((await BodyAsync(again)).GetProperty("changed").GetBoolean());
            Assert.Equal(row.Id, Assert.Single(await AuditAsync(first.Receipt)).Id);

            // The structured log keeps its event, with ids and time only: no amount, no description.
            var logged = Assert.Single(factory.AttestationLog.For(first.Receipt));
            Assert.Equal(new[] { "ActorId", "At", "DraftId", "LineIdentityId", "ReceiptId" },
                logged.State.Keys.Where(name => name != "{OriginalFormat}").Order(StringComparer.Ordinal).ToArray());
            Assert.DoesNotContain(catalog.Name, logged.Message, StringComparison.Ordinal);

            // Confirming the draft links the row, once, to the revision that publishes the attested line.
            var (second, receiptVersion2) = await ConfirmAsync(a, next with { Version = next.Version + 1 }, basePublishedRevisionId: revision);
            Assert.NotEqual(revision, second);
            Assert.Equal(second, Assert.Single(await AuditAsync(first.Receipt)).RevisionId);

            // The next revision draft inherits the Attested line without a new attestation: no new row, the old link stays.
            var third = await ReviseAsync(a, next, receiptVersion2);
            await ConfirmAsync(a, third, basePublishedRevisionId: second);
            var linked = Assert.Single(await AuditAsync(first.Receipt));
            Assert.Equal((row.Id, (Guid?)second), (linked.Id, linked.RevisionId));

            // The database keeps the row append-only: nothing changes, not even the link once it is set.
            foreach (var change in new[] { "SET actor_id = workspace_id", "SET draft_version = draft_version + 1", "SET revision_id = NULL", "SET created_at = now()" })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                    ExecuteAsync($"UPDATE personal.receipt_amount_attestation_audit {change} WHERE id = @id", ("id", row.Id)));
                Assert.Equal("ck_receipt_amount_attestation_audit_immutable", refused.ConstraintName);
            }
        }
        finally { await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task Refused_and_no_op_attestations_write_no_audit_row()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        try
        {
            var draft = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Unverified);
            using (var foreign = await AttestAsync(peer, draft, draft.Version)) Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using (var stale = await AttestAsync(a, draft, draft.Version + 7)) Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            using (var unversioned = await AttestAsync(a, draft, null)) Assert.Equal((HttpStatusCode)428, unversioned.StatusCode);
            using (var unknownLine = await AttestAsync(a, draft with { Line = Guid.NewGuid() }, draft.Version)) Assert.Equal(HttpStatusCode.NotFound, unknownLine.StatusCode);

            // amount_attestation_not_required (Verified) and amount_required (Conflict without an amount).
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Verified);
            using (var notRequired = await AttestAsync(a, draft, draft.Version)) Assert.Equal(HttpStatusCode.Conflict, notRequired.StatusCode);
            await ExecuteAsync("""
                UPDATE personal.receipt_line_versions SET amount_association = 'Conflict', manual_line_amount = NULL, printed_amount = NULL
                WHERE snapshot_id = @draft AND NOT is_published
                """, ("draft", draft.Id));
            using (var missing = await AttestAsync(a, draft, draft.Version)) Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);

            // An attestation of an already eligible (Manual) line is a no-op as well.
            var manual = await NewReceiptAsync(a, catalog);
            using (var noOp = await AttestAsync(a, manual, manual.Version)) Assert.False((await BodyAsync(noOp)).GetProperty("changed").GetBoolean());

            Assert.Empty(await AuditAsync(draft.Receipt));
            Assert.Empty(await AuditAsync(manual.Receipt));
            Assert.Empty(factory.AttestationLog.For(draft.Receipt));
            Assert.Empty(factory.AttestationLog.For(manual.Receipt));
        }
        finally { await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task A_cancelled_draft_or_a_changed_amount_keeps_the_audit_row_without_a_revision()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        try
        {
            // Cancelled draft: the row stays, never linked.
            var first = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(first, LineAmountAssociation.Unverified);
            var (revision, receiptVersion) = await ConfirmAsync(a, first);
            var cancelled = await ReviseAsync(a, first, receiptVersion);
            using (var attested = await AttestAsync(a, cancelled, cancelled.Version)) Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
            long afterCancel;
            using (var cancel = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{first.Receipt}/drafts/{cancelled.Id}/cancel",
                       new { reason = "Synthetic cancel" }, cancelled.Version + 1))
            {
                Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
                afterCancel = (await BodyAsync(cancel)).GetProperty("receiptVersion").GetInt64();
            }
            var kept = Assert.Single(await AuditAsync(first.Receipt));
            Assert.Equal((cancelled.Id, (Guid?)null), (kept.DraftId, kept.RevisionId));

            // Attested, then the owner changes the amount (Manual): the published line is no longer Attested, so no link.
            var edited = await ReviseAsync(a, first, afterCancel);
            using (var attested = await AttestAsync(a, edited, edited.Version)) Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
            edited = await ResaveAsync(a, catalog, edited with { Version = edited.Version + 1 }, "3.50");
            Assert.Equal("Manual", (await LineAsync(a, edited)).GetProperty("amountAssociation").GetString());
            await ConfirmAsync(a, edited, basePublishedRevisionId: revision);
            var rows = await AuditAsync(first.Receipt);
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Null(row.RevisionId));
        }
        finally { await WithdrawLeftoversAsync(); }
    }

    [PostgresFact]
    public async Task Audit_rows_are_private_to_their_workspace_in_the_model_and_in_the_database()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var catalog = await SetupCatalogAsync(b);
        try
        {
            var draft = await NewReceiptAsync(a, catalog);
            await SetDraftAssociationAsync(draft, LineAmountAssociation.Unverified);
            using (var attested = await AttestAsync(a, draft, draft.Version)) Assert.Equal(HttpStatusCode.OK, attested.StatusCode);
            var owner = factory.AccountA.WorkspaceId!.Value;
            var peer = factory.PeerWorkspace;

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(peer.WorkspaceId!.Value);
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                Assert.Empty(await db.ReceiptAmountAttestationAudits.Where(row => row.ReceiptId == draft.Receipt).ToListAsync());
                db.ReceiptAmountAttestationAudits.Add(new ReceiptAmountAttestationAudit
                {
                    Id = Guid.NewGuid(), WorkspaceId = owner, ReceiptId = draft.Receipt, DraftId = draft.Id, DraftVersion = 99,
                    LineIdentityId = draft.Line, ActorId = factory.AccountA.Id, Decision = AmountAttestationDecision.Attested, CreatedAt = DateTimeOffset.UtcNow
                });
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(owner);
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                Assert.Single(await db.ReceiptAmountAttestationAudits.Where(row => row.ReceiptId == draft.Receipt).ToListAsync());
            }

            // Even a direct insert cannot attach a row of another workspace to this draft or another workspace's actor to this one.
            const string insert = """
                INSERT INTO personal.receipt_amount_attestation_audit
                    (id, workspace_id, receipt_id, draft_id, draft_version, line_identity_id, actor_id, decision, created_at)
                VALUES (gen_random_uuid(), @workspace, @receipt, @draft, @version, @line, @actor, @decision, now())
                """;
            async Task<string?> InsertAsync(Guid workspace, Guid actor, long version, string decision)
                => (await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(insert, ("workspace", workspace), ("receipt", draft.Receipt),
                    ("draft", draft.Id), ("version", version), ("line", draft.Line), ("actor", actor), ("decision", decision)))).ConstraintName;
            Assert.Equal("fk_receipt_amount_attestation_audit_draft", await InsertAsync(peer.WorkspaceId!.Value, peer.Id, 98, "Attested"));
            Assert.Equal("fk_receipt_amount_attestation_audit_actor", await InsertAsync(owner, peer.Id, 97, "Attested"));
            Assert.Equal("ck_receipt_amount_attestation_audit_decision", await InsertAsync(owner, factory.AccountA.Id, 96, "Rejected"));
            Assert.Equal("ck_receipt_amount_attestation_audit_version", await InsertAsync(owner, factory.AccountA.Id, 0, "Attested"));
            Assert.Single(await AuditAsync(draft.Receipt));
        }
        finally { await WithdrawLeftoversAsync(); }
    }

    private async Task<List<ReceiptAmountAttestationAudit>> AuditAsync(Guid receipt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.ReceiptAmountAttestationAudits.IgnoreQueryFilters().AsNoTracking().Where(row => row.ReceiptId == receipt)
            .OrderBy(row => row.CreatedAt).ToListAsync();
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static (PriceSourceStatus, string?) Pair(PriceObservationSource source) => (source.Status, source.Reason);

    private async Task SetDraftAssociationAsync(Draft draft, LineAmountAssociation association)
        => await ExecuteAsync("UPDATE personal.receipt_line_versions SET amount_association = @value WHERE snapshot_id = @draft AND NOT is_published",
            ("value", association.ToString()), ("draft", draft.Id));

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<List<PriceObservationSource>> SourcesAsync(Guid receipt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservationSources.IgnoreQueryFilters().AsNoTracking().Where(row => row.ReceiptId == receipt).OrderBy(row => row.UpdatedAt).ToListAsync();
    }

    private async Task<List<PriceObservation>> ObservationsAsync(Guid product)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservations.AsNoTracking().Where(row => row.ProductId == product).ToListAsync();
    }

    /// <summary>The global MarketPriceTests invariant: every Published source rests on the current authorized Price authorization of its workspace.</summary>
    private async Task AssertNoStaleAuthorizationAsync()
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM personal.price_observation_sources s WHERE s.status = 'Published' AND NOT EXISTS
                (SELECT 1 FROM personal.contribution_authorizations a WHERE a.workspace_id = s.workspace_id AND a.type = 'Price'
                    AND a.scope_id IS NULL AND a.is_current AND a.is_authorized AND a.id = s.authorization_id)
            """, connection);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>
    /// The fixture accounts are shared with MarketPriceTests, whose race test revokes by raw SQL and expects the workspace to hold no
    /// live source of another test (a later grant would republish them under the new authorization). Withdraw what this test left.
    /// </summary>
    private Task WithdrawLeftoversAsync()
        => ExecuteAsync("""
            UPDATE personal.price_observation_sources SET status = 'Withdrawn', reason = 'TestCleanup'
            WHERE workspace_id = @workspace AND status <> 'Withdrawn'
            """, ("workspace", factory.AccountA.WorkspaceId!.Value));

    /// <summary>The projection invariants (same as MarketPriceTests), plus: no line of a revision has two sources under any rule.</summary>
    private async Task AssertInvariantsAsync()
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     """
                     SELECT count(*) FROM pricing.price_observations o WHERE o.is_active AND NOT EXISTS
                         (SELECT 1 FROM personal.price_observation_sources s WHERE s.observation_id = o.id AND s.status = 'Published')
                     """,
                     """
                     SELECT count(*) FROM personal.price_observation_sources s WHERE s.status = 'Published' AND NOT EXISTS
                         (SELECT 1 FROM pricing.price_observations o WHERE o.id = s.observation_id AND o.is_active)
                     """,
                     """
                     SELECT count(*) FROM (SELECT workspace_id, receipt_id, line_identity_id FROM personal.price_observation_sources
                         WHERE status = 'Published' GROUP BY 1, 2, 3 HAVING count(*) > 1) d
                     """,
                     """
                     SELECT count(*) FROM (SELECT workspace_id, revision_id, line_identity_id FROM personal.price_observation_sources
                         GROUP BY 1, 2, 3 HAVING count(*) > 1) d
                     """,
                     """
                     SELECT count(*) FROM personal.price_observation_sources s JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
                     WHERE s.status = 'Published' AND l.amount_association IN ('Unverified', 'Conflict')
                     """
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }
    }

    private async Task<Catalog> SetupCatalogAsync(Client curator)
    {
        var sfx = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
        var chain = (await CreatedAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena EV04 {sfx}", country = "IT" })).GetProperty("id").GetGuid();
        var store = (await CreatedAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "S" + sfx, address = "Via Prova 2", city = "Prova" }))
            .GetProperty("id").GetGuid();
        var name = $"Articolo EV04 {sfx}";
        var product = (await CreatedAsync(curator, "/api/v1/catalog/products", new { canonicalName = name })).GetProperty("id").GetGuid();
        var format = (await CreatedAsync(curator, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 400m, netUnit = "g", drainedQuantity = 300m, drainedUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" }))
            .GetProperty("id").GetGuid();
        return new Catalog(store, product, format, name);
    }

    private static async Task<Draft> NewReceiptAsync(Client client, Catalog catalog, string declaredTotal = "3.00")
    {
        var body = new
        {
            header = new { storeId = catalog.Store, merchantName = "Synthetic shop", merchantAddress = "Synthetic location", purchaseDate = "2026-11-30",
                currency = "EUR", receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal },
            lines = new[] { new { description = catalog.Name, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.00", lineAmount = "3.00",
                resolutionChange = true, productId = (Guid?)catalog.Product, formatId = (Guid?)catalog.Format } }
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await BodyAsync(response);
        var receipt = created.GetProperty("receiptId").GetGuid();
        var draft = created.GetProperty("draftId").GetGuid();
        var view = await GetAsync(client, $"/api/v1/receipts/{receipt}/drafts/{draft}");
        return new Draft(receipt, draft, view.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid(), view.GetProperty("draftVersion").GetInt64());
    }

    /// <summary>
    /// Saves the only line again as the editor does; the declared total follows the amount so the ledger stays reconciled. A null
    /// amount is an emptied field (the editor sends null): pass the total of the amount the line falls back to.
    /// </summary>
    private static async Task<Draft> ResaveAsync(Client client, Catalog catalog, Draft draft, string? amount, string? declaredTotal = null)
    {
        var body = new
        {
            header = new { storeId = catalog.Store, merchantName = "Synthetic shop", merchantAddress = "Synthetic location", purchaseDate = "2026-11-30",
                currency = "EUR", receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = declaredTotal ?? amount },
            lines = new[] { new { lineIdentityId = (Guid?)draft.Line, description = catalog.Name, kind = "Product", quantity = "1", saleUnit = "piece",
                unitPrice = amount ?? declaredTotal, lineAmount = amount } }
        };
        using var response = await SendAsync(client, HttpMethod.Patch, $"/api/v1/receipts/{draft.Receipt}/drafts/{draft.Id}", body, draft.Version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return draft with { Version = (await BodyAsync(response)).GetProperty("draftVersion").GetInt64() };
    }

    private static async Task<JsonElement> LineAsync(Client client, Draft draft)
        => (await GetAsync(client, $"/api/v1/receipts/{draft.Receipt}/drafts/{draft.Id}")).GetProperty("lines").EnumerateArray()
            .Single(row => row.GetProperty("lineIdentityId").GetGuid() == draft.Line);

    private static async Task<(Guid Revision, long ReceiptVersion)> ConfirmAsync(Client client, Draft draft, Guid? basePublishedRevisionId = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/v1/receipts/{draft.Receipt}/drafts/{draft.Id}/confirm",
            basePublishedRevisionId is null ? (object)new { } : new { basePublishedRevisionId, reason = "Synthetic amount review" }, draft.Version);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await BodyAsync(response);
        return (body.GetProperty("revisionId").GetGuid(), body.GetProperty("receiptVersion").GetInt64());
    }

    private static async Task<Draft> ReviseAsync(Client client, Draft draft, long receiptVersion)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/v1/receipts/{draft.Receipt}/revise",
            new { reason = "Synthetic amount review" }, receiptVersion);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await BodyAsync(response);
        return draft with { Id = body.GetProperty("draftId").GetGuid(), Version = body.GetProperty("draftVersion").GetInt64() };
    }

    private static Task<HttpResponseMessage> AttestAsync(Client client, Draft draft, long? version, string? key = null)
        => SendAsync(client, HttpMethod.Post, $"/api/v1/receipts/{draft.Receipt}/drafts/{draft.Id}/lines/{draft.Line}/amount-attestation",
            new { }, version, key);

    private async Task<Client> LoginAsync(IdentityDatabase.TestAccount account)
    {
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Client(http, await IdentityHttpTests.GetCsrfAsync(http));
    }

    private static async Task<HttpResponseMessage> SendAsync(Client client, HttpMethod method, string url, object payload, long? version = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> GetAsync(Client client, string url)
    {
        using var response = await client.Http.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> CreatedAsync(Client client, string url, object payload)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, payload);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();
}
