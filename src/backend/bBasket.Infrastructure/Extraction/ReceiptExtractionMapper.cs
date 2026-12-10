using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;

namespace bBasket.Infrastructure.Extraction;

internal sealed class ReceiptExtractionMapper(BasketDbContext db, ReceiptDraft draft, DateTimeOffset now)
{
    // Italian receipts print negative amounts with a leading or a trailing minus (SCONTO 1,00-).
    private static readonly Regex PrintedNumber = new(@"(?<![0-9.,])(?<lead>[-−]?)(?<digits>[0-9]+(?:[.,][0-9]+)?)(?<trail>[-−]?)(?![0-9.,])",
        RegexOptions.CultureInvariant);
    private static readonly Regex PrintedDate = new(
        @"(?<![\p{L}0-9])(?:(?<year>[0-9]{4})-(?<month>[0-9]{2})-(?<day>[0-9]{2})|(?<day>[0-9]{1,2})(?<sep>[/.-])(?<month>[0-9]{1,2})\k<sep>(?<year>[0-9]{4}|[0-9]{2}))(?![\p{L}0-9])",
        RegexOptions.CultureInvariant);
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
    private readonly SortedSet<string> warnings = new(StringComparer.Ordinal);
    private readonly List<ReceiptFieldEvidence> evidence = [];
    private readonly List<ReceiptAnomaly> anomalies = [];
    private readonly List<PrintedSource> fragments = [];
    private readonly HashSet<Guid> consumed = [];
    private readonly Dictionary<string, (ReceiptLineVersion Line, ReceiptEconomicComponent? Component)> knownLines = new(StringComparer.Ordinal);
    private int fragmentSequence;
    private int lineSequence;
    private bool ambiguousCoverage;
    private string? storeCode;
    private string? legalName;
    private readonly Dictionary<Guid, (Guid LineVersionId, HashSet<Guid> Fragments)> annotations = [];
    // Visual links (GEO-G3, ReceiptLineLinkRule) by line identity, kind and printed fragments; never part of the ledger.
    private readonly List<(Guid LineIdentityId, string Kind, Guid[] Fragments)> lineLinks = [];

    public static void Apply(BasketDbContext db, ReceiptDraft draft, ProcessingJob job, ReceiptExtractionOutput output, DateTimeOffset now)
        => new ReceiptExtractionMapper(db, draft, now).Apply(job, output);

    private void Apply(ProcessingJob job, ReceiptExtractionOutput output)
    {
        fragmentSequence = (db.RawPrintedFragments.Where(row => row.DraftId == draft.Id).Max(row => (int?)row.Sequence) ?? -1) + 1;
        var preserveExisting = fragmentSequence > 0 || db.ReceiptLineVersions.Any(row => row.DraftId == draft.Id) ||
            db.EconomicComponents.Any(row => row.DraftId == draft.Id) || db.ReceiptPayments.Any(row => row.DraftId == draft.Id);
        if (preserveExisting) MarkIncomplete("ExistingDraftValuesPreserved");

        var ordered = output.Segments.OrderBy(item => item.Geometry.PageIndex).ThenBy(item => item.Geometry.SegmentIndex).ToArray();
        var headers = new List<HeaderClaims>();
        foreach (var segment in ordered)
        {
            if (segment.Error is not null) warnings.Add(segment.Error);
            // A segment the call budget did not reach is unread printed content: never a silent truncation.
            if (segment.Error == "BudgetExceeded")
                anomalies.Add(new ReceiptAnomaly(ReceiptAnomalyCodes.BudgetExhaustedSegment, "Segment", null, null,
                    segment.Geometry.PageIndex, segment.Geometry.SegmentIndex, [], "CallBudgetExhausted"));
            if (segment.Value is not { } value) continue;
            // Codes raised by the deterministic assembler (dropped references, manual review), never model text.
            foreach (var code in value.Warnings) warnings.Add(code);
            var sources = AddFragments(segment.Geometry, value.Fragments);
            headers.Add(ReadHeader(segment.Geometry, value, sources));
            if (!preserveExisting) AddFiscalClaims(segment.Geometry, value, sources);
            // Anomalies keep the local ids the assembler used and, new in X3, the real fragments and (for an unread amount) the line.
            if (value.Anomalies is { } found) anomalies.AddRange(found.Select(item => Link(item, sources)));
        }

        ApplyHeader(headers);
        // Any anomaly keeps coverage incomplete: the draft cannot be confirmed normally until the owner has reviewed it.
        var complete = output.Complete && !ambiguousCoverage && anomalies.Count == 0;
        if (!complete) warnings.Add("IncompleteCoverage");
        var review = new ReceiptReviewDetails(warnings.ToArray(), ordered.Select(item =>
            new ReceiptSegmentReview(item.Geometry, item.Error is null, item.Error)).ToArray(), evidence.ToArray(), ReadLineSources(),
            anomalies.ToArray(), storeCode, null, legalName, ReadLineAnnotations(), LineLinks: ReadLineLinks());
        db.ReceiptDraftExtractions.Add(new ReceiptDraftExtraction
        {
            WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, DraftId = draft.Id, JobId = job.Id,
            AppliedDraftVersion = draft.Version + 1, CoverageComplete = complete,
            ReviewJson = JsonSerializer.Serialize(review, JsonSerializerOptions.Web)
        });
    }

    private ReceiptAnomaly Link(ReceiptAnomaly anomaly, Dictionary<string, RawPrintedFragment> sources)
    {
        var ids = anomaly.FragmentIds.Where(sources.ContainsKey).Select(id => sources[id].Id).Distinct().ToArray();
        if (ids.Length == 0) return anomaly;
        var line = LinkedLine(anomaly.Code, ids, knownLines.ToDictionary(row => row.Key, row => row.Value.Line.LineIdentityId, StringComparer.Ordinal));
        return anomaly with { LineIdentityId = line, SourceFragmentIds = ids };
    }

    /// <summary>
    /// The line an anomaly belongs to. A purchase row kept without amount (UnreadAmount) is the line made of exactly the fragments
    /// the anomaly names. An amount association conflict (ADR-36) names the row and possibly the foreign row its amount was
    /// printed on: it belongs to the line made of exactly those fragments or, failing that, to the only line all of whose
    /// fragments it names. A reading conflict (TileMergeConflict) or an uncovered amount (UncoveredAmount) names the fragment the
    /// conflict or the amount is printed in: it belongs to the line made of exactly those fragments or, failing that, to the only
    /// line that cites all of them (a fragment no line cites stays unlinked). Anything else stays unlinked (never guessed). Keys
    /// are the sorted fragment ids joined by commas.
    /// </summary>
    internal static Guid? LinkedLine(string code, IReadOnlyCollection<Guid> fragmentIds, IReadOnlyDictionary<string, Guid> lines)
    {
        if (code is not (ReceiptAnomalyCodes.UnreadAmount or ReceiptAnomalyCodes.AmountAssociationConflict or
                ReceiptAnomalyCodes.TileMergeConflict or ReceiptAnomalyCodes.UncoveredAmount) || fragmentIds.Count == 0)
            return null;
        if (lines.TryGetValue(string.Join(',', fragmentIds.Order()), out var exact)) return exact;
        if (code == ReceiptAnomalyCodes.UnreadAmount) return null;
        var named = fragmentIds.ToHashSet();
        var candidates = code == ReceiptAnomalyCodes.AmountAssociationConflict
            ? lines.Where(row => Fragments(row.Key).All(named.Contains))
            : lines.Where(row => named.All(Fragments(row.Key).Contains));
        var linked = candidates.Select(row => row.Value).Distinct().Take(2).ToArray();
        return linked.Length == 1 ? linked[0] : null;

        static HashSet<Guid> Fragments(string key)
            => key.Split(',').Select(id => Guid.TryParse(id, out var fragment) ? fragment : Guid.Empty).ToHashSet();
    }

    /// <summary>
    /// Persisted association of an extracted line (ADR-36). Null means the extraction did not assess it (a checkpoint written before
    /// EV): NotAssessed. A value this code does not know is never trusted: Unverified.
    /// </summary>
    internal static LineAmountAssociation AssociationOf(string? claim) => AssociationOf(claim, assessed: false);

    /// <summary>
    /// Persisted association of an extracted line of a segment. <paramref name="assessed"/>: the segment records the spatial rule
    /// that assessed it (ADR-36 evidence present). Then a line without an association, or marked NotAssessed, is never trusted
    /// (Unverified, fail closed); a segment without that record (history, checkpoints written before EV) keeps NotAssessed (D4).
    /// </summary>
    internal static LineAmountAssociation AssociationOf(string? claim, bool assessed) => claim switch
    {
        null or nameof(AiAmountAssociation.NotAssessed) => assessed ? LineAmountAssociation.Unverified : LineAmountAssociation.NotAssessed,
        nameof(AiAmountAssociation.Verified) => LineAmountAssociation.Verified,
        nameof(AiAmountAssociation.Conflict) => LineAmountAssociation.Conflict,
        _ => LineAmountAssociation.Unverified
    };

    /// <summary>The same printed line read twice (segment overlap) keeps the less trusted association: Conflict, then Unverified.</summary>
    internal static LineAmountAssociation Stricter(LineAmountAssociation left, LineAmountAssociation right)
    {
        static int Rank(LineAmountAssociation value) => value switch
        {
            LineAmountAssociation.Conflict => 3, LineAmountAssociation.Unverified => 2, LineAmountAssociation.NotAssessed => 1, _ => 0
        };
        return Rank(right) > Rank(left) ? right : left;
    }

    // Annotation rows (promotion labels, offer text) by line, additive to the evidence of the line itself.
    private ReceiptExtractionLineSource[]? ReadLineAnnotations()
        => annotations.Count == 0 ? null : annotations.Select(row =>
            new ReceiptExtractionLineSource(row.Key, row.Value.LineVersionId, row.Value.Fragments.ToArray())).ToArray();

    /// <summary>
    /// The visual links of the draft (GEO-G3). Segments that overlap may derive the same link twice (kept once). A printed fragment
    /// linked to two different lines, or that is the own evidence or annotation of any line, is ambiguous: every link naming it is
    /// dropped. A discount or a quantity detail is not a draft line, so <see cref="ReceiptExtractionLineLink.LinkedLineIdentityId"/>
    /// stays null: the link names its printed fragments.
    /// </summary>
    private ReceiptExtractionLineLink[]? ReadLineLinks()
    {
        if (lineLinks.Count == 0) return null;
        var own = ReadLineSources().SelectMany(row => row.FragmentIds)
            .Concat(annotations.Values.SelectMany(row => row.Fragments)).ToHashSet();
        var distinct = lineLinks.Select(row => (row.LineIdentityId, row.Kind, Fragments: row.Fragments.Order().ToArray()))
            .DistinctBy(row => (row.LineIdentityId, row.Kind, string.Join(',', row.Fragments))).ToArray();
        var contested = distinct.SelectMany(row => row.Fragments.Select(id => (id, row.LineIdentityId))).GroupBy(row => row.id)
            .Where(group => group.Select(row => row.LineIdentityId).Distinct().Count() > 1).Select(group => group.Key).ToHashSet();
        var kept = distinct.Where(row => !row.Fragments.Any(id => contested.Contains(id) || own.Contains(id)))
            .Select(row => new ReceiptExtractionLineLink(row.LineIdentityId, null, row.Fragments, row.Kind)).ToArray();
        return kept.Length == 0 ? null : kept;
    }

    private ReceiptExtractionLineSource[] ReadLineSources()
    {
        var components = db.EconomicComponents.Local.Where(row => row.SnapshotId == draft.Id && row.LineVersionId.HasValue)
            .ToDictionary(row => row.Id, row => row.LineVersionId!.Value);
        var evidenceByLine = db.EconomicEvidence.Local.Where(row => components.ContainsKey(row.ComponentId))
            .ToLookup(row => components[row.ComponentId], row => row.FragmentId);
        return db.ReceiptLineVersions.Local.Where(row => row.SnapshotId == draft.Id && evidenceByLine.Contains(row.Id))
            .Select(row => new ReceiptExtractionLineSource(row.LineIdentityId, row.Id, evidenceByLine[row.Id].Distinct().ToArray()))
            .ToArray();
    }

    private Dictionary<string, RawPrintedFragment> AddFragments(ReceiptSegmentGeometry geometry,
        IReadOnlyList<AiReceiptFragment> input)
    {
        var mapped = new Dictionary<string, RawPrintedFragment>(StringComparer.Ordinal);
        var duplicated = input.GroupBy(row => row.FragmentId, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        if (duplicated.Count > 0) MarkIncomplete("DuplicateFragmentReference");
        var ordered = input.OrderBy(row => row.Order).ToArray();
        var priors = fragments.Where(prior => prior.Geometry.PageIndex == geometry.PageIndex &&
            prior.Geometry.SegmentIndex != geometry.SegmentIndex && prior.Geometry.Top + prior.Geometry.Height > geometry.Top).ToArray();
        // The band of the page read by this segment and by an earlier one: where a row may have been read twice.
        var shared = priors.Length == 0 ? 0 : priors.Max(prior => prior.Geometry.Top + prior.Geometry.Height);
        var identities = MatchOverlap(
            priors.Select(prior => new OverlapRead(prior.Fragment.RawText, prior.Box, prior.NormalizedBox, prior.GeometryVersion,
                prior.Centre >= geometry.Top && prior.Centre <= prior.Geometry.Top + prior.Geometry.Height)).ToArray(),
            ordered.Select(fragment => new OverlapRead(fragment.RawText, ReceiptExtractionTiles.ToOriginal(fragment.Bbox, geometry),
                fragment.NormalizedBbox, fragment.NormalizedBbox is null ? null : fragment.GeometryVersion,
                Centre(fragment, geometry) is { } centre && centre <= shared)).ToArray());
        for (var index = 0; index < ordered.Length; index++)
        {
            var fragment = ordered[index];
            var kind = Enum.TryParse<FragmentKind>(fragment.Kind, out var recognized) ? recognized : FragmentKind.Unknown;
            var box = ReceiptExtractionTiles.ToOriginal(fragment.Bbox, geometry);
            var row = identities[index].Prior is { } same ? priors[same].Fragment : null;
            // The same text read by another segment where this read may be the same printed row, but not provably: never silent
            // (a possible duplicate leaves the coverage incomplete).
            if (identities[index].Doubtful) MarkIncomplete("UnresolvedOverlap");
            if (row is null)
            {
                row = new RawPrintedFragment
                {
                    Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                    PageIndex = geometry.PageIndex, SegmentIndex = geometry.SegmentIndex, Sequence = fragmentSequence++,
                    Origin = FragmentOrigin.Printed, RawText = fragment.RawText, Kind = kind
                };
                db.RawPrintedFragments.Add(row);
                fragments.Add(new PrintedSource(row, geometry, box, fragment.NormalizedBbox,
                    fragment.NormalizedBbox is null ? null : fragment.GeometryVersion, Centre(fragment, geometry)));
            }
            else if (row.Kind == FragmentKind.Unknown) row.Kind = kind;
            else if (kind != FragmentKind.Unknown && row.Kind != kind) MarkIncomplete("ConflictingOverlapClaims");
            if (!duplicated.Contains(fragment.FragmentId)) mapped.Add(fragment.FragmentId, row);
            // The box is the model's estimate of the printed line position; no box means position unknown, never invented.
            if (fragment.Bbox is not null)
                AddEvidence([new AiEvidence("rawText", geometry.PageIndex, fragment.RawText, fragment.Bbox,
                    box is null ? "Unknown" : "Exact", fragment.NormalizedBbox, fragment.GeometryVersion)], geometry, row.Id,
                    boxQuality: fragment.BoxQuality);
        }
        return mapped;
    }

    private void AddFiscalClaims(ReceiptSegmentGeometry geometry, AiReceiptExtraction value,
        Dictionary<string, RawPrintedFragment> sources)
    {
        var parents = new Dictionary<int, (ReceiptLineVersion Line, ReceiptEconomicComponent? Component)>();
        var ambiguousParents = value.Lines.GroupBy(line => line.Sequence).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet();
        if (ambiguousParents.Count > 0) MarkIncomplete("DuplicateLineSequence");
        foreach (var claim in value.Lines.OrderBy(line => line.Sequence))
        {
            var refs = Resolve(sources, claim.FragmentIds);
            if (refs is null) continue;
            AddEvidence(claim.Evidence, geometry, refs[0].Id);
            var identity = string.Join(',', refs.Select(row => row.Id).Order());
            var amount = SupportedNumber(claim.LineAmount, refs.Where(row => row.Kind is not
                (FragmentKind.Payment or FragmentKind.Discount or FragmentKind.Rounding)));
            var annotationIds = (claim.AnnotationFragmentIds ?? []).Where(sources.ContainsKey).Select(id => sources[id].Id).ToArray();
            if (knownLines.TryGetValue(identity, out var prior))
            {
                AddAnnotations(prior.Line, annotationIds);
                prior.Line.AmountAssociation = Stricter(prior.Line.AmountAssociation, AssociationOf(claim.AmountAssociation, value.SpatialRule is not null));
                if (prior.Line.PrintedAmount != amount || prior.Line.Kind.ToString() != claim.Kind) MarkIncomplete("ConflictingOverlapClaims");
                if (!ambiguousParents.Contains(claim.Sequence)) parents.TryAdd(claim.Sequence, prior);
                continue;
            }
            var kind = Enum.TryParse<ReceiptLineKind>(claim.Kind, out var recognized) ? recognized : ReceiptLineKind.Unknown;
            var quantity = claim.QuantitySource == "Printed" ? SupportedNumber(claim.Quantity, refs) : null;
            var unitPrice = claim.UnitPriceSource == "Printed" ? SupportedNumber(claim.UnitPrice, refs) : null;
            var saleUnit = claim.SaleUnit is { Length: <= 16 } ? ExactText(claim.SaleUnit, refs) : null;
            var line = new ReceiptLineVersion
            {
                Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                LineIdentityId = Guid.NewGuid(), Sequence = lineSequence++, RawText = string.Join('\n', refs.Select(row => row.RawText)),
                Kind = kind, PrintedCode = ExactText(claim.PrintedProductCode, refs), Quantity = quantity,
                SaleUnit = saleUnit, QuantitySource = quantity.HasValue ? ValueOrigin.Printed : ValueOrigin.Unknown,
                PrintedUnitPrice = unitPrice, UnitPriceSource = unitPrice.HasValue ? ValueOrigin.Printed : ValueOrigin.Unknown,
                PrintedAmount = amount, VatRate = SupportedNumber(claim.VatRate, refs), ResolutionSource = ValueOrigin.Unknown,
                // The assembler's spatial check of the amount (ADR-36): the basis of the shared price gating.
                AmountAssociation = AssociationOf(claim.AmountAssociation, value.SpatialRule is not null)
            };
            db.ReceiptLineIdentities.Add(new ReceiptLineIdentity
                { Id = line.LineIdentityId, WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, CreatedAt = now });
            db.ReceiptLineVersions.Add(line);
            var economicKind = kind switch
            {
                ReceiptLineKind.Product => EconomicComponentKind.Base, ReceiptLineKind.Service => EconomicComponentKind.Service,
                ReceiptLineKind.Deposit => EconomicComponentKind.Deposit, ReceiptLineKind.Return => EconomicComponentKind.Return,
                _ => EconomicComponentKind.Unknown
            };
            var primary = PrimaryForLine(refs, economicKind, amount);
            var component = AddComponent(refs, primary, economicKind, amount, primary is null ? EconomicInclusion.Unknown : EconomicInclusion.Counted,
                line, null, DiscountAttribution.Unknown);
            var mapped = (line, component);
            AddAnnotations(line, annotationIds);
            knownLines.Add(identity, mapped);
            if (!ambiguousParents.Contains(claim.Sequence)) parents.TryAdd(claim.Sequence, mapped);
        }

        foreach (var item in value.Adjustments)
        {
            var refs = Resolve(sources, item.FragmentIds);
            if (refs is null) continue;
            AddEvidence(item.Evidence, geometry, refs[0].Id);
            var amount = SupportedNumber(item.Amount, refs);
            var kind = item.Kind switch
            {
                "Discount" => EconomicComponentKind.Discount, "Rounding" => EconomicComponentKind.Rounding,
                _ => EconomicComponentKind.Unknown
            };
            var expectedKind = kind == EconomicComponentKind.Discount ? FragmentKind.Discount : FragmentKind.Rounding;
            var primary = amount is null || kind == EconomicComponentKind.Unknown ? null :
                refs.FirstOrDefault(row => row.Kind == expectedKind && ContainsNumber(row.RawText, amount.Value));
            var parent = item.LineSequence is { } sequence && parents.TryGetValue(sequence, out var match) ? match : default;
            var inclusion = (primary, item.Inclusion, parent.Component?.Inclusion) switch
            {
                (not null, "Counted", _) => EconomicInclusion.Counted,
                (not null, "IncludedInOther", EconomicInclusion.Counted) => EconomicInclusion.IncludedInOther,
                _ => EconomicInclusion.Unknown
            };
            var attribution = item.PromotionKind switch
            {
                "GeneralPromotion" => DiscountAttribution.General, "Personal" => DiscountAttribution.Personal,
                _ => DiscountAttribution.Unknown
            };
            AddComponent(refs, primary, kind, amount, inclusion, parent.Line, parent.Component, attribution);
        }

        // Visual evidence only (GEO-G3): computed from the assembled segment after every economic decision above, never feeding one.
        foreach (var link in ReceiptLineLinkRule.Derive(value))
        {
            if (!parents.TryGetValue(link.LineSequence, out var article) || link.FragmentIds.Any(id => !sources.ContainsKey(id))) continue;
            lineLinks.Add((article.Line.LineIdentityId, link.Kind, link.FragmentIds.Select(id => sources[id].Id).Distinct().ToArray()));
        }

        foreach (var item in value.Payments)
        {
            var refs = Resolve(sources, item.FragmentIds);
            if (refs is null) continue;
            AddEvidence(item.Evidence, geometry, refs[0].Id);
            var tendered = NonNegative(SupportedNumber(item.Tendered, refs));
            var change = NonNegative(SupportedNumber(item.Change, refs));
            var amount = SupportedNumber(item.Amount, refs);
            var primary = amount is >= 0 ? refs.FirstOrDefault(row => row.Kind == FragmentKind.Payment && ContainsNumber(row.RawText, amount.Value)) : null;
            // Cash applied to the receipt may be printed only as tender and change; the tender fragment is its source.
            if (primary is null && tendered is { } cash && decimal.TryParse(item.Amount, DecimalStyle, CultureInfo.InvariantCulture, out var claimed) &&
                claimed == cash - (change ?? 0m))
            {
                amount = claimed;
                primary = refs.FirstOrDefault(row => row.Kind == FragmentKind.Payment && ContainsNumber(row.RawText, cash));
            }
            if (primary is null)
            {
                warnings.Add("UnverifiedPaymentAmount");
                continue;
            }
            if (!consumed.Add(primary.Id)) continue;
            db.ReceiptPayments.Add(new ReceiptPayment
            {
                Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                Kind = Enum.TryParse<PaymentKind>(item.Method, out var method) ? method : PaymentKind.Unknown,
                AppliedAmount = amount!.Value, Tendered = tendered, Change = change
            });
        }
    }

    private void AddAnnotations(ReceiptLineVersion line, Guid[] fragmentIds)
    {
        if (fragmentIds.Length == 0) return;
        if (!annotations.TryGetValue(line.LineIdentityId, out var known)) annotations[line.LineIdentityId] = known = (line.Id, []);
        known.Fragments.UnionWith(fragmentIds);
    }

    private ReceiptEconomicComponent? AddComponent(RawPrintedFragment[] refs, RawPrintedFragment? primary,
        EconomicComponentKind kind, decimal? amount, EconomicInclusion inclusion, ReceiptLineVersion? line,
        ReceiptEconomicComponent? parent, DiscountAttribution attribution)
    {
        if (amount is > 0 && kind is EconomicComponentKind.Discount or EconomicComponentKind.Return ||
            amount is < 0 && kind is EconomicComponentKind.Base or EconomicComponentKind.Service or EconomicComponentKind.Deposit)
        {
            amount = null;
            inclusion = EconomicInclusion.Unknown;
        }
        var primaryId = (primary ?? refs[0]).Id;
        var eventKey = $"vision-{primaryId:N}-{kind}-{line?.Sequence ?? -1}";
        var previous = db.EconomicComponents.Local.SingleOrDefault(row => row.EventKey == eventKey);
        if (previous is not null)
        {
            if (previous.SignedAmount != amount || previous.Inclusion != inclusion ||
                previous.Attribution != attribution)
                MarkIncomplete("ConflictingOverlapClaims");
            return previous;
        }
        if (primary is not null && inclusion != EconomicInclusion.Unknown && !consumed.Add(primary.Id))
        {
            MarkIncomplete("SharedFiscalSource");
            inclusion = EconomicInclusion.Unknown;
        }
        if (inclusion == EconomicInclusion.Unknown) warnings.Add("UnknownEconomicClaim");
        var component = new ReceiptEconomicComponent
        {
            Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
            PrimarySourceFragmentId = primaryId, LineVersionId = line?.Id,
            Kind = kind, SignedAmount = amount, Inclusion = inclusion, Attribution = attribution,
            ParentComponentId = inclusion == EconomicInclusion.IncludedInOther ? parent?.Id : null,
            Reason = inclusion == EconomicInclusion.IncludedInOther ? "Printed adjustment reported within its parent line; confirm in review." : null,
            EventKey = eventKey
        };
        db.EconomicComponents.Add(component);
        for (var index = 0; index < refs.Length; index++)
            db.EconomicEvidence.Add(new EconomicEvidence
            {
                WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                ComponentId = component.Id, FragmentId = refs[index].Id, Sequence = index
            });
        return component;
    }

    private RawPrintedFragment[]? Resolve(Dictionary<string, RawPrintedFragment> local, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0 || ids.Any(id => !local.ContainsKey(id)))
        {
            MarkIncomplete("InvalidFragmentReference");
            return null;
        }
        return ids.Select(id => local[id]).DistinctBy(row => row.Id).OrderBy(row => row.Sequence).ToArray();
    }

    // boxQuality: how the box was obtained (a fragment's own, or looked up among the fragments the evidence is printed in).
    private void AddEvidence(IReadOnlyList<AiEvidence> items, ReceiptSegmentGeometry geometry, Guid? fragmentId = null,
        IReadOnlyList<AiReceiptFragment>? printed = null, string? boxQuality = null)
    {
        foreach (var item in items)
        {
            if (item.PageIndex != geometry.PageIndex)
            {
                warnings.Add("InvalidEvidenceReference");
                continue;
            }
            var original = ReceiptExtractionTiles.ToOriginal(item.Bbox, geometry);
            if (item.Bbox is not null && original is null) warnings.Add("InvalidBoundingBox");
            var quality = boxQuality ?? (item.Bbox is null ? null : printed?.FirstOrDefault(row =>
                row.Bbox == item.Bbox && row.RawText == item.PrintedText)?.BoxQuality);
            // GEO-G4b: the exact box on the normalized page travels with its geometry version (null on pages read as stored).
            evidence.Add(new ReceiptFieldEvidence(item.FieldPath, fragmentId, geometry.PageIndex, geometry.SegmentIndex,
                item.PrintedText, original, item.ReadStatus, quality, item.NormalizedBbox,
                item.NormalizedBbox is null ? null : item.GeometryVersion));
        }
    }

    private HeaderClaims ReadHeader(ReceiptSegmentGeometry geometry, AiReceiptExtraction value,
        Dictionary<string, RawPrintedFragment> sources)
    {
        AddEvidence(value.Merchant.Evidence, geometry, printed: value.Fragments);
        AddEvidence(value.Document.Evidence, geometry, printed: value.Fragments);
        var raw = sources.Values.ToArray();
        bool Backs(AiEvidence item, string field) =>
            item.PageIndex == geometry.PageIndex && item.ReadStatus == "Exact" && item.PrintedText is { } printed &&
            (item.FieldPath == field || item.FieldPath.EndsWith($".{field}", StringComparison.Ordinal) ||
             item.FieldPath.EndsWith($"/{field}", StringComparison.Ordinal)) &&
            raw.Any(source => source.RawText?.Contains(printed, StringComparison.Ordinal) == true);

        bool Supports(string field, IReadOnlyList<AiEvidence> fields, Func<string, bool> predicate) => fields.Any(item =>
            Backs(item, field) && predicate(item.PrintedText!));

        // A claim is backed by one printed fragment, or by several joined by one space in print order (an address on two rows).
        string? Text(string field, string? claim, IReadOnlyList<AiEvidence> fields) => claim is null ? null
            : Supports(field, fields, text => text.Contains(claim, StringComparison.Ordinal)) ||
              fields.Where(item => Backs(item, field)).Select(item => item.PrintedText!).ToArray() is { Length: > 1 } parts &&
              string.Join(' ', parts) == claim ? claim : null;

        var merchant = value.Merchant;
        var doc = value.Document;
        var date = DateOnly.TryParseExact(doc.LocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) &&
            Supports("localDate", doc.Evidence, text => ContainsDate(text, parsedDate)) ? doc.LocalDate : null;
        var time = TimeOnly.TryParseExact(doc.LocalTime, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
            Supports("localTime", doc.Evidence, text => text.Contains(doc.LocalTime!, StringComparison.Ordinal)) ? doc.LocalTime : null;
        var currency = doc.Currency is { Length: 3 } ? Text("currency", doc.Currency, doc.Evidence) : null;
        if (currency is null && doc.Currency == "EUR" && Supports("currency", doc.Evidence, text => text.Contains('€'))) currency = "EUR";
        var total = decimal.TryParse(doc.Total, DecimalStyle, CultureInfo.InvariantCulture, out var parsedTotal) &&
            Supports("total", doc.Evidence, text => ContainsNumber(text, parsedTotal)) ? doc.Total : null;
        if ((doc.Total is not null && total is null) || (doc.LocalDate is not null && date is null))
            warnings.Add("UnverifiedFiscalHeader");
        // The shop name is the banner (trade name); the company legal name is a separate fact. A receipt that prints only the legal
        // name still gets a shop name, so the store can be matched and the owner sees who issued it.
        var legal = Text("legalName", merchant.LegalName, merchant.Evidence);
        return new HeaderClaims(Text("chainName", merchant.ChainName, merchant.Evidence) ?? legal,
            Text("storeAddress", merchant.StoreAddress, merchant.Evidence), Text("vatNumber", merchant.VatNumber, merchant.Evidence),
            Text("number", doc.Number, doc.Evidence), date, time, currency, total, Text("storeCode", merchant.StoreCode, merchant.Evidence), legal);
    }

    private void ApplyHeader(List<HeaderClaims> claims)
    {
        draft.MerchantName ??= Agree(item => item.Name);
        draft.MerchantAddress ??= Agree(item => item.Address);
        draft.MerchantVatNumber ??= Agree(item => item.Vat);
        draft.ReceiptNumber ??= Agree(item => item.Number);
        draft.Currency ??= Agree(item => item.Currency);
        if (draft.PurchaseDate is null && Agree(item => item.Date) is { } date)
            draft.PurchaseDate = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (draft.PurchaseTime is null && Agree(item => item.Time) is { } time)
            draft.PurchaseTime = TimeOnly.Parse(time, CultureInfo.InvariantCulture);
        if (draft.DeclaredTotal is null && Agree(item => item.Total) is { } total)
            draft.DeclaredTotal = decimal.Parse(total, DecimalStyle, CultureInfo.InvariantCulture);
        draft.FiscalFingerprint = ReceiptFingerprint.For(draft);
        // The printed store code is not a draft header field: the routing step reads it from the review.
        var codes = claims.Select(item => item.StoreCode).Where(value => value is not null).Distinct(StringComparer.Ordinal).ToArray();
        storeCode = codes.Length == 1 ? codes[0] : null;
        legalName = Agree(item => item.LegalName);

        string? Agree(Func<HeaderClaims, string?> field)
        {
            var distinct = claims.Select(field).Where(value => value is not null).Distinct(StringComparer.Ordinal).ToArray();
            if (distinct.Length > 1) MarkIncomplete("ConflictingFiscalHeader");
            return distinct.Length == 1 ? distinct[0] : null;
        }
    }

    private void MarkIncomplete(string code) { ambiguousCoverage = true; warnings.Add(code); }

    private static RawPrintedFragment? PrimaryForLine(RawPrintedFragment[] refs, EconomicComponentKind kind, decimal? amount)
        => kind == EconomicComponentKind.Unknown || !amount.HasValue ? null : refs.LastOrDefault(row =>
            row.Kind is not (FragmentKind.Payment or FragmentKind.Discount or FragmentKind.Rounding) && ContainsNumber(row.RawText, amount.Value));

    private static string? ExactText(string? claim, RawPrintedFragment[] refs)
        => claim is not null && refs.Any(row => row.RawText?.Contains(claim, StringComparison.Ordinal) == true) ? claim : null;

    private static decimal? SupportedNumber(string? claim, IEnumerable<RawPrintedFragment> refs)
        => decimal.TryParse(claim, DecimalStyle, CultureInfo.InvariantCulture, out var value) &&
           refs.Any(row => ContainsNumber(row.RawText, value)) ? value : null;

    internal static decimal? SupportedNumber(string? claim, string raw)
        => decimal.TryParse(claim, DecimalStyle, CultureInfo.InvariantCulture, out var value) &&
           ContainsNumber(raw, value) ? value : null;

    private static bool ContainsNumber(string? text, decimal value) => text is not null && PrintedNumber.Matches(text)
        .Any(number => decimal.TryParse(number.Groups["digits"].Value.Replace(',', '.'), DecimalStyle,
            CultureInfo.InvariantCulture, out var parsed) &&
            (number.Groups["lead"].Length + number.Groups["trail"].Length > 0 ? -parsed : parsed) == value);

    private static bool ContainsDate(string text, DateOnly expected) => PrintedDate.Matches(text).Any(match =>
    {
        var year = match.Groups["year"].ValueSpan;
        var parsedYear = int.Parse(year, CultureInfo.InvariantCulture) + (year.Length == 2 ? 2000 : 0);
        return parsedYear == expected.Year &&
            int.Parse(match.Groups["month"].ValueSpan, CultureInfo.InvariantCulture) == expected.Month &&
            int.Parse(match.Groups["day"].ValueSpan, CultureInfo.InvariantCulture) == expected.Day;
    });

    private static decimal? NonNegative(decimal? value) => value >= 0 ? value : null;

    /// <summary>
    /// How much two reads of the same printed text overlap. G4c (review L1): reads of a normalized page are compared on their exact
    /// boxes there when both carry one of the same geometry version (the enclosing rectangles in the derivative grow with the page
    /// rotation); otherwise on the boxes of the stored page.
    /// </summary>
    internal static decimal PositionOverlap(AiBoundingBox? priorBox, AiBoundingBox? priorExact, string? priorVersion, AiBoundingBox? box,
        AiBoundingBox? exact, string? version)
        => priorExact is not null && exact is not null && version is not null && priorVersion == version
            ? OverlapRatio(priorExact, exact) : OverlapRatio(priorBox, box);

    /// <summary>A read of printed text with its box on the stored page and, when read on a normalized page, its exact box there.</summary>
    /// <summary><paramref name="Shared"/>: the box centre lies in the band of the page read by both segments.</summary>
    internal sealed record OverlapRead(string? RawText, AiBoundingBox? Box, AiBoundingBox? NormalizedBox, string? GeometryVersion,
        bool Shared = true);

    /// <summary>How a read of a segment relates to the reads of the overlapping segments: the prior read it is, or a doubt.</summary>
    internal sealed record OverlapMatch(int? Prior, bool Doubtful);

    /// <summary>
    /// GEO-INT R2: which reads of a segment are the same printed rows as reads of the overlapping segments of the page already
    /// mapped (<paramref name="priors"/>). Identity is decided only between reads of the same printed text, by position, never by
    /// box quality: a refined box in one segment and an estimated one in the other, or a few pixels of noise between the two
    /// calls, still describe the same row.
    /// <list type="number">
    /// <item>Boxes overlapping by at least 80 % (G4c: exact boxes of the normalized page when both carry the same geometry
    /// version, else the stored boxes) are the same read.</item>
    /// <item>Otherwise the read is the same row as the only prior read of its text on the same row (centres closer than half the
    /// smaller height, horizontal overlap at least half the narrower width), provided that prior read is on the same row of no
    /// other read of the segment: a match is one to one, so two identical printed rows next to each other, even closer than the
    /// noise, are never fused into one (a printed row lost in silence).</item>
    /// <item>Two or more candidates, or a candidate also claimed by another read: not fused, Doubtful (the caller marks the
    /// coverage incomplete with UnresolvedOverlap, so a duplicate is never silent). Doubtful as well, fused or not, when a read or
    /// a prior read of the same text has no box, and, when no candidate is on its row, when a prior read of the same text has a
    /// box touching its box (a row drawn far off its print, the same row or not).</item>
    /// <item>A read of the band both segments read, left without a match while a prior read of the same text in that band is
    /// left without one too: Doubtful (identical rows matched one row off because the noise exceeds their pitch, or a row drawn
    /// far from its print).</item>
    /// <item>Registration: a segment read in one call is often drawn shifted as a whole against the other (the transcriber's
    /// offset, larger than a short box). Anchors are the reads whose text is read once by each side, in one column, at most two
    /// box heights apart: their identity does not depend on the offset (a repeated text never anchors). When at least three
    /// anchors agree on the vertical offset within a quarter of the smallest of their heights, the matching is repeated with the reads moved by the median
    /// offset; identical rows stay one to one, so a register never fuses two printed rows.</item>
    /// </list>
    /// </summary>
    internal static OverlapMatch[] MatchOverlap(IReadOnlyList<OverlapRead> priors, IReadOnlyList<OverlapRead> reads)
    {
        var first = MatchOnce(priors, reads);
        var offsets = new List<(decimal Offset, decimal Height)>();
        for (var index = 0; index < reads.Count; index++)
        {
            if (UniquePair(index) is not { } prior) continue;
            var (left, right) = Compared(priors[prior], reads[index]);
            if (left is null || right is null) continue;
            offsets.Add((left.Y + left.Height / 2 - (right.Y + right.Height / 2), Math.Min(left.Height, right.Height)));
        }
        if (offsets.Count < 3 || first.All(match => match.Prior.HasValue && !match.Doubtful)) return first;
        var sorted = offsets.Select(item => item.Offset).Order().ToArray();
        var median = sorted[sorted.Length / 2];
        if (sorted[^1] - sorted[0] > offsets.Min(item => item.Height) / 4 || median == 0) return first;
        AiBoundingBox? Move(AiBoundingBox? box) => box is null ? null : box with { Y = box.Y + median };
        var moved = reads.Select(read => read with { Box = Move(read.Box), NormalizedBox = Move(read.NormalizedBox) }).ToArray();
        var second = MatchOnce(priors, moved);
        // The register is kept only when it loses no match of a unique text made by the first pass. Reads of a text repeated
        // on a side (identical rows) may change partner: on position alone they were matched by proximity, possibly a row off.
        for (var index = 0; index < reads.Count; index++)
            if (first[index] is { Prior: { } at, Doubtful: false } && UniquePair(index) is not null && second[index].Prior != at) return first;
        return second;

        // A text read once by this segment and once by the prior ones, the two boxes in one column and at most two box heights
        // apart: the same printed row whatever the offset between the calls (an anchor of the register only, never a match).
        int? UniquePair(int index)
        {
            var read = reads[index];
            if (read.RawText is null || reads.Count(other => other.RawText == read.RawText) != 1) return null;
            var same = Enumerable.Range(0, priors.Count).Where(at => priors[at].RawText == read.RawText).ToArray();
            if (same.Length != 1) return null;
            var (left, right) = Compared(priors[same[0]], read);
            if (left is null || right is null || left.Height <= 0 || right.Height <= 0) return null;
            var horizontal = Math.Min(left.X + left.Width, right.X + right.Width) - Math.Max(left.X, right.X);
            if (horizontal < Math.Min(left.Width, right.Width) / 2) return null;
            var distance = Math.Abs(left.Y + left.Height / 2 - (right.Y + right.Height / 2));
            return distance <= 2 * Math.Max(left.Height, right.Height) ? same[0] : null;
        }
    }

    /// <summary>The two boxes <see cref="Place"/> compares (exact ones of the normalized page, or the stored ones).</summary>
    private static (AiBoundingBox? Prior, AiBoundingBox? Read) Compared(OverlapRead prior, OverlapRead read)
    {
        var exact = prior.NormalizedBox is not null && read.NormalizedBox is not null && read.GeometryVersion is not null &&
            prior.GeometryVersion == read.GeometryVersion;
        return exact ? (prior.NormalizedBox, read.NormalizedBox) : (prior.Box, read.Box);
    }

    private static OverlapMatch[] MatchOnce(IReadOnlyList<OverlapRead> priors, IReadOnlyList<OverlapRead> reads)
    {
        var strong = new int?[reads.Count];
        var near = new int[reads.Count][];
        var doubtful = new bool[reads.Count];
        for (var index = 0; index < reads.Count; index++)
        {
            var read = reads[index];
            var same = Enumerable.Range(0, priors.Count).Where(at => priors[at].RawText == read.RawText).ToArray();
            near[index] = [];
            if (same.Length == 0) continue;
            var best = same.Select(at => (At: at, Ratio: PositionOverlap(priors[at].Box, priors[at].NormalizedBox, priors[at].GeometryVersion,
                read.Box, read.NormalizedBox, read.GeometryVersion))).MaxBy(item => item.Ratio);
            if (best.Ratio >= 0.8m)
            {
                strong[index] = best.At;
                continue;
            }
            near[index] = same.Where(at => Place(priors[at], read) == RowPlace.SameRow).ToArray();
            doubtful[index] = near[index].Length > 1 || same.Any(at => priors[at].Box is null || read.Box is null) ||
                near[index].Length == 0 && same.Any(at => Place(priors[at], read) == RowPlace.Touching);
        }
        var claims = near.SelectMany(candidates => candidates).Concat(strong.Where(at => at.HasValue).Select(at => at!.Value))
            .GroupBy(at => at).ToDictionary(group => group.Key, group => group.Count());
        var matches = new OverlapMatch[reads.Count];
        for (var index = 0; index < reads.Count; index++)
        {
            if (strong[index] is { } at) { matches[index] = new OverlapMatch(at, false); continue; }
            var contested = near[index].Any(candidate => claims[candidate] > 1);
            var unique = near[index].Length == 1 && !contested;
            matches[index] = new OverlapMatch(unique ? near[index][0] : null, doubtful[index] || contested);
        }
        // A read of the shared band left alone while a prior read of the same text in the band is left alone too: identical
        // rows matched one row off (noise larger than their pitch) or a row drawn far from its print. Which is which cannot be
        // told, so the possible duplicate is never silent.
        var matched = matches.Where(match => match.Prior.HasValue).Select(match => match.Prior!.Value).ToHashSet();
        for (var index = 0; index < reads.Count; index++)
            if (matches[index].Prior is null && !matches[index].Doubtful && reads[index].Shared &&
                Enumerable.Range(0, priors.Count).Any(at => !matched.Contains(at) && priors[at].Shared && priors[at].RawText == reads[index].RawText))
                matches[index] = matches[index] with { Doubtful = true };
        return matches;
    }

    private enum RowPlace { Apart, Touching, SameRow }

    /// <summary>Where two reads lie relative to each other, on the boxes <see cref="PositionOverlap"/> would compare.</summary>
    private static RowPlace Place(OverlapRead prior, OverlapRead read)
    {
        var (left, right) = Compared(prior, read);
        if (left is null || right is null || left.Width <= 0 || right.Width <= 0 || left.Height <= 0 || right.Height <= 0) return RowPlace.Apart;
        var horizontal = Math.Min(left.X + left.Width, right.X + right.Width) - Math.Max(left.X, right.X);
        if (horizontal < Math.Min(left.Width, right.Width) / 2) return RowPlace.Apart;
        var centres = Math.Abs(left.Y + left.Height / 2 - (right.Y + right.Height / 2));
        if (centres < Math.Min(left.Height, right.Height) / 2) return RowPlace.SameRow;
        return Math.Min(left.Y + left.Height, right.Y + right.Height) > Math.Max(left.Y, right.Y) ? RowPlace.Touching : RowPlace.Apart;
    }

    private static decimal OverlapRatio(AiBoundingBox? left, AiBoundingBox? right)
    {
        if (left is null || right is null) return 0;
        var intersection = Math.Max(0, Math.Min(left.X + left.Width, right.X + right.Width) - Math.Max(left.X, right.X)) *
                           Math.Max(0, Math.Min(left.Y + left.Height, right.Y + right.Height) - Math.Max(left.Y, right.Y));
        return intersection / (left.Width * left.Height + right.Width * right.Height - intersection);
    }

    /// <summary>Centre of a read's box in pixel rows of the page as stored (the axis segments are planned on); null without a box.</summary>
    private static decimal? Centre(AiReceiptFragment fragment, ReceiptSegmentGeometry geometry)
        => fragment.Bbox is { } box ? geometry.Top + (box.Y + box.Height / 2) * geometry.Height : null;

    private sealed record PrintedSource(RawPrintedFragment Fragment, ReceiptSegmentGeometry Geometry, AiBoundingBox? Box,
        AiBoundingBox? NormalizedBox = null, string? GeometryVersion = null, decimal? Centre = null);
    private sealed record HeaderClaims(string? Name, string? Address, string? Vat, string? Number, string? Date,
        string? Time, string? Currency, string? Total, string? StoreCode = null, string? LegalName = null);
}
