namespace bBasket.Infrastructure.Processing;

internal static class QuartzStoreSchema
{
    internal static string Install481()
    {
        const string resource = "bBasket.Infrastructure.Processing.Sql.quartz_4_8_1_postgres.sql";
        using var stream = typeof(QuartzStoreSchema).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("The Quartz 4.8.1 schema resource is missing.");
        using var reader = new StreamReader(stream);
        return "SET LOCAL search_path TO quartz, pg_catalog;\n" + reader.ReadToEnd()
            + "\nSET LOCAL search_path TO DEFAULT;";
    }

    internal const string Uninstall481 = """
        DROP TABLE quartz.qrtz_fired_triggers, quartz.qrtz_paused_trigger_grps, quartz.qrtz_paused_job_grps,
          quartz.qrtz_scheduler_state, quartz.qrtz_locks, quartz.qrtz_simprop_triggers,
          quartz.qrtz_simple_triggers, quartz.qrtz_cron_triggers, quartz.qrtz_blob_triggers,
          quartz.qrtz_triggers, quartz.qrtz_job_details, quartz.qrtz_calendars,
          quartz.qrtz_execution_history, quartz.qrtz_misfire_history, quartz.qrtz_job_status;
        DROP SCHEMA quartz;
        """;
}
