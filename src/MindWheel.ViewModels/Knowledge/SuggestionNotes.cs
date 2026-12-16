namespace MindWheel.ViewModels.Knowledge;

/// <summary>What the user wrote on each suggestion: worked into it by Claude, on the Mac, when it is added.</summary>
public sealed class SuggestionNotes
{
    private readonly Dictionary<string, string> _notes = [];

    public void Set(string id, string text) => _notes[id] = text;
    public string Get(string id) => _notes.TryGetValue(id, out var n) ? n.Trim() : "";
    public void Clear(string id) => _notes.Remove(id);
}

/// <summary>A page with suggestion cards whose note boxes write here.</summary>
public interface IHasSuggestionNotes
{
    SuggestionNotes SuggestionNotes { get; }
}
