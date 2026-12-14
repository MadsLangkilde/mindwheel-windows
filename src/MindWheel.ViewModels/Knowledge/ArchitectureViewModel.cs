using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Knowledge;

public enum ArchitectureTab { Notes, Diagrams, Artifacts }

public sealed record ArtifactRow(EntrySummary Entry, string Url)
{
    public string Title => Entry.Title;
    public string Summary => Entry.Summary;
}

/// <summary>
/// Architecture: its notes, every Mermaid diagram in them (each opens larger in a window of its own to zoom and move
/// around), and the Claude artifacts saved as links.
/// </summary>
public sealed partial class ArchitectureViewModel(AppServices services) : EntryListViewModel(services, "architecture", "Architecture")
{
    public ObservableCollection<ArchitectureDiagram> Diagrams { get; } = [];
    public ObservableCollection<ArtifactRow> Artifacts { get; } = [];

    [ObservableProperty] private ArchitectureTab _tab = ArchitectureTab.Notes;
    [ObservableProperty] private bool _diagramsLoading;

    public bool IsNotes => Tab == ArchitectureTab.Notes;
    public bool IsDiagrams => Tab == ArchitectureTab.Diagrams;
    public bool IsArtifacts => Tab == ArchitectureTab.Artifacts;
    public string DiagramsEmpty => "No diagrams yet. A Mermaid block in an architecture note shows here.";
    public string ArtifactsEmpty => "No artifacts yet. Save a link to a Claude artifact as an architecture note.";

    partial void OnTabChanged(ArchitectureTab value)
    {
        OnPropertyChanged(nameof(IsNotes));
        OnPropertyChanged(nameof(IsDiagrams));
        OnPropertyChanged(nameof(IsArtifacts));
        if (value == ArchitectureTab.Diagrams) _ = LoadDiagramsAsync();
    }

    protected override async Task LoadCoreAsync()
    {
        await base.LoadCoreAsync();
        Replace(Artifacts, Entries.Select(r => r.Entry)
            .Where(e => e.Fields.TryGetValue("kind", out var k) && k == "artifact" && e.Fields.TryGetValue("url", out var u) && ArtifactLink.IsArtifact(u))
            .Select(e => new ArtifactRow(e, e.Fields["url"].Trim())));
        if (Tab == ArchitectureTab.Diagrams) await LoadDiagramsAsync();
    }

    /// <summary>The diagrams are in the notes' bodies: each note is read once per load.</summary>
    private async Task LoadDiagramsAsync()
    {
        DiagramsLoading = true;
        try
        {
            var notes = Entries.Select(r => r.Entry).ToList();
            var bodies = await Task.WhenAll(notes.Select(async e =>
            {
                try
                {
                    var d = await Api.EntryAsync(e.Id);
                    return (e.Id, e.Title, d.Body);
                }
                catch (Exception)
                {
                    return (e.Id, e.Title, "");
                }
            }));
            Replace(Diagrams, ArchitectureDiagram.Gather(bodies));
        }
        finally
        {
            DiagramsLoading = false;
        }
    }

    [RelayCommand] private void OpenDiagram(ArchitectureDiagram d) => Services.Navigator.OpenDiagram(d.Source, $"{d.Title} · {d.Kind}");
    [RelayCommand] private void OpenArtifact(ArtifactRow a) => Services.Navigator.OpenUrl(a.Url);
}
