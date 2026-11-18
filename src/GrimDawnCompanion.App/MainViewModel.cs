using Avalonia.Collections;
using Avalonia.Data;
using Avalonia.Threading;
using GrimDawnCompanion.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GrimDawnCompanion.App;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private string _searchText = "";
    private string _selectedCategory = "All Categories";
    private string _selectedSource = "All Content";
    private ItemRecord? _selectedItem;
    private string _statusTitle = "Starting";
    private string _statusDetail = "Locating Grim Dawn…";
    private double _progress;
    private bool _isBusy;
    private bool _isConnected;
    private string _gameDirectory = "Not detected";
    private CompatibilityReport? _compatibility;
    private string _blueprintSearch = "";
    private string _tokenSearch = "";
    private ItemRecord? _selectedBlueprint;
    private QuestTokenRecord? _selectedToken;
    private string _tokenState = "Not Checked";
    private CharacterResources? _resources;
    private PositionBookmark? _selectedBookmark;
    private bool _navigationAvailable;
    private bool _navigationActive;
    private string _navigationStatusText = "Connect to Grim Dawn to enable temporary map markers.";

    public ObservableCollection<ItemRecord> Items { get; } = [];
    public ObservableCollection<string> Categories { get; } = ["All Categories"];
    public ObservableCollection<string> Sources { get; } = ["All Content"];
    public ObservableCollection<SpawnProfile> Profiles { get; } = [];
    public ObservableCollection<SpawnEntry> SelectedProfileEntries { get; } = [];
    private SpawnProfile? _selectedProfile;
    public SpawnProfile? SelectedProfile
    {
        get => _selectedProfile;
        set { if (Set(ref _selectedProfile, value)) { RefreshProfileEntries(); OnPropertyChanged(nameof(HasProfile)); } }
    }
    public bool HasProfile => _selectedProfile is not null;
    public void RefreshProfileEntries()
    {
        SelectedProfileEntries.Clear();
        if (_selectedProfile is not null) foreach (var e in _selectedProfile.Entries) SelectedProfileEntries.Add(e);
    }
    public ObservableCollection<string> Slots { get; } = ["All Types"];
    public ObservableCollection<string> DamageOptions { get; } = ["Any Damage"];
    public ObservableCollection<string> ResistOptions { get; } = ["Any Resistance"];
    private string _selectedSlot = "All Types", _selectedDamage = "Any Damage", _selectedResist = "Any Resistance";
    public string SelectedSlot { get => _selectedSlot; set { if (Set(ref _selectedSlot, string.IsNullOrWhiteSpace(value) ? "All Types" : value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public string SelectedDamage { get => _selectedDamage; set { if (Set(ref _selectedDamage, string.IsNullOrWhiteSpace(value) ? "Any Damage" : value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public string SelectedResist { get => _selectedResist; set { if (Set(ref _selectedResist, string.IsNullOrWhiteSpace(value) ? "Any Resistance" : value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public ObservableCollection<ItemRecord> FilteredItems { get; } = [];
    public ObservableCollection<SymbolVerification> Symbols { get; } = [];
    public ObservableCollection<ItemRecord> Blueprints { get; } = [];
    public ObservableCollection<QuestTokenRecord> QuestTokens { get; } = [];
    public ObservableCollection<PositionBookmark> PositionBookmarks { get; } = [];
    public ObservableCollection<ItemRecord> FilteredBlueprints { get; } = [];
    public ObservableCollection<QuestTokenRecord> FilteredQuestTokens { get; } = [];

    public MainViewModel()
    {
        RefreshFilteredItems();
        RefreshFilteredBlueprints();
        RefreshFilteredQuestTokens();
    }

    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public string SelectedCategory { get => _selectedCategory; set { if (Set(ref _selectedCategory, string.IsNullOrWhiteSpace(value) ? "All Categories" : value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public string SelectedSource { get => _selectedSource; set { if (Set(ref _selectedSource, string.IsNullOrWhiteSpace(value) ? "All Content" : value)) { RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); } } }
    public ItemAffixIndex AffixIndex { get; private set; } = new([]);
    public ObservableCollection<AffixChoice> PrefixChoices { get; } = [AffixChoice.None];
    public ObservableCollection<AffixChoice> SuffixChoices { get; } = [AffixChoice.None];
    private AffixChoice _selectedPrefix=AffixChoice.None,_selectedSuffix=AffixChoice.None;
    public AffixChoice SelectedPrefix { get=>_selectedPrefix; set=>Set(ref _selectedPrefix,value ?? AffixChoice.None); }
    public AffixChoice SelectedSuffix { get=>_selectedSuffix; set=>Set(ref _selectedSuffix,value ?? AffixChoice.None); }
    public bool HasPrefixChoices => PrefixChoices.Count>1;
    public bool HasSuffixChoices => SuffixChoices.Count>1;
    public string AffixHint => HasPrefixChoices || HasSuffixChoices ? "Choose compatible prefixes and suffixes from the installed game data. Higher-tier affixes may increase item requirements. Select None to leave that affix unchanged from the base item." : "No compatible prefix or suffix options were found for this item.";
    private SetIndex _setIndex = SetIndex.Empty;
    private DropIndex _dropIndex = DropIndex.Empty;
    public string DropText => _selectedItem is null ? "" : _dropIndex.Describe(_selectedItem.RecordPath);
    public bool HasDropText => DropText.Length > 0;
    public IReadOnlyList<ItemRecord> SelectedSetPieces => _setIndex.PiecesOf(_selectedItem);
    public bool HasSet => SelectedSetPieces.Count > 1;
    public string SetText => !HasSet ? "" : $"{_selectedItem!.SetName} ({SelectedSetPieces.Count} pieces)\n" + string.Join("\n", SelectedSetPieces.Select(p => "• " + p.Name + (p.Slot.Length > 0 ? " — " + p.Slot : "")));
    public string SpawnSetButtonText => HasSet ? $"Spawn Entire Set ({SelectedSetPieces.Count} pieces)" : "Spawn Entire Set";
    public ItemRecord? SelectedItem { get => _selectedItem; set { if(Set(ref _selectedItem, value)) { RefreshAffixes(); OnPropertyChanged(nameof(SelectedSetPieces)); OnPropertyChanged(nameof(HasSet)); OnPropertyChanged(nameof(SetText)); OnPropertyChanged(nameof(SpawnSetButtonText)); OnPropertyChanged(nameof(DropText)); OnPropertyChanged(nameof(HasDropText)); } } }
    private void RefreshAffixes()
    {
        SelectedPrefix=SelectedSuffix=AffixChoice.None;
        PrefixChoices.Clear();SuffixChoices.Clear();
        foreach(var choice in AffixIndex.Choices(SelectedItem,true)) PrefixChoices.Add(choice);
        foreach(var choice in AffixIndex.Choices(SelectedItem,false)) SuffixChoices.Add(choice);
        OnPropertyChanged(nameof(SelectedPrefix));OnPropertyChanged(nameof(SelectedSuffix));
        OnPropertyChanged(nameof(HasPrefixChoices));OnPropertyChanged(nameof(HasSuffixChoices));OnPropertyChanged(nameof(AffixHint));
    }
    public string StatusTitle { get => _statusTitle; set => Set(ref _statusTitle, value); }
    public string StatusDetail { get => _statusDetail; set => Set(ref _statusDetail, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public bool IsConnected { get => _isConnected; set { if (Set(ref _isConnected, value)) OnPropertyChanged(nameof(ConnectionText)); } }
    public string ConnectionText => IsConnected ? "Active" : "Disabled";
    public string GameDirectory { get => _gameDirectory; set => Set(ref _gameDirectory, value); }
    public CompatibilityReport? Compatibility { get => _compatibility; set => Set(ref _compatibility, value); }
    public string ItemCountText => $"{FilteredItems.Count:N0} of {Items.Count:N0} items";
    public string BlueprintSearch { get => _blueprintSearch; set { if (Set(ref _blueprintSearch, value)) { RefreshFilteredBlueprints(); OnPropertyChanged(nameof(BlueprintCountText)); } } }
    public string TokenSearch { get => _tokenSearch; set { if (Set(ref _tokenSearch, value)) { RefreshFilteredQuestTokens(); OnPropertyChanged(nameof(TokenCountText)); } } }
    public ItemRecord? SelectedBlueprint { get => _selectedBlueprint; set => Set(ref _selectedBlueprint, value); }
    public QuestTokenRecord? SelectedToken { get => _selectedToken; set { if (Set(ref _selectedToken, value)) TokenState = "Not Checked"; } }
    public string TokenState { get => _tokenState; set => Set(ref _tokenState, value); }
    public CharacterResources? Resources { get => _resources; set { if (Set(ref _resources, value)) { OnPropertyChanged(nameof(MoneyText)); OnPropertyChanged(nameof(SkillPointsText)); OnPropertyChanged(nameof(AttributePointsText)); OnPropertyChanged(nameof(DevotionPointsText)); } } }
    public string MoneyText => Resources?.Money.ToString("N0") ?? "—";
    public string SkillPointsText => Resources?.SkillPoints.ToString("N0") ?? "—";
    public string AttributePointsText => Resources?.AttributePoints.ToString("N0") ?? "—";
    public string DevotionPointsText => Resources?.DevotionPoints.ToString("N0") ?? "—";
    public PositionBookmark? SelectedBookmark { get => _selectedBookmark; set => Set(ref _selectedBookmark, value); }
    public bool NavigationAvailable { get => _navigationAvailable; set => Set(ref _navigationAvailable, value); }
    public bool NavigationActive { get => _navigationActive; set => Set(ref _navigationActive, value); }
    public string NavigationStatusText { get => _navigationStatusText; set => Set(ref _navigationStatusText, value); }
    public string BlueprintCountText => $"{FilteredBlueprints.Count:N0} formulas";
    public string TokenCountText => $"{FilteredQuestTokens.Count:N0} tokens";

    public void SetCatalog(CatalogDocument document)
    {
        AffixIndex=new(document.AffixRecords);
        var (resolved, setIndex) = SetIndex.Build(BlueprintResolver.Apply(document.Items), document.SetRecords);
        _setIndex = setIndex;
        _dropIndex = new DropIndex(document.LootNodes);
        Items.Clear();
        foreach (var item in resolved) Items.Add(item);
        Blueprints.Clear();
        foreach (var item in resolved)
        {
            if (item.Category == "Blueprints") Blueprints.Add(item);
        }
        Categories.Clear(); Categories.Add("All Categories");
        foreach (var value in document.Items.Select(x => x.Category).Distinct().Order()) Categories.Add(value);
        Sources.Clear(); Sources.Add("All Content");
        foreach (var value in document.Items.Select(x => x.Source).Distinct().Order()) Sources.Add(value);
        Slots.Clear(); Slots.Add("All Types");
        foreach (var value in document.Items.Select(x => x.Slot).Where(x => x.Length > 0).Distinct().Order()) Slots.Add(value);
        DamageOptions.Clear(); DamageOptions.Add("Any Damage");
        foreach (var value in document.Items.SelectMany(x => x.DamageTags.Split(';', StringSplitOptions.RemoveEmptyEntries)).Distinct().Order()) DamageOptions.Add(value);
        ResistOptions.Clear(); ResistOptions.Add("Any Resistance");
        foreach (var value in document.Items.SelectMany(x => x.ResistTags.Split(';', StringSplitOptions.RemoveEmptyEntries)).Distinct().Order()) ResistOptions.Add(value);
        _selectedSlot = "All Types"; _selectedDamage = "Any Damage"; _selectedResist = "Any Resistance";
        OnPropertyChanged(nameof(SelectedSlot)); OnPropertyChanged(nameof(SelectedDamage)); OnPropertyChanged(nameof(SelectedResist));
        _selectedCategory = "All Categories";
        _selectedSource = "All Content";
        OnPropertyChanged(nameof(SelectedCategory));
        OnPropertyChanged(nameof(SelectedSource));
        RefreshFilteredItems();
        OnPropertyChanged(nameof(ItemCountText));
        SelectedItem ??= FilteredItems.FirstOrDefault();
        RefreshAffixes();
        SelectedBlueprint ??= FilteredBlueprints.FirstOrDefault();
        OnPropertyChanged(nameof(BlueprintCountText));
    }

    public void SetQuestTokens(IEnumerable<QuestTokenRecord> tokens)
    {
        QuestTokens.Clear();
        foreach (var token in tokens) QuestTokens.Add(token);
        RefreshFilteredQuestTokens();
        SelectedToken = FilteredQuestTokens.FirstOrDefault();
        OnPropertyChanged(nameof(TokenCountText));
    }

    public void SetCompatibility(CompatibilityReport report)
    {
        Compatibility = report;
        Symbols.Clear();
        foreach (var symbol in report.Symbols) Symbols.Add(symbol);
    }

    public void NotifyConnectionChanged() { OnPropertyChanged(nameof(IsConnected)); OnPropertyChanged(nameof(ConnectionText)); }

    private void RefreshFilteredItems()
    {
        FilteredItems.Clear();
        foreach (var item in Items.Where(x => FilterItem(x)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            FilteredItems.Add(item);
    }

    private void RefreshFilteredBlueprints()
    {
        FilteredBlueprints.Clear();
        foreach (var item in Blueprints.Where(x => Matches(x, BlueprintSearch)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            FilteredBlueprints.Add(item);
    }

    private void RefreshFilteredQuestTokens()
    {
        FilteredQuestTokens.Clear();
        foreach (var token in QuestTokens.Where(x => string.IsNullOrWhiteSpace(TokenSearch) || x.Name.Contains(TokenSearch, StringComparison.OrdinalIgnoreCase) || x.Source.Contains(TokenSearch, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            FilteredQuestTokens.Add(token);
    }

    private bool FilterItem(ItemRecord item)
    {
        if (SelectedCategory != "All Categories" && item.Category != SelectedCategory) return false;
        if (SelectedSource != "All Content" && item.Source != SelectedSource) return false;
        if (SelectedSlot != "All Types" && item.Slot != SelectedSlot) return false;
        if (SelectedDamage != "Any Damage" && !item.DamageTags.Split(';').Contains(SelectedDamage)) return false;
        if (SelectedResist != "Any Resistance" && !item.ResistTags.Split(';').Contains(SelectedResist)) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        return item.Name.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase) ||
               item.RecordPath.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.Classification.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.Properties.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.SetName.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase);
    }

    private static bool Matches(ItemRecord item, string search) => string.IsNullOrWhiteSpace(search) ||
        item.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || item.RecordPath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Classification.Contains(search, StringComparison.OrdinalIgnoreCase) || item.Source.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.BlueprintCreates.Contains(search, StringComparison.CurrentCultureIgnoreCase) || item.BlueprintIngredients.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; OnPropertyChanged(property); return true;
    }
    private void OnPropertyChanged([CallerMemberName] string? property = null) => Dispatcher.UIThread.Post(() => PropertyChanged?.Invoke(this, new(property)), DispatcherPriority.Background);
    public event PropertyChangedEventHandler? PropertyChanged;
}