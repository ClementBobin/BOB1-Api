using Bob1.Shared.Contracts.Notifications;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;

namespace Bob1.Modules.Notifications;

public sealed class NotificationsModule : IModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<NotificationsDbContext>(o => o.UseNpgsql(
            configuration.GetConnectionString("Default"),
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory_Notifications")));

        // Firebase: set "Firebase:CredentialsPath" to your service-account JSON to enable real push.
        var credentialsPath = configuration["Firebase:CredentialsPath"];
        if (!string.IsNullOrWhiteSpace(credentialsPath))
        {
            if (FirebaseApp.DefaultInstance is null)
                FirebaseApp.Create(new AppOptions { Credential = GoogleCredential.FromFile(credentialsPath) });
            services.AddSingleton<IPushSender, FcmPushSender>();
        }
        else
        {
            services.AddSingleton<IPushSender, LoggingPushSender>();
        }

        services.AddScoped<PushDispatcher>();
        services.AddScoped<Bob1.Shared.Contracts.Privacy.IPersonalDataContributor, NotificationsPersonalData>();
        services.AddScoped<INotificationsApi, NotificationsApi>();
        services.AddHostedService<RecurringNotificationService>();
        services.AddHostedService<InboxCleanupService>();
        services.AddScoped<IDomainEventHandler<Bob1.Shared.Contracts.Matches.MatchCreated>, MatchCreatedHandler>();
    }

    public async Task InitializeAsync(IServiceProvider services) =>
        await services.GetRequiredService<NotificationsDbContext>().Database.MigrateAsync();
}
