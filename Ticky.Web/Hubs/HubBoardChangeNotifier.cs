namespace Ticky.Web.Hubs;

/// <summary>
/// Sends <see cref="UpdateHub.BoardChange"/> to everyone viewing the boards. Guid.Empty is no page's id, so every viewer
/// reloads, the one who made the change included.
/// </summary>
public class HubBoardChangeNotifier(IHubContext<UpdateHub> hub) : IBoardChangeNotifier
{
    public async Task NotifyAsync(IEnumerable<int> boardIds)
    {
        foreach (var boardId in boardIds.Distinct())
            await hub.Clients.Group(UpdateHub.BoardGroup(boardId)).SendAsync(nameof(UpdateHub.BoardChange), boardId, Guid.Empty);
    }
}
