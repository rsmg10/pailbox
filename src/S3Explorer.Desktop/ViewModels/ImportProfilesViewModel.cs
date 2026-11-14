using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S3Explorer.Core.Import;
using S3Explorer.Desktop.Services;

namespace S3Explorer.Desktop.ViewModels;

public sealed partial class ImportCandidate(ImportedProfile imported, bool exists) : ObservableObject
{
    public ImportedProfile Imported { get; } = imported;
    public string Name => Imported.Profile.Name;
    public string Endpoint => Imported.Profile.Endpoint.ToString();
    public string Source => Imported.Source;
    public bool Exists { get; } = exists;
    public string Note => Exists ? "already exists — will be replaced" : "";

    [ObservableProperty] private bool _isSelected = !exists;
}

public sealed partial class ImportProfilesViewModel : DialogViewModel
{
    private readonly AppServices _services;

    public ImportProfilesViewModel(AppServices services, IEnumerable<ImportedProfile>? found = null)
    {
        _services = services;
        var candidates = found?.ToList() ?? Discover();
        foreach (var c in candidates) Candidates.Add(new ImportCandidate(c, services.Profiles.Find(c.Profile.Name) != null));
        Message = Candidates.Count == 0
            ? "No profiles with static keys found in ~/.aws/credentials, ~/.aws/config or rclone.conf."
            : $"Found {Candidates.Count} profile(s).";
    }

    public override string Title => "Import connections";
    public ObservableCollection<ImportCandidate> Candidates { get; } = [];

    [ObservableProperty] private string _message;

    public int Imported { get; private set; }

    private static List<ImportedProfile> Discover()
    {
        var found = new List<ImportedProfile>();
        try { found.AddRange(AwsConfigImporter.ImportFromDefaultLocation()); } catch (IOException) { }
        try { found.AddRange(RcloneConfigImporter.ImportFromDefaultLocation()); } catch (IOException) { }
        return found;
    }

    [RelayCommand]
    private void Import()
    {
        foreach (var candidate in Candidates.Where(c => c.IsSelected))
        {
            _services.Secrets.Set(candidate.Name, candidate.Imported.SecretKey);
            _services.Profiles.Upsert(candidate.Imported.Profile);
            Imported++;
        }
        Close(Imported > 0);
    }
}
