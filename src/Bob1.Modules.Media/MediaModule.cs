using Bob1.Shared.Contracts.Media;

namespace Bob1.Modules.Media;

public sealed class MediaModule : IModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<MediaDbContext>(o => o.UseNpgsql(
            configuration.GetConnectionString("Default"),
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory_Media")));
        services.AddScoped<IMediaApi, MediaApi>();
        services.AddScoped<Bob1.Shared.Contracts.Privacy.IPersonalDataContributor, MediaPersonalData>();
    }

    public async Task InitializeAsync(IServiceProvider services) =>
        await services.GetRequiredService<MediaDbContext>().Database.MigrateAsync();
}
