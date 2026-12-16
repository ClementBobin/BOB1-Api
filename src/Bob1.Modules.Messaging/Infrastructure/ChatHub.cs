using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Bob1.Modules.Messaging.Infrastructure;

/// <summary>
/// Real-time channel: each connected user joins the group of their user id; the server pushes
/// <c>message</c> (a MessageDto, new or changed) and <c>conversation</c> (members/title changed) events.
/// Clients send nothing through it: writes go through the REST API, so every rule is enforced in one place.
/// </summary>
[Authorize]
internal sealed class ChatHub : Hub
{
    public static string GroupOf(Guid userId) => $"user:{userId}";

    public override async Task OnConnectedAsync()
    {
        if (Guid.TryParse(Context.User?.FindFirst("sub")?.Value, out var userId))
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupOf(userId));
        await base.OnConnectedAsync();
    }
}

internal sealed class ChatPublisher(IHubContext<ChatHub> hub, ILogger<ChatPublisher> log)
{
    public async Task PublishAsync(IEnumerable<Guid> userIds, string method, object payload, CancellationToken ct = default)
    {
        var groups = userIds.Distinct().Select(ChatHub.GroupOf).ToList();
        if (groups.Count == 0) return;
        try { await hub.Clients.Groups(groups).SendAsync(method, payload, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Chat real-time publish failed"); }
    }
}
