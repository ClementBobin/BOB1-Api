namespace Bob1.Modules.Training;

public sealed class TrainingModule : IModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<TrainingDbContext>(o => o.UseNpgsql(
            configuration.GetConnectionString("Default"),
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory_Training")));

        services.AddScoped<Bob1.Shared.Contracts.Privacy.IPersonalDataContributor, TrainingPersonalData>();
        services.AddScoped<TrainingService>();
        services.AddHostedService<TrainingReminderService>();
    }

    public async Task InitializeAsync(IServiceProvider services) =>
        await services.GetRequiredService<TrainingDbContext>().Database.MigrateAsync();
}
