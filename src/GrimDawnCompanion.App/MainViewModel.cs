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
    public string SelectedSlot { get => _selectedSlot; set { if (_rebuilding && string.IsNullOrWhiteSpace(value)) return; if (Set(ref _selectedSlot, string.IsNullOrWhiteSpace(value) ? "All Types" : value)) FilterChanged(); } }
    public string SelectedDamage { get => _selectedDamage; set { if (_rebuilding && string.IsNullOrWhiteSpace(value)) return; if (Set(ref _selectedDamage, string.IsNullOrWhiteSpace(value) ? "Any Damage" : value)) FilterChanged(); } }
    public string SelectedResist { get => _selectedResist; set { if (_rebuilding && string.IsNullOrWhiteSpace(value)) return; if (Set(ref _selectedResist, string.IsNullOrWhiteSpace(value) ? "Any Resistance" : value)) FilterChanged(); } }
    private string _levelFrom = "", _levelTo = "";
    public string LevelFrom { get => _levelFrom; set { if (Set(ref _levelFrom, value ?? "")) FilterChanged(); } }
    public string LevelTo { get => _levelTo; set { if (Set(ref _levelTo, value ?? "")) FilterChanged(); } }
    private bool _rebuilding;
    private void FilterChanged() { RebuildFilterOptions(); RefreshFilteredItems(); OnPropertyChanged(nameof(ItemCountText)); }

    /// <summary>Each dropdown only offers values that still give results with the other filters (category, type, damage, resistance, source, level).</summary>
    private void RebuildFilterOptions()
    {
        if (_rebuilding) return;
        _rebuilding = true;
        try
        {
            Fill(Categories, "All Categories", Items.Where(x => FilterItem(x, "category", false)).Select(x => x.Category), ref _selectedCategory, nameof(SelectedCategory));
            Fill(Slots, "All Types", Items.Where(x => FilterItem(x, "slot", false)).Select(x => x.Slot), ref _selectedSlot, nameof(SelectedSlot));
            Fill(DamageOptions, "Any Damage", Items.Where(x => FilterItem(x, "damage", false)).SelectMany(x => x.DamageTags.Split(';', StringSplitOptions.RemoveEmptyEntries)), ref _selectedDamage, nameof(SelectedDamage));
            Fill(ResistOptions, "Any Resistance", Items.Where(x => FilterItem(x, "resist", false)).SelectMany(x => x.ResistTags.Split(';', StringSplitOptions.RemoveEmptyEntries)), ref _selectedResist, nameof(SelectedResist));
            Fill(Sources, "All Content", Items.Where(x => FilterItem(x, "source", false)).Select(x => x.Source), ref _selectedSource, nameof(SelectedSource));
        }
        finally { _rebuilding = false; }
    }

    private void Fill(ObservableCollection<string> list, string all, IEnumerable<string> values, ref string selected, string property)
    {
        var options = new[] { all }.Concat(values.Where(v => v.Length > 0).Distinct().Order()).ToList();
        if (list.SequenceEqual(options)) return;
        if (!options.Contains(selected)) selected = all;
        list.Clear();
        foreach (var option in options) list.Add(option);
        OnPropertyChanged(property);
    }

    // blueprint filters
    public ObservableCollection<string> BlueprintTypes { get; } = ["All Types"];
    public ObservableCollection<string> BlueprintKinds { get; } = ["All Groups"];
    public ObservableCollection<string> BlueprintSources { get; } = ["All Content"];
    private string _bpType = "All Types", _bpKind = "All Groups", _bpSource = "All Content";
    public string SelectedBlueprintType { get => _bpType; set { if (Set(ref _bpType, string.IsNullOrWhiteSpace(value) ? "All Types" : value)) { RefreshFilteredBlueprints(); OnPropertyChanged(nameof(BlueprintCountText)); } } }
    public string SelectedBlueprintKind { get => _bpKind; set { if (Set(ref _bpKind, string.IsNullOrWhiteSpace(value) ? "All Groups" : value)) { RefreshFilteredBlueprints(); OnPropertyChanged(nameof(BlueprintCountText)); } } }
    public string SelectedBlueprintSource { get => _bpSource; set { if (Set(ref _bpSource, string.IsNullOrWhiteSpace(value) ? "All Content" : value)) { RefreshFilteredBlueprints(); OnPropertyChanged(nameof(BlueprintCountText)); } } }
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
    public string SelectedCategory { get => _selectedCategory; set { if (_rebuilding && string.IsNullOrWhiteSpace(value)) return; if (Set(ref _selectedCategory, string.IsNullOrWhiteSpace(value) ? "All Categories" : value)) FilterChanged(); } }
    public string SelectedSource { get => _selectedSource; set { if (_rebuilding && string.IsNullOrWhiteSpace(value)) return; if (Set(ref _selectedSource, string.IsNullOrWhiteSpace(value) ? "All Content" : value)) FilterChanged(); } }
    public ItemAffixIndex AffixIndex { get; private set; } = new([]);
    public ObservableCollection<AffixChoice> PrefixChoices { get; } = [AffixChoice.None];
    public ObservableCollection<AffixChoice> SuffixChoices { get; } = [AffixChoice.None];
    private AffixChoice _selectedPrefix=AffixChoice.None,_selectedSuffix=AffixChoice.None;
    public AffixChoice SelectedPrefix { get=>_selectedPrefix; set=>Set(ref _selectedPrefix,value ?? AffixChoice.None); }
    public AffixChoice SelectedSuffix { get=>_selectedSuffix; set=>Set(ref _selectedSuffix,value ?? AffixChoice.None); }
    private List<AffixChoice> _allPrefix=[AffixChoice.None], _allSuffix=[AffixChoice.None];   // PrefixChoices/SuffixChoices show these, narrowed by the search boxes
    private string _prefixSearch="", _suffixSearch="";
    public string PrefixSearch { get=>_prefixSearch; set { if(Set(ref _prefixSearch,value ?? "")) ApplyAffixSearch(true); } }
    public string SuffixSearch { get=>_suffixSearch; set { if(Set(ref _suffixSearch,value ?? "")) ApplyAffixSearch(false); } }
    private static bool AffixMatches(AffixChoice choice,string term) => term.Length==0 || choice.RecordPath.Length==0 ||
        choice.Name.Contains(term,StringComparison.CurrentCultureIgnoreCase) || choice.Description.Contains(term,StringComparison.CurrentCultureIgnoreCase) ||
        choice.Classification.Contains(term,StringComparison.CurrentCultureIgnoreCase) || choice.Level.ToString().Equals(term,StringComparison.Ordinal);
    /// <summary>Narrows the prefix or suffix drop-down to the search words (every word must match name, effect text, rarity or level). The chosen entry always stays in the list.</summary>
    private void ApplyAffixSearch(bool prefix)
    {
        var all=prefix ? _allPrefix : _allSuffix; var target=prefix ? PrefixChoices : SuffixChoices; var chosen=prefix ? _selectedPrefix : _selectedSuffix;
        var words=(prefix ? _prefixSearch : _suffixSearch).Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        var shown=all.Where(a=>a.RecordPath.Length==0 || a==chosen || words.All(w=>AffixMatches(a,w))).ToList();
        if(target.SequenceEqual(shown)) return;
        target.Clear(); foreach(var a in shown) target.Add(a);
        OnPropertyChanged(prefix ? nameof(SelectedPrefix) : nameof(SelectedSuffix));
    }
    // --- item list filter: only items that can take a prefix / a suffix / both
    private bool _needPrefix, _needSuffix;
    public bool NeedPrefix { get=>_needPrefix; set { if(Set(ref _needPrefix,value)) FilterChanged(); } }
    public bool NeedSuffix { get=>_needSuffix; set { if(Set(ref _needSuffix,value)) FilterChanged(); } }
    public bool HasPrefixChoices => _allPrefix.Count>1;
    public bool HasSuffixChoices => _allSuffix.Count>1;
    public string AffixHint => HasPrefixChoices || HasSuffixChoices ? "Choose compatible prefixes and suffixes from the installed game data. Higher-tier affixes may increase item requirements. Select None to leave that affix unchanged from the base item." : "No compatible prefix or suffix options were found for this item.";
    // --- "Drop Catalog" page
    public ObservableCollection<ItemRecord> DropItems { get; } = [];
    private string _dropSearch = "";
    public string DropSearch { get => _dropSearch; set { if (Set(ref _dropSearch, value ?? "")) RefreshDropItems(); } }
    private ItemRecord? _selectedDropItem;
    public ItemRecord? SelectedDropItem { get => _selectedDropItem; set { if (Set(ref _selectedDropItem, value)) RefreshDropDetail(); } }
    private bool _showDropTechnical;
    public bool ShowDropTechnical { get => _showDropTechnical; set { if (Set(ref _showDropTechnical, value)) { OnPropertyChanged(nameof(DropChestsText)); OnPropertyChanged(nameof(DropPoolsText)); } } }
    private DropIndex.DropInfo _dropDetail = DropIndex.DropInfo.None;
    public ObservableCollection<DropIndex.DropMonster> DropBosses { get; } = [];
    public ObservableCollection<DropIndex.DropMonster> DropHeroes { get; } = [];
    public ObservableCollection<DropIndex.DropMonster> DropChampions { get; } = [];
    public ObservableCollection<DropIndex.DropMonster> DropRegular { get; } = [];
    public string DropBossesHeader => $"Bosses and quest monsters ({DropBosses.Count})";
    public string DropHeroesHeader => $"Heroes ({DropHeroes.Count})";
    public string DropChampionsHeader => $"Champions ({DropChampions.Count})";
    public string DropRegularHeader => $"Regular monsters ({DropRegular.Count})";
    public string DropChestsText => !_showDropTechnical ? "" : _dropDetail.Chests.Count == 0 ? "Chests: none in the game data." : "Chests that can hold it (names from the game files, the game itself shows no chest names): " + string.Join("; ", _dropDetail.Chests);
    public string DropPoolsText => !_showDropTechnical ? "" : _dropDetail.Pools.Count == 0 ? "Loot pools: none." : "Loot pools it is part of (technical table names with the monster level they apply to):\n" + string.Join("\n", _dropDetail.Pools);
    public string DropSummary => _selectedDropItem is null ? "Choose an item on the left." : _dropDetail.MonsterCount == 0
        ? "No monster in the game data drops this item directly. It may be a quest reward, sold by a vendor, crafted, found only in chests, or from a loot pool without a known monster."
        : $"{_dropDetail.MonsterCount} monster types can drop it.";
    public int DropCountShown => DropItems.Count;
    public string DropItemCountText => $"{DropItems.Count:N0} items" + (DropItems.Count >= 400 ? " (first 400, narrow the search)" : "");

    // ---- Monsters: the reverse of "Drop Catalog" (monster -> items its loot tables can produce) ----
    private Dictionary<string, string>? _monsterClasses;
    /// <summary>The classification of a monster record (Boss, Hero, Champion, Common ...) from the monster list of the catalog, or null.</summary>
    public string? MonsterClassOf(string recordPath)
    {
        _monsterClasses ??= _monsterDb.All.GroupBy(m => m.RecordPath, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Classification, StringComparer.Ordinal);
        return _monsterClasses.GetValueOrDefault(recordPath);
    }
    private Dictionary<string, string>? _monsterNames;
    /// <summary>The display name of a monster record from the monster list of the catalog, or null when the catalog does not know it.</summary>
    public string? MonsterNameOf(string recordPath)
    {
        _monsterNames ??= _monsterDb.All.GroupBy(m => m.RecordPath, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        return _monsterNames.GetValueOrDefault(recordPath);
    }
    private MonsterDatabase _monsterDb = MonsterDatabase.Empty;
    private string _monsterSearch = "";
    private string _monsterGroup = "All";
    private MonsterEntry? _selectedMonster;
    private string _monsterDropSearch = "";
    private IReadOnlyList<ItemRecord> _monsterDropsAll = [];
    public ObservableCollection<MonsterEntry> MonsterList { get; } = [];
    public ObservableCollection<ItemRecord> MonsterDrops { get; } = [];
    public string[] MonsterGroups => MonsterDatabase.Groups;
    public string MonsterSearch { get => _monsterSearch; set { if (Set(ref _monsterSearch, value ?? "")) RefreshMonsters(); } }
    public string MonsterGroup { get => _monsterGroup; set { if (Set(ref _monsterGroup, value ?? "All")) RefreshMonsters(); } }
    public string MonsterDropSearch { get => _monsterDropSearch; set { if (Set(ref _monsterDropSearch, value ?? "")) RefreshMonsterDropList(); } }
    public MonsterEntry? SelectedMonster { get => _selectedMonster; set { if (Set(ref _selectedMonster, value)) RefreshMonsterDetail(); } }
    public string MonsterCountText => $"{MonsterList.Count:N0} monsters" + (MonsterList.Count >= 400 ? " (first 400, narrow the search)" : "");
    public string MonsterTitle => _selectedMonster is null ? "Choose a monster" : _selectedMonster.Name;
    public string MonsterSubtitle => _selectedMonster is null
        ? (_monsterDb.IsEmpty ? "The monster list appears after the item catalog is loaded." : "Pick a monster on the left to see what it can drop.")
        : _selectedMonster.KindLabel + "  ·  " + MonsterDatabase.Summarize(_monsterDropsAll);
    public string MonsterDropCountText => _selectedMonster is null ? "" : $"{MonsterDrops.Count:N0} of {_monsterDropsAll.Count:N0} items shown";

    public void RefreshMonsters()
    {
        MonsterList.Clear();
        foreach (var monster in _monsterDb.Search(_monsterSearch, _monsterGroup)) MonsterList.Add(monster);
        OnPropertyChanged(nameof(MonsterCountText));
    }

    private void RefreshMonsterDetail()
    {
        _monsterDropsAll = _selectedMonster is null ? [] : _monsterDb.Drops(_selectedMonster);
        _monsterDropSearch = ""; OnPropertyChanged(nameof(MonsterDropSearch));
        RefreshMonsterDropList();
        OnPropertyChanged(nameof(MonsterTitle)); OnPropertyChanged(nameof(MonsterSubtitle));
    }

    private void RefreshMonsterDropList()
    {
        MonsterDrops.Clear();
        var term = _monsterDropSearch.Trim();
        foreach (var item in _monsterDropsAll.Where(i => term.Length == 0 || i.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || i.Slot.Contains(term, StringComparison.CurrentCultureIgnoreCase) || i.Classification.Contains(term, StringComparison.CurrentCultureIgnoreCase)).Take(600))
            MonsterDrops.Add(item);
        OnPropertyChanged(nameof(MonsterDropCountText));
    }

    // ---- Pets: pet-summoning skills of the player (class masteries, devotion, item skills) ----
    private IReadOnlyList<PetSkillRecord> _pets = [];
    private int _catalogSchema = CatalogService.CurrentSchema;
    private IReadOnlyDictionary<string, string> _placeNames = new Dictionary<string, string>();
    /// <summary>Display name of a record (rift-gate map zone, devotion shrine) from the catalog; null when the catalog has none (built before schema 20) or the record has no name.</summary>
    public string? PlaceName(string recordPath) => string.IsNullOrEmpty(recordPath) ? null : _placeNames.TryGetValue(AffixLabels.Normalize(recordPath), out var name) ? name : null;
    public bool HasPlaceNames => _placeNames.Count > 0;
    private string _petSearch = "";
    private string _petGroup = "All";
    private PetSkillRecord? _selectedPet;
    public static readonly string[] PetGroupNames = ["All", "Mastery", "Devotion", "Item"];
    public ObservableCollection<PetSkillRecord> PetList { get; } = [];
    public string[] PetGroups => PetGroupNames;
    public string PetSearch { get => _petSearch; set { if (Set(ref _petSearch, value ?? "")) RefreshPets(); } }
    public string PetGroup { get => _petGroup; set { if (Set(ref _petGroup, value ?? "All")) RefreshPets(); } }
    public PetSkillRecord? SelectedPet { get => _selectedPet; set { if (Set(ref _selectedPet, value)) { OnPropertyChanged(nameof(PetTitle)); OnPropertyChanged(nameof(PetSubtitle)); OnPropertyChanged(nameof(PetDetailText)); } } }
    public string PetCountText => $"{PetList.Count:N0} pet skills";
    public string PetTitle => _selectedPet is null ? "Choose a pet skill" : _selectedPet.Name;
    public string PetSubtitle => _selectedPet is not null ? _selectedPet.Source + (_selectedPet.PetNames.Count > 0 ? "  ·  " + string.Join(", ", _selectedPet.PetNames.Take(4)) + (_selectedPet.PetNames.Count > 4 ? ", ..." : "") : "")
        : _catalogSchema < 18 ? "This catalog was built before the pet list existed: press Force Refresh Data in Settings > General once (or restart: the app rebuilds an older catalog by itself)."
        : _pets.Count == 0 ? "The pet list appears after the item catalog is loaded." : "Pick a skill on the left to see its pets.";
    public string PetDetailText
    {
        get
        {
            if (_selectedPet is not { } pet) return "";
            var lines = new List<string>();
            if (pet.PetLimit.Count > 0) lines.Add("Pets out at once: " + PetCatalogReader.DescribeLimits(pet.PetLimit) + "  (by skill level)");
            var life = PetCatalogReader.DescribeLifetime(pet.TimeToLive);
            lines.Add(life.Length > 0 ? "Lifetime: " + life : "Lifetime: the pet stays until it dies");
            if (pet.Cooldown > 0) lines.Add("Cooldown: " + pet.Cooldown.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
            if (pet.MaxLevel > 0) lines.Add("Skill level: up to " + pet.MaxLevel);
            if (pet.Resistances.Length > 0) lines.Add("Resistances: " + pet.Resistances + "  (strongest pet)");
            if (pet.PetSkills.Count > 0) lines.Add("Pet skills: " + string.Join(", ", pet.PetSkills));
            lines.Add("");
            lines.Add("Life, damage and speed of a pet follow the player's skill level and the 'Bonus to all pets' of the equipment; they are not fixed values, so they are not listed here.");
            lines.Add("Record: " + pet.RecordPath);
            return string.Join("\n", lines);
        }
    }

    public void RefreshPets()
    {
        PetList.Clear();
        var term = _petSearch.Trim();
        foreach (var pet in _pets.Where(p => (_petGroup == "All" || p.Group == _petGroup)
                     && (term.Length == 0 || p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || p.Source.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                         || p.PetNames.Any(n => n.Contains(term, StringComparison.CurrentCultureIgnoreCase)))))
            PetList.Add(pet);
        OnPropertyChanged(nameof(PetCountText));
    }

    // ---- Builds: a Grim Tools build link, loaded and listed ----
    private string _buildLink = "";
    private string _buildText = "Paste the link of a Grim Tools build above and press Load Build.";
    private bool _isBuildBusy;
    private bool _hasBuild;
    public string BuildLink { get => _buildLink; set => Set(ref _buildLink, value ?? ""); }
    public string BuildText { get => _buildText; private set => Set(ref _buildText, value); }
    public bool IsBuildBusy { get => _isBuildBusy; set { if (Set(ref _isBuildBusy, value)) { OnPropertyChanged(nameof(CanLoadBuild)); OnPropertyChanged(nameof(CanMakeBuildProfile)); OnPropertyChanged(nameof(CanCompareBuild)); } } }
    public bool CanLoadBuild => !_isBuildBusy;
    public bool CanMakeBuildProfile => _hasBuild && !_isBuildBusy;
    /// <summary>Shows the loaded build (or a message when there is none).</summary>
    public void SetBuild(GtResolved? build, string text)
    {
        _hasBuild = build is not null && build.FoundCount > 0;
        _hasLoadedBuild = build is not null;
        BuildText = text;
        BuildCompareText = build is null ? "" : "Pick a character and press Compare with Character.";
        OnPropertyChanged(nameof(CanMakeBuildProfile)); OnPropertyChanged(nameof(CanCompareBuild));
    }

    // comparison of the loaded build with a saved character
    private bool _hasLoadedBuild;
    private string _buildCompareText = "";
    private string? _selectedBuildCharacter;
    public ObservableCollection<string> BuildCharacters { get; } = [];
    public string? SelectedBuildCharacter { get => _selectedBuildCharacter; set { if (Set(ref _selectedBuildCharacter, value)) OnPropertyChanged(nameof(CanCompareBuild)); } }
    public string BuildCompareText { get => _buildCompareText; set => Set(ref _buildCompareText, value); }
    public bool CanCompareBuild => _hasLoadedBuild && !_isBuildBusy && !string.IsNullOrEmpty(_selectedBuildCharacter);

    public void RefreshDropItems()
    {
        DropItems.Clear();
        var term = _dropSearch.Trim();
        var query = Items.Where(x => x.Slot.Length > 0 && x.Category != "Blueprints" && (term.Length == 0 || x.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || x.SetName.Contains(term, StringComparison.CurrentCultureIgnoreCase) || x.Slot.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .Where(x => _dropIndex.IsKnown(x.RecordPath)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Take(400);
        foreach (var item in query) DropItems.Add(item);
        OnPropertyChanged(nameof(DropItemCountText));
    }

    private void RefreshDropDetail()
    {
        _dropDetail = _selectedDropItem is null ? DropIndex.DropInfo.None : _dropIndex.Analyse(_selectedDropItem.RecordPath);
        void Put(ObservableCollection<DropIndex.DropMonster> list, IReadOnlyList<DropIndex.DropMonster> values) { list.Clear(); foreach (var v in values) list.Add(v); }
        Put(DropBosses, _dropDetail.Bosses); Put(DropHeroes, _dropDetail.Heroes); Put(DropChampions, _dropDetail.Champions); Put(DropRegular, _dropDetail.Regular);
        foreach (var n in new[] { nameof(DropBossesHeader), nameof(DropHeroesHeader), nameof(DropChampionsHeader), nameof(DropRegularHeader), nameof(DropChestsText), nameof(DropPoolsText), nameof(DropSummary) }) OnPropertyChanged(n);
    }

    public void ShowDropsFor(ItemRecord item)
    {
        _dropSearch = item.Name; OnPropertyChanged(nameof(DropSearch));
        RefreshDropItems();
        SelectedDropItem = DropItems.FirstOrDefault(x => x.RecordPath == item.RecordPath) ?? DropItems.FirstOrDefault();
    }

    private SetIndex _setIndex = SetIndex.Empty;
    private DropIndex _dropIndex = DropIndex.Empty;
    // "Dropped by" under the item details: the monster names only (no chests or loot pools, those are ids nobody can place), the first few as buttons that open the Drop Catalog tab on that monster
    public ObservableCollection<DropIndex.DropMonster> DroppedBy { get; } = [];
    private int _droppedByMore; private string _droppedByNote = "";
    private readonly Dictionary<string, DropIndex.DropInfo> _droppedByCache = new();
    public const int DroppedByShown = 8;
    public bool HasDroppedBy => DroppedBy.Count > 0;
    public bool HasDroppedByPanel => DroppedBy.Count > 0 || _droppedByNote.Length > 0;
    public string DroppedByMoreText => _droppedByMore > 0 ? $"… and {_droppedByMore} more" : "";
    public string DroppedByNote => _droppedByNote;
    private void RefreshDroppedBy()
    {
        DroppedBy.Clear(); _droppedByMore = 0; _droppedByNote = "";
        if (_selectedItem is { } item && _dropIndex.IsKnown(item.RecordPath))
        {
            if (!_droppedByCache.TryGetValue(item.RecordPath, out var info))
            {
                if (_droppedByCache.Count >= 64) _droppedByCache.Clear();
                _droppedByCache[item.RecordPath] = info = _dropIndex.Analyse(item.RecordPath);
            }
            var names = info.Bosses.Concat(info.Heroes).Concat(info.Champions).Concat(info.Regular).DistinctBy(m => m.Name).ToList();   // bosses first, then heroes, champions, regular
            foreach (var monster in names.Take(DroppedByShown)) DroppedBy.Add(monster);
            _droppedByMore = Math.Max(0, names.Count - DroppedByShown);
            if (names.Count == 0 && info.Chests.Count + info.Pools.Count > 0) _droppedByNote = "No monster drops it directly (chests and loot pools only).";
        }
        foreach (var n in new[] { nameof(HasDroppedBy), nameof(HasDroppedByPanel), nameof(DroppedByMoreText), nameof(DroppedByNote) }) OnPropertyChanged(n);
    }
    public IReadOnlyList<ItemRecord> SelectedSetPieces => _setIndex.PiecesOf(_selectedItem);
    public bool HasSet => SelectedSetPieces.Count > 1;
    public string SetText => !HasSet ? "" : $"{_selectedItem!.SetName} ({SelectedSetPieces.Count} pieces)\n" + string.Join("\n", SelectedSetPieces.Select(p => "• " + p.Name + (p.Slot.Length > 0 ? " — " + p.Slot : "")));
    public string SpawnSetButtonText => HasSet ? $"Spawn Entire Set ({SelectedSetPieces.Count} pieces)" : "Spawn Entire Set";
    public ItemRecord? SelectedItem { get => _selectedItem; set { if(Set(ref _selectedItem, value)) { RefreshAffixes(); OnPropertyChanged(nameof(SelectedSetPieces)); OnPropertyChanged(nameof(HasSet)); OnPropertyChanged(nameof(SetText)); OnPropertyChanged(nameof(SpawnSetButtonText)); RefreshDroppedBy(); } } }
    private void RefreshAffixes()
    {
        SelectedPrefix=SelectedSuffix=AffixChoice.None;
        _allPrefix=AffixIndex.Choices(SelectedItem,true).ToList(); _allSuffix=AffixIndex.Choices(SelectedItem,false).ToList();
        _prefixSearch=_suffixSearch=""; OnPropertyChanged(nameof(PrefixSearch)); OnPropertyChanged(nameof(SuffixSearch));
        PrefixChoices.Clear();SuffixChoices.Clear();
        foreach(var choice in _allPrefix) PrefixChoices.Add(choice);
        foreach(var choice in _allSuffix) SuffixChoices.Add(choice);
        OnPropertyChanged(nameof(SelectedPrefix));OnPropertyChanged(nameof(SelectedSuffix));
        OnPropertyChanged(nameof(HasPrefixChoices));OnPropertyChanged(nameof(HasSuffixChoices));OnPropertyChanged(nameof(AffixHint));
    }
    public string StatusTitle { get => _statusTitle; set => Set(ref _statusTitle, value); }
    public string StatusDetail { get => _statusDetail; set => Set(ref _statusDetail, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public bool IsConnected { get => _isConnected; set { if (Set(ref _isConnected, value)) OnPropertyChanged(nameof(ConnectionText)); } }
    public string ConnectionText => IsConnected ? "Connected" : "Not connected";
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
        _dropIndex = new DropIndex(document.LootNodes); _droppedByCache.Clear();
        _monsterDb = new MonsterDatabase(document.LootNodes, resolved);
        _monsterNames = null; _monsterClasses = null;
        _pets = document.Pets; _catalogSchema = document.SchemaVersion; _selectedPet = null; _placeNames = document.PlaceNames;
        RefreshPets(); OnPropertyChanged(nameof(SelectedPet)); OnPropertyChanged(nameof(PetTitle)); OnPropertyChanged(nameof(PetSubtitle)); OnPropertyChanged(nameof(PetDetailText));
        _selectedMonster = null; _monsterDropsAll = [];
        RefreshMonsters(); RefreshMonsterDetail();
        _selectedDropItem = null;
        Items.Clear();
        foreach (var item in resolved) Items.Add(item);
        Blueprints.Clear();
        foreach (var item in resolved)
        {
            if (item.Category == "Blueprints") Blueprints.Add(item);
        }
        _selectedCategory = "All Categories"; _selectedSource = "All Content"; _selectedSlot = "All Types"; _selectedDamage = "Any Damage"; _selectedResist = "Any Resistance";
        Categories.Clear(); Slots.Clear(); DamageOptions.Clear(); ResistOptions.Clear(); Sources.Clear();   // refilled by RebuildFilterOptions
        RebuildFilterOptions();
        FillBlueprintOptions();
        OnPropertyChanged(nameof(SelectedCategory)); OnPropertyChanged(nameof(SelectedSource)); OnPropertyChanged(nameof(SelectedSlot)); OnPropertyChanged(nameof(SelectedDamage)); OnPropertyChanged(nameof(SelectedResist));
        RefreshFilteredItems();
        OnPropertyChanged(nameof(ItemCountText));
        SelectedItem ??= FilteredItems.FirstOrDefault();
        RefreshAffixes();
        RefreshFilteredBlueprints();   // show all formulas right away, not only after typing in the search box
        SelectedBlueprint ??= FilteredBlueprints.FirstOrDefault();
        OnPropertyChanged(nameof(BlueprintCountText));
        RefreshDropItems();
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
        foreach (var item in Blueprints.Where(x => Matches(x, BlueprintSearch) && (_bpType == "All Types" || x.BlueprintType == _bpType) && (_bpKind == "All Groups" || x.BlueprintKind == _bpKind) && (_bpSource == "All Content" || x.Source == _bpSource)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            FilteredBlueprints.Add(item);
    }

    private void RefreshFilteredQuestTokens()
    {
        FilteredQuestTokens.Clear();
        foreach (var token in QuestTokens.Where(x => string.IsNullOrWhiteSpace(TokenSearch) || x.Name.Contains(TokenSearch, StringComparison.OrdinalIgnoreCase) || x.Source.Contains(TokenSearch, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            FilteredQuestTokens.Add(token);
    }

    private bool FilterItem(ItemRecord item) => FilterItem(item, "", true);

    private bool FilterItem(ItemRecord item, string skip, bool useSearch)
    {
        if (skip != "category" && SelectedCategory != "All Categories" && item.Category != SelectedCategory) return false;
        if (skip != "source" && SelectedSource != "All Content" && item.Source != SelectedSource) return false;
        if (skip != "slot" && SelectedSlot != "All Types" && item.Slot != SelectedSlot) return false;
        if (skip != "damage" && SelectedDamage != "Any Damage" && !item.DamageTags.Split(';').Contains(SelectedDamage)) return false;
        if (skip != "resist" && SelectedResist != "Any Resistance" && !item.ResistTags.Split(';').Contains(SelectedResist)) return false;
        if (_needPrefix && !AffixIndex.CanTake(item, true)) return false;
        if (_needSuffix && !AffixIndex.CanTake(item, false)) return false;
        if (int.TryParse(_levelFrom, out var from) && from > 0 && item.LevelRequirement < from) return false;
        if (int.TryParse(_levelTo, out var to) && to > 0 && item.LevelRequirement > to) return false;
        if (!useSearch || string.IsNullOrWhiteSpace(SearchText)) return true;
        return item.Name.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase) ||
               item.RecordPath.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.Classification.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.Properties.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               item.SetName.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase);
    }

    private void FillBlueprintOptions()
    {
        static void Put(ObservableCollection<string> list, string all, IEnumerable<string> values)
        { list.Clear(); list.Add(all); foreach (var v in values.Where(v => v.Length > 0).Distinct().Order()) list.Add(v); }
        Put(BlueprintTypes, "All Types", Blueprints.Select(x => x.BlueprintType));
        Put(BlueprintKinds, "All Groups", Blueprints.Select(x => x.BlueprintKind));
        Put(BlueprintSources, "All Content", Blueprints.Select(x => x.Source));
        _bpType = "All Types"; _bpKind = "All Groups"; _bpSource = "All Content";
        OnPropertyChanged(nameof(SelectedBlueprintType)); OnPropertyChanged(nameof(SelectedBlueprintKind)); OnPropertyChanged(nameof(SelectedBlueprintSource));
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