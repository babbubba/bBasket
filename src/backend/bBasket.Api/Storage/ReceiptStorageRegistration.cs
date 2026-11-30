using bBasket.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace bBasket.Api.Storage;

internal static class ReceiptStorageRegistration
{
    public static void AddReceiptStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IObjectStorage>(_ => new FileSystemObjectStorage(configuration["Storage:RootPath"]));
        services.AddScoped<ReceiptUploadService>();
        services.AddScoped<StorageMaintenance>();
    }

    public static async Task<int> RunSweepAsync(IServiceProvider services)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
            Console.WriteLine($"Storage sweep completed. Expired stages: {result.ExpiredStages}. Removed objects: {result.RemovedObjects}.");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or
                                           ReceiptStorageException or Npgsql.NpgsqlException or InvalidOperationException)
        {
            Console.Error.WriteLine("Storage sweep failed. Check the private database and storage configuration.");
            return 1;
        }
    }
}
