using System.Threading.Channels;

namespace Bob1.Modules.Messaging.Application;

/// <summary>Link previews are fetched after the message is delivered: sending never waits for a slow website.</summary>
internal sealed class PreviewQueue
{
    private readonly Channel<(Guid MessageId, string Url)> _channel =
        Channel.CreateBounded<(Guid, string)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Enqueue(Guid messageId, string url) => _channel.Writer.TryWrite((messageId, url));
    public IAsyncEnumerable<(Guid MessageId, string Url)> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

internal sealed class PreviewWorker(PreviewQueue queue, IServiceScopeFactory scopes, ILogger<PreviewWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (messageId, url) in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var fetcher = scope.ServiceProvider.GetRequiredService<LinkPreviewFetcher>();
                var data = await fetcher.FetchAsync(url, stoppingToken);
                if (data is null) continue;

                var db = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
                var views = scope.ServiceProvider.GetRequiredService<MessageViews>();
                var message = await views.LoadAsync(messageId, stoppingToken);
                // Deleted or edited meanwhile (the edit fetches its own preview): nothing to attach.
                if (message is null || message.IsDeleted || message.Preview is not null || LinkPreviewFetcher.FirstUrl(message.Body) != url) continue;

                message.SetPreview(LinkPreview.Create(message.Id, data.Url, data.Title, data.Description, data.ImageUrl, data.SiteName));
                await db.SaveChangesAsync(stoppingToken);

                var members = await db.Participants.AsNoTracking()
                    .Where(p => p.ConversationId == message.ConversationId && p.LeftAtUtc == null).Select(p => p.UserId).ToListAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<ChatPublisher>()
                    .PublishAsync(members, "message", await views.ToDtoAsync(message, null, stoppingToken), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Link preview job failed"); }
        }
    }
}
