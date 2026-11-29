using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Quartz;

var builder = WebApplication.CreateBuilder(args);
var probeConnection = Environment.GetEnvironmentVariable("BBASKET_T04_PROBE_CONNECTION");
builder.Services.AddDbContext<ProbeDb>(options =>
    options.UseNpgsql(probeConnection ?? "Host=127.0.0.1;Database=unused;Username=unused",
        npgsql => npgsql.SetPostgresVersion(18, 0)));
builder.Services
    .AddIdentityApiEndpoints<IdentityUser>()
    .AddEntityFrameworkStores<ProbeDb>();
builder.Services.AddOpenApi();
builder.Services.AddQuartz(options =>
{
    options.UseDefaultThreadPool(pool => pool.MaxConcurrency = 1);
    options.UsePersistentStore(store =>
    {
        store.UsePostgres(probeConnection ?? "Host=127.0.0.1;Database=unused;Username=unused");
        store.ConfigureStore(settings =>
        {
            settings.StoreJobDataAsStrings = true;
            settings.TablePrefix = "quartz.qrtz_";
        });
    });
});
builder.Services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

if (probeConnection is null)
{
    Console.WriteLine("net10 EF/Npgsql/Identity/OpenAPI/Quartz registration compiled");
    return;
}

await using var app = builder.Build();
var factory = app.Services.GetRequiredService<ISchedulerFactory>();
var scheduler = await factory.GetScheduler();
var jobKey = new JobKey("t04-stub", "processing");
var triggerKey = new TriggerKey("t04-stub-attempt-1", "processing");

if (args.Contains("--enqueue"))
{
    var job = JobBuilder.Create<StubJob>().WithIdentity(jobKey).RequestRecovery().Build();
    var trigger = TriggerBuilder.Create().WithIdentity(triggerKey)
        .StartNow()
        .WithSimpleSchedule(schedule => schedule.WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
        .Build();
    await scheduler.ScheduleJob(job, trigger);
    Console.WriteLine(await scheduler.Exists(triggerKey) ? "persistent trigger visible before stop" : "trigger missing");
}
else
{
    if (!await scheduler.Exists(triggerKey))
    {
        throw new InvalidOperationException("Trigger missing after host restart.");
    }

    await scheduler.Start();
    await StubJob.Execution.Task.WaitAsync(TimeSpan.FromSeconds(30));
    Console.WriteLine("persistent trigger executed after process restart");
}

await scheduler.Shutdown();

sealed class ProbeDb(DbContextOptions<ProbeDb> options) : IdentityDbContext(options);

sealed class StubJob : IJob
{
    public static TaskCompletionSource Execution { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        Execution.TrySetResult();
        return ValueTask.CompletedTask;
    }
}
