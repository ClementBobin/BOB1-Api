namespace Bob1.Modules.Messaging;

public static class MessagingEndpoints
{
    /// <summary>Maps the SignalR hub (/hubs/chat). The JWT may come as ?access_token= (browsers and mobile clients cannot set headers on WebSockets).</summary>
    public static IEndpointRouteBuilder MapMessagingHub(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<ChatHub>("/hubs/chat");
        return endpoints;
    }
}
