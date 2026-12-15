using Bob1.Shared.Contracts.Club;
using Bob1.Shared.Contracts.Identity;

namespace Bob1.Modules.Messaging.Application;

/// <summary>
/// Who may start a direct chat with whom. Children write to the people of their teams, their coaches and the families of
/// their teammates; nobody can write to a stranger. Admins reach everybody.
/// </summary>
internal sealed class ContactRules(IIdentityApi identity, IClubApi club, ICurrentUser user)
{
    public async Task<bool> CanContactAsync(Guid targetId, CancellationToken ct) =>
        user.IsInRole(Policies.Admin) || (await ContactsAsync(ct)).Contains(targetId);

    public async Task<HashSet<Guid>> ContactsAsync(CancellationToken ct)
    {
        // My teams, those of my family's players (a parent follows their children), and the teams I coach.
        var people = new List<Guid> { user.UserId };
        if (user.FamilyId is { } family) people.AddRange(await identity.GetUserIdsOfFamilyAsync(family, ct));
        var teams = new HashSet<Guid>();
        foreach (var p in people.Distinct()) teams.UnionWith(await identity.GetTeamIdsOfUserAsync(p, ct));
        teams.UnionWith(await club.GetTeamIdsCoachedByAsync(user.UserId, ct));

        var contacts = new HashSet<Guid>(await identity.GetUserIdsByTeamsAsync(teams.ToList(), ct));   // players + their families
        foreach (var t in teams)
            if ((await club.GetTeamAsync(t, ct))?.CoachUserId is { } coach) contacts.Add(coach);
        contacts.UnionWith(await identity.GetUserIdsByRoleAsync("Admin", ct));
        contacts.Remove(user.UserId);
        return contacts;
    }
}
