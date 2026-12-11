namespace Ticky.Internal.Services;

/// <summary>
/// Tells the people who have boards open that something on them changed, so their pages load the board again. The web
/// app sends it over its live-update hub; elsewhere, like in tests, there may be none.
/// </summary>
public interface IBoardChangeNotifier
{
    Task NotifyAsync(IEnumerable<int> boardIds);
}
