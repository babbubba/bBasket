using Xunit;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// The amount-integrity matrix and the end-to-end retry/reprocess tests are PostgresFact/PostgresTheory: without a database they are
/// silently skipped. The CI backend job sets BBASKET_REQUIRE_POSTGRES=true, so a missing or empty BBASKET_TEST_POSTGRES fails the build
/// instead of skipping them. Locally (variable unset) this test passes and the database tests are skipped as before.
/// </summary>
public sealed class IntegrityCiGuardTests
{
    [Fact]
    public void Integrity_tests_never_skip_for_a_missing_database_when_PostgreSQL_is_required()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("BBASKET_REQUIRE_POSTGRES"), "true", StringComparison.OrdinalIgnoreCase)) return;
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)),
            $"BBASKET_REQUIRE_POSTGRES=true but {IdentityDatabase.ConnectionVariable} is empty: the PostgreSQL integrity tests would be skipped.");
    }
}
