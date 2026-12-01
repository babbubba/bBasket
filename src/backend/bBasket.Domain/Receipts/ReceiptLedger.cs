using System.Collections.ObjectModel;
using static bBasket.Domain.Receipts.LedgerIssueCode;
using static bBasket.Domain.Receipts.LedgerIssueSeverity;

namespace bBasket.Domain.Receipts;

public static class ReceiptLedger
{
    private const decimal MaxFiscalAmount = 9_999_999_999_999_999.99m;
    private const decimal MaxUnitPrice = 99_999_999_999_999.9999m;
    private const decimal MaxQuantity = 999_999_999_999.999999m;

    public static ReceiptLedgerResult Evaluate(ReceiptLedgerInput input)
    {
        var issues = new List<LedgerIssue>();
        ValidateHeader(input, issues);

        var fragments = Index(input.Fragments, fragment => fragment.Id, InvalidEconomicEvidence, issues);
        var lines = Index(input.Lines, line => line.Id, InvalidLineReference, issues);
        var components = Index(input.Components, component => component.Id, DuplicateCanonicalEvent, issues);
        if (input.Components.Count == 0)
            issues.Add(new(MissingEconomicComponent, Review));

        ValidateComponents(input.Components, fragments, lines, components, issues);

        var byLine = input.Components.Where(component => component.LineVersionId.HasValue)
            .ToLookup(component => component.LineVersionId!.Value);
        var includedByParent = input.Components.Where(component =>
                component.Inclusion == LedgerInclusion.IncludedInOther && component.ParentComponentId.HasValue)
            .ToLookup(component => component.ParentComponentId!.Value);
        var lineAmounts = new Dictionary<Guid, LedgerLineAmounts>(lines.Count);
        foreach (var line in lines.Values)
            lineAmounts.Add(line.Id, EvaluateLine(line, byLine[line.Id], includedByParent, issues));

        var counted = input.Components.Where(component => component.Inclusion == LedgerInclusion.Counted).ToArray();
        decimal? due = counted.Length > 0 && issues.All(issue => issue.Severity != Invalid)
            ? counted.Sum(component => component.SignedAmount!.Value)
            : null;
        if (!ValidateDecimal(due, MaxFiscalAmount, 2, null, issues))
            due = null;

        decimal? difference = null;
        if (due is { } computed && input.DeclaredTotal is { } declared)
        {
            difference = computed - declared;
            if (difference != 0m)
                issues.Add(new(TotalMismatch, Review, ExpectedAmount: declared, ActualAmount: computed));
        }

        var paid = EvaluatePayments(input.Payments, input.PaymentsComplete, input.DeclaredTotal ?? due, issues);
        var status = issues.Any(issue => issue.Severity == Invalid) ? LedgerStatus.Invalid
            : issues.Any(issue => issue.Severity is Required or Review) ? LedgerStatus.NeedsReview
            : LedgerStatus.Reconciled;
        return new(status, due, difference, paid, new ReadOnlyDictionary<Guid, LedgerLineAmounts>(lineAmounts),
            issues.AsReadOnly());
    }

    private static void ValidateHeader(ReceiptLedgerInput input, List<LedgerIssue> issues)
    {
        if (input.PurchaseDate is null)
            issues.Add(new(MissingDate, Required));
        if (string.IsNullOrWhiteSpace(input.Currency))
            issues.Add(new(MissingCurrency, Required));
        else if (input.Currency != "EUR")
            issues.Add(new(UnsupportedCurrency, Required));
        if (input.DeclaredTotal is null)
            issues.Add(new(MissingTotal, Required));
        ValidateDecimal(input.DeclaredTotal, MaxFiscalAmount, 2, null, issues);

        if (input.DuplicatePending)
            issues.Add(new(DuplicateCandidate, Required));
        if (!input.CoverageComplete)
            issues.Add(new(IncompleteCoverage, Review));
    }

    private static void ValidateComponents(IReadOnlyList<LedgerComponent> values,
        Dictionary<Guid, LedgerFragment> fragments, Dictionary<Guid, LedgerLine> lines,
        Dictionary<Guid, LedgerComponent> components, List<LedgerIssue> issues)
    {
        var eventKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in values)
        {
            var id = component.Id;
            if (string.IsNullOrWhiteSpace(component.EventKey) || component.EventKey.Length > 160)
                issues.Add(new(InvalidComponent, Invalid, id));
            else if (!eventKeys.Add(component.EventKey))
                issues.Add(new(DuplicateCanonicalEvent, Invalid, id));

            if (component.LineVersionId is { } lineId && !lines.ContainsKey(lineId))
                issues.Add(new(InvalidLineReference, Invalid, id));
            ValidateEvidence(component, fragments, issues);
            ValidateInclusion(component, components, issues);

            if (component.SignedAmount is not { } amount)
            {
                var severity = component.Inclusion == LedgerInclusion.Counted ? Invalid : Review;
                issues.Add(new(MissingLineAmount, severity, id));
            }
            else if (ValidateDecimal(amount, MaxFiscalAmount, 2, id, issues) && !HasValidSign(component.Kind, amount))
            {
                issues.Add(new(InvalidAmount, Invalid, id, ActualAmount: amount));
            }
        }

        foreach (var group in values.Where(component => component.Inclusion == LedgerInclusion.Counted)
            .GroupBy(component => component.PrimarySourceFragmentId))
        {
            ValidateSource(group, fragments.GetValueOrDefault(group.Key), issues);
        }
    }

    private static void ValidateEvidence(LedgerComponent component, Dictionary<Guid, LedgerFragment> fragments,
        List<LedgerIssue> issues)
    {
        var primaryId = component.PrimarySourceFragmentId;
        if (!fragments.TryGetValue(primaryId, out var primary) ||
            primary.Kind is not (LedgerFragmentKind.Economic or LedgerFragmentKind.Unknown))
        {
            issues.Add(new(InvalidEconomicEvidence, Invalid, component.Id));
        }

        if (component.AdditionalEvidence is not { } additional)
            return;

        var unique = new HashSet<Guid> { primaryId };
        if (additional.Any(id => !fragments.ContainsKey(id) || !unique.Add(id)))
            issues.Add(new(InvalidEconomicEvidence, Invalid, component.Id));
    }

    private static void ValidateInclusion(LedgerComponent component, Dictionary<Guid, LedgerComponent> components,
        List<LedgerIssue> issues)
    {
        var id = component.Id;
        if (component.Kind == LedgerComponentKind.Unknown || !Enum.IsDefined(component.Kind))
        {
            var severity = component.Inclusion == LedgerInclusion.Counted ? Invalid : Review;
            issues.Add(new(UnknownEconomicKind, severity, id));
        }
        if (!Enum.IsDefined(component.Inclusion))
            issues.Add(new(InvalidComponent, Invalid, id));
        else if (component.Inclusion == LedgerInclusion.Unknown)
            issues.Add(new(UnknownInclusion, Review, id));

        if (component.Inclusion == LedgerInclusion.IncludedInOther)
        {
            if (component.ParentComponentId is not { } parentId || parentId == id ||
                !components.TryGetValue(parentId, out var parent) || parent.Inclusion != LedgerInclusion.Counted ||
                string.IsNullOrWhiteSpace(component.Reason))
            {
                issues.Add(new(InvalidIncludedParent, Invalid, id));
            }
        }
        else if (component.ParentComponentId.HasValue)
        {
            issues.Add(new(InvalidIncludedParent, Invalid, id));
        }

        if (component.SourceAllocation is { } slot &&
            (slot < 0 || component.Inclusion != LedgerInclusion.Counted))
        {
            issues.Add(new(InvalidSourceAllocation, Invalid, id));
        }
    }

    private static void ValidateSource(IGrouping<Guid, LedgerComponent> group, LedgerFragment? source,
        List<LedgerIssue> issues)
    {
        var claims = group.Select(component => component.SourceAllocation).ToArray();
        if (claims.Distinct().Count() != claims.Length || claims.Length > 1 && claims.Contains(null))
        {
            issues.Add(new(DuplicateEconomicSource, Invalid, group.Key));
            return;
        }

        if (claims[0] is null)
            return;

        if (!group.All(HasRepresentableAmount))
            return;

        var allocated = group.Sum(component => component.SignedAmount!.Value);
        if (source?.AllocationTotal is not { } sourceTotal ||
            !IsRepresentable(sourceTotal, MaxFiscalAmount, 2) || sourceTotal != allocated)
        {
            issues.Add(new(InvalidSourceAllocation, Invalid, group.Key, source?.AllocationTotal, allocated));
        }
    }

    private static LedgerLineAmounts EvaluateLine(LedgerLine line, IEnumerable<LedgerComponent> values,
        ILookup<Guid, LedgerComponent> includedByParent, List<LedgerIssue> issues)
    {
        var lineId = line.Id;
        var principalKind = line.Kind switch
        {
            LedgerLineKind.Product => LedgerComponentKind.Base,
            LedgerLineKind.Service => LedgerComponentKind.Service,
            LedgerLineKind.Deposit => LedgerComponentKind.Deposit,
            LedgerLineKind.Return => LedgerComponentKind.Return,
            _ => LedgerComponentKind.Unknown
        };
        if (principalKind == LedgerComponentKind.Unknown)
            issues.Add(new(UnknownEconomicKind, Review, lineId));

        var components = values.ToArray();
        var principal = components.Where(component => component.Kind == principalKind).ToArray();
        if (principal.Length == 0)
            issues.Add(new(MissingLineAmount, Review, lineId));

        var fiscalValid = ValidateDecimal(line.FiscalAmount, MaxFiscalAmount, 2, lineId, issues);
        var counted = components.Where(component => component.Inclusion == LedgerInclusion.Counted).ToArray();
        var countedPrincipal = counted.Where(component => component.Kind == principalKind).ToArray();
        decimal? net = countedPrincipal.Length > 0 && components.All(component =>
            component.Inclusion != LedgerInclusion.Unknown && HasRepresentableAmount(component))
            ? counted.Sum(component => component.SignedAmount!.Value)
            : null;
        if (!ValidateDecimal(net, MaxFiscalAmount, 2, lineId, issues))
            net = null;

        if (fiscalValid && line.FiscalAmount is { } stated && countedPrincipal.Length > 0 &&
            countedPrincipal.All(HasRepresentableAmount))
        {
            var canonical = countedPrincipal.Sum(component => component.SignedAmount!.Value);
            if (stated != canonical)
                issues.Add(new(LineAmountMismatch, Review, lineId, stated, canonical));
        }

        var extension = CalculateExtension(line, issues);
        if (extension is { } calculated && fiscalValid && line.FiscalAmount is { } fiscal && calculated != fiscal)
        {
            var included = countedPrincipal.SelectMany(component => includedByParent[component.Id]).ToArray();
            if (!included.All(HasRepresentableAmount) ||
                calculated + included.Sum(component => component.SignedAmount!.Value) != fiscal)
            {
                issues.Add(new(QuantityPriceMismatch, Review, lineId, fiscal, calculated));
            }
        }
        return new(extension, net);
    }

    private static decimal? CalculateExtension(LedgerLine line, List<LedgerIssue> issues)
    {
        var quantityValid = ValidateDecimal(line.Quantity, MaxQuantity, 6, line.Id, issues);
        var priceValid = ValidateDecimal(line.UnitPrice, MaxUnitPrice, 4, line.Id, issues);
        if (line.Quantity < 0m || line.Kind == LedgerLineKind.Return && line.Quantity is null or 0m)
        {
            issues.Add(new(InvalidQuantity, Review, line.Id));
            return null;
        }
        if (!quantityValid || !priceValid || line.Quantity is not { } quantity || line.UnitPrice is not { } unitPrice)
            return null;

        var extension = decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);
        if (line.Kind == LedgerLineKind.Return || line.Kind == LedgerLineKind.Deposit && line.FiscalAmount < 0m)
            extension = -decimal.Abs(extension);
        return ValidateDecimal(extension, MaxFiscalAmount, 2, line.Id, issues) ? extension : null;
    }

    private static decimal? EvaluatePayments(IReadOnlyList<LedgerPayment> payments, bool complete, decimal? due,
        List<LedgerIssue> issues)
    {
        if (payments.Count == 0)
            return null;

        var representable = true;
        foreach (var payment in payments)
        {
            var appliedValid = ValidateDecimal(payment.AppliedAmount, MaxFiscalAmount, 2, payment.Id, issues);
            var tenderValid = ValidateDecimal(payment.Tendered, MaxFiscalAmount, 2, payment.Id, issues);
            var changeValid = ValidateDecimal(payment.Change, MaxFiscalAmount, 2, payment.Id, issues);
            representable &= appliedValid && tenderValid && changeValid;
            if (payment.Tendered < 0m || payment.Change < 0m)
            {
                issues.Add(new(InvalidAmount, Invalid, payment.Id));
                representable = false;
            }
            else if (appliedValid && tenderValid && changeValid && payment.Tendered is { } tendered &&
                payment.Change is { } change && payment.AppliedAmount is { } applied && tendered - change != applied)
            {
                issues.Add(new(PaymentMismatch, Review, payment.Id, tendered - change, applied));
            }
        }

        if (payments.Any(payment => payment.AppliedAmount is null))
        {
            issues.Add(new(IncompletePayments, complete ? Review : Warning));
            return null;
        }
        if (!representable)
            return null;

        var total = payments.Sum(payment => payment.AppliedAmount!.Value);
        if (!ValidateDecimal(total, MaxFiscalAmount, 2, null, issues))
            return null;
        // A shortfall is only a mismatch once every payment is known; an excess never is "incomplete": the applied payments already
        // exceed what is due (typically the payment detail of a footer counted again), so it is reported even while payments
        // are still being collected.
        if (due is { } expected && total != expected && (complete || total > expected))
            issues.Add(new(PaymentMismatch, Review, ExpectedAmount: expected, ActualAmount: total));
        // A shortfall while payments may still be missing is not a mismatch, but it is never silent: the payment reconciliation
        // is reported as not verifiable, with what is applied against what is due. Nothing is added to make it balance.
        else if (due is { } owed && total < owed)
            issues.Add(new(IncompletePayments, Warning, ExpectedAmount: owed, ActualAmount: total));
        return total;
    }

    private static bool HasValidSign(LedgerComponentKind kind, decimal amount) => kind switch
    {
        LedgerComponentKind.Discount or LedgerComponentKind.Return => amount < 0m,
        LedgerComponentKind.Base or LedgerComponentKind.Service => amount >= 0m,
        _ => true
    };

    private static bool IsRepresentable(decimal value, decimal max, int scale)
        => value >= -max && value <= max && decimal.Round(value, scale) == value;

    private static bool HasRepresentableAmount(LedgerComponent component)
        => component.SignedAmount is { } amount && IsRepresentable(amount, MaxFiscalAmount, 2);

    private static bool ValidateDecimal(decimal? value, decimal max, int scale, Guid? id, List<LedgerIssue> issues)
    {
        if (value is not { } amount || IsRepresentable(amount, max, scale))
            return true;

        var code = amount < -max || amount > max ? AmountOutOfRange : InvalidAmount;
        issues.Add(new(code, Invalid, id, ActualAmount: amount));
        return false;
    }

    private static Dictionary<Guid, T> Index<T>(IReadOnlyList<T> values, Func<T, Guid> id,
        LedgerIssueCode error, List<LedgerIssue> issues)
    {
        var result = new Dictionary<Guid, T>(values.Count);
        foreach (var value in values)
        {
            var key = id(value);
            if (key == Guid.Empty || !result.TryAdd(key, value))
                issues.Add(new(error, Invalid, key));
        }
        return result;
    }
}
