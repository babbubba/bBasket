using bBasket.Api.Market;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// The deploy option of the price publication (ADR-36 addendum of 2026-12-09) as the host binds it: absent means the automatic
/// publication is suspended, the compose environment name turns it on, and a value that is not a boolean stops the host.
/// </summary>
public sealed class PricePublicationOptionsTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public void Without_configuration_extracted_amounts_are_not_trusted()
    {
        using var scope = factory.Services.CreateScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<IOptionsMonitor<PricePublicationOptions>>().CurrentValue.TrustExtractedAmounts);
    }

    [Fact]
    public void The_environment_variable_of_the_compose_files_turns_the_trust_on()
    {
        const string variable = "PricePublication__TrustExtractedAmounts";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            // The name the compose files set, as the environment provider maps it ("__" is the section separator).
            [variable.Replace("__", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal)] = "true"
        }).Build();
        var options = new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddOptions<PricePublicationOptions>()
            .BindConfiguration(PricePublicationOptions.SectionName).Services.BuildServiceProvider()
            .GetRequiredService<IOptions<PricePublicationOptions>>().Value;
        Assert.True(options.TrustExtractedAmounts);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void The_host_binds_the_section(string value, bool expected)
    {
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["PricePublication:TrustExtractedAmounts"] = value })));
        using var scope = configured.Services.CreateScope();
        Assert.Equal(expected, scope.ServiceProvider.GetRequiredService<IOptionsMonitor<PricePublicationOptions>>().CurrentValue.TrustExtractedAmounts);
    }

    [Fact]
    public async Task A_value_that_is_not_a_boolean_stops_the_host()
    {
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["PricePublication:TrustExtractedAmounts"] = "maybe" })));
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => configured.CreateClient()));
        Assert.Contains("TrustExtractedAmounts", exception.ToString(), StringComparison.Ordinal);
    }
}

/// <summary>The deploy option as a switch of the test host (<see cref="IdentityDatabase.PricePublication"/>).</summary>
internal sealed class PricePublicationSwitch : IOptionsMonitor<PricePublicationOptions>
{
    public bool TrustExtractedAmounts { get; set; } = true;
    public PricePublicationOptions CurrentValue => new() { TrustExtractedAmounts = TrustExtractedAmounts };
    public PricePublicationOptions Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<PricePublicationOptions, string?> listener) => null;
}
