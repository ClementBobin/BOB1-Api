
namespace Bob1.Modules.Messaging;

public sealed class MessagingModule : IModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<MessagingDbContext>(o => o.UseNpgsql(
            configuration.GetConnectionString("Default"),
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory_Messaging")));

        // Real-time channel (maps to /hubs/chat, see MessagingEndpoints.MapMessagingHub).
        services.AddSignalR();
        services.AddSingleton<ChatPublisher>();

        // Link previews: fetched by the server, so only through a handler that refuses private addresses.
        services.AddHttpClient(LinkPreviewFetcher.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 3,
                ConnectTimeout = TimeSpan.FromSeconds(3),
                ConnectCallback = SafeConnect.ConnectAsync
            });
        services.AddScoped<LinkPreviewFetcher>();
        services.AddSingleton<PreviewQueue>();
        services.AddHostedService<PreviewWorker>();

        services.AddScoped<Bob1.Shared.Contracts.Privacy.IPersonalDataContributor, MessagingPersonalData>();
        services.AddScoped<MessageViews>();
        services.AddScoped<ContactRules>();
        services.AddScoped<ConversationService>();
        services.AddScoped<MessageService>();
    }

    public async Task InitializeAsync(IServiceProvider services) =>
        await services.GetRequiredService<MessagingDbContext>().Database.MigrateAsync();
}
