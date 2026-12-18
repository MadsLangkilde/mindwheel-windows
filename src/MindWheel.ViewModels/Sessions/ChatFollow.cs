namespace MindWheel.ViewModels.Sessions;

/// <summary>
/// Where a conversation's view goes as it changes, as on the Mac: it opens at the newest message and keeps the end in
/// view while the user is there; scrolled up, nothing moves it, and following starts again only back at the end. The
/// user's own message, and a turn it started (a typed message, an option, Approve), always take it to the end. Nothing
/// moves it while the user scrolls.
/// </summary>
public sealed class ChatFollow
{
    /// <summary>Following stops once the view is this far from the end…</summary>
    public const double Leave = 60;
    /// <summary>…and starts again this close to it.</summary>
    public const double Return = 6;

    private bool _shown;

    public bool AtEnd { get; private set; } = true;
    public bool Scrolling { get; private set; }

    /// <summary>The view moved: <paramref name="gap"/> is how far its bottom is from the end.</summary>
    public void Viewed(double gap, bool intermediate)
    {
        Scrolling = intermediate;
        AtEnd = AtEnd ? gap < Leave : gap < Return;
    }

    /// <summary>
    /// The rows changed (a refresh replaces them all): whether to go to the end. The first rows do; later changes only
    /// while the view is at the end and the user isn't scrolling, so a refresh never pulls the view from where they read.
    /// </summary>
    public bool RowsChanged(int count)
    {
        if (!_shown)
        {
            if (count == 0) return false;
            _shown = true;
            AtEnd = true;
            return true;
        }
        return AtEnd && !Scrolling;
    }

    /// <summary>The conversation asks for its end (<see cref="ChatViewModel.EndWanted"/>): always.</summary>
    public bool Wanted()
    {
        AtEnd = true;
        return true;
    }
}
