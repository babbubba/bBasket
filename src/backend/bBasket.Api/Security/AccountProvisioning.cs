using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Security;

internal static class AccountProvisioning
{
    public static async Task<int> RunAsync(IServiceProvider services, string file)
    {
        AccountInput? input;
        try
        {
            await using var stream = File.OpenRead(file);
            var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            settings.Converters.Add(new JsonStringEnumConverter<AccountCapability>(allowIntegerValues: false));
            input = await JsonSerializer.DeserializeAsync<AccountInput>(stream, settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("The private account configuration could not be read.");
            return 2;
        }

        if (input is null || !IdentityEndpoints.IsValidEmail(input.Email) || string.IsNullOrEmpty(input.Password) ||
            input.Password.Length > 1024 || input.WorkspaceId == Guid.Empty || input.WorkspaceName?.Length > 120 ||
            (input.WorkspaceId is null && (input.Capabilities is not { Length: > 0 } ||
                input.Capabilities.Contains(AccountCapability.ConfirmReceiptDiscrepancy))))
        {
            Console.Error.WriteLine("The private account configuration is incomplete or invalid.");
            return 2;
        }

        var users = services.GetRequiredService<UserManager<BasketUser>>();
        var db = services.GetRequiredService<BasketDbContext>();
        var email = input.Email!.Trim();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            if (await users.FindByEmailAsync(email) is not null)
            {
                Console.Error.WriteLine("The account already exists. Provisioning creates accounts only.");
                return 1;
            }

            var user = new BasketUser { Id = Guid.NewGuid(), Email = email, UserName = email, EmailConfirmed = true };
            var result = await users.CreateAsync(user, input.Password);
            if (!result.Succeeded)
            {
                Console.Error.WriteLine("Identity rejected account provisioning. Check username and password policy.");
                return 1;
            }

            if (input.WorkspaceId is { } workspaceId)
            {
                var workspace = await db.Workspaces.FindAsync(workspaceId);
                if (workspace is null && !string.IsNullOrWhiteSpace(input.WorkspaceName))
                {
                    workspace = new Workspace { Id = workspaceId, Name = input.WorkspaceName.Trim() };
                    db.Workspaces.Add(workspace);
                }

                if (workspace is not { IsActive: true })
                {
                    Console.Error.WriteLine("The workspace is inactive or is missing a name for provisioning.");
                    return 1;
                }

                db.WorkspaceAccesses.Add(new WorkspaceAccess { WorkspaceId = workspaceId, UserId = user.Id });
            }

            foreach (var capability in (input.Capabilities ?? []).Distinct())
            {
                db.AccountGrants.Add(new AccountGrant { UserId = user.Id, Capability = capability });
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception exception) when (exception is DbUpdateException or NpgsqlException or InvalidOperationException)
        {
            Console.Error.WriteLine("Account provisioning failed. Verify database readiness and configuration.");
            return 1;
        }

        Console.WriteLine("Account provisioned.");
        return 0;
    }

    private sealed record AccountInput(string? Email, string? Password, Guid? WorkspaceId, string? WorkspaceName,
        AccountCapability[]? Capabilities);
}
