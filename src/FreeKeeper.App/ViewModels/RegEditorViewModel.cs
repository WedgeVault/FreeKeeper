using System.Collections.ObjectModel;
using System.Windows.Input;
using FreeKeeper.App.Services;
using FreeKeeper.Core.Reg;

namespace FreeKeeper.App.ViewModels;

public sealed class RegKeyNode : ObservableObject
{
    static readonly RegKeyNode Placeholder = new("", "", null);

    public string Name { get; private set; }
    public string Path { get; private set; }
    public RegKeyNode? Parent { get; }
    public ObservableCollection<RegKeyNode> Children { get; } = [];
    public bool IsComputer => Path.Length == 0;

    public RegKeyNode(string name, string path, RegKeyNode? parent, bool lazy = false)
    {
        Name = name;
        Path = path;
        Parent = parent;
        if (lazy) Children.Add(Placeholder);
    }

    bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value) && value) LoadChildren(); }
    }

    bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    public bool Loaded => !(Children.Count == 1 && Children[0] == Placeholder);

    public void LoadChildren(bool force = false)
    {
        if (Loaded && !force) return;
        Children.Clear();
        if (IsComputer)
        {
            foreach (var h in RegPath.Hives) Children.Add(new RegKeyNode(h.Name, h.Name, this, lazy: true));
            return;
        }
        foreach (var sub in RegEditor.SubKeys(Path))
        {
            var p = Path + "\\" + sub;
            Children.Add(new RegKeyNode(sub, p, this, lazy: RegEditor.HasSubKeys(p)));
        }
    }

    public void Renamed(string newName)
    {
        Name = newName;
        Path = RegPath.Parent(Path) + "\\" + newName;
        OnPropertyChanged(nameof(Name));
        // Children's paths are stale now: reload them lazily.
        Children.Clear();
        Children.Add(Placeholder);
        _expanded = false;
        OnPropertyChanged(nameof(IsExpanded));
    }
}

public sealed class RegValueRow
{
    public required RegValueInfo Value { get; init; }
    public string Name => Value.DisplayName;
    public string Type => Value.TypeName;
    public string Data => Value.DataText;
    public bool IsString => Value.Type is 1 or 2 or 7 or -1;
}

public sealed class RegEditorViewModel : ObservableObject
{
    readonly RegistryViewModel _page;

    public ObservableCollection<RegKeyNode> Roots { get; } = [];
    public ObservableCollection<RegValueRow> Values { get; } = [];
    public ObservableCollection<SearchHit> Hits { get; } = [];

    RegKeyNode? _selectedKey;
    public RegKeyNode? SelectedKey
    {
        get => _selectedKey;
        set
        {
            if (!Set(ref _selectedKey, value)) return;
            Address = value == null || value.IsComputer ? "Computer" : "Computer\\" + value.Path;
            LoadValues();
        }
    }

    RegValueRow? _selectedValue;
    public RegValueRow? SelectedValue { get => _selectedValue; set => Set(ref _selectedValue, value); }

    string _address = "Computer";
    public string Address { get => _address; set => Set(ref _address, value); }

    string _statusText = "";
    public string StatusText { get => _statusText; set { _statusText = value; _page.SetStatus(this, value); } }

    // Search
    string _searchText = "";
    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
    bool _searchKeys = true, _searchValues = true, _searchData = true, _wholeWord;
    public bool SearchKeys { get => _searchKeys; set => Set(ref _searchKeys, value); }
    public bool SearchValues { get => _searchValues; set => Set(ref _searchValues, value); }
    public bool SearchData { get => _searchData; set => Set(ref _searchData, value); }
    public bool WholeWord { get => _wholeWord; set => Set(ref _wholeWord, value); }
    bool _searchFromKey = true;
    public bool SearchFromKey { get => _searchFromKey; set => Set(ref _searchFromKey, value); }
    bool _searching;
    public bool IsSearching { get => _searching; set { if (Set(ref _searching, value)) { OnPropertyChanged(nameof(SearchButtonText)); CommandManager.InvalidateRequerySuggested(); } } }
    public string SearchButtonText => _searching ? "Stop" : "Find";
    bool _showSearch;
    public bool ShowSearch { get => _showSearch; set => Set(ref _showSearch, value); }
    string _searchStatus = "";
    public string SearchStatus { get => _searchStatus; set => Set(ref _searchStatus, value); }
    SearchHit? _selectedHit;
    public SearchHit? SelectedHit { get => _selectedHit; set { if (Set(ref _selectedHit, value) && value != null) Navigate(value.KeyPath, value.ValueName); } }

    public ICommand GoCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand NewKeyCommand { get; }
    public ICommand NewValueCommand { get; }
    public ICommand ModifyCommand { get; }
    public ICommand RenameValueCommand { get; }
    public ICommand DeleteValueCommand { get; }
    public ICommand RenameKeyCommand { get; }
    public ICommand DeleteKeyCommand { get; }
    public ICommand ExportKeyCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand ToggleSearchCommand { get; }
    public ICommand FindCommand { get; }

    CancellationTokenSource? _searchCts;

    /// <summary>Asks the view to scroll the tree to a key (the tree only builds rows on screen).</summary>
    public event Action<RegKeyNode>? RevealRequested;

    public RegEditorViewModel(RegistryViewModel page)
    {
        _page = page;
        bool KeyOk() => SelectedKey is { IsComputer: false };
        bool Editable() => SelectedKey is { IsComputer: false } k && k.Parent is { IsComputer: false };

        GoCommand = new RelayCommand(() => Navigate(Address));
        RefreshCommand = new RelayCommand(Refresh, KeyOk);
        NewKeyCommand = new RelayCommand(NewKey, KeyOk);
        NewValueCommand = new RelayCommand(p => NewValue(p as string ?? "1"), _ => Editable());
        ModifyCommand = new RelayCommand(Modify, () => SelectedValue != null);
        RenameValueCommand = new RelayCommand(RenameValue, () => SelectedValue is { Value.Name.Length: > 0, Value.NotSet: false });
        DeleteValueCommand = new RelayCommand(DeleteValue, () => SelectedValue is { Value.NotSet: false });
        RenameKeyCommand = new RelayCommand(RenameKey, () => SelectedKey is { } k && k.Parent is { IsComputer: false } && !RegPath.IsProtectedKey(k.Path));
        DeleteKeyCommand = new RelayCommand(DeleteKey, () => SelectedKey is { } k && k.Parent is { IsComputer: false } && !RegPath.IsProtectedKey(k.Path));
        ExportKeyCommand = new RelayCommand(ExportKey, KeyOk);
        ImportCommand = new RelayCommand(Import);
        CopyPathCommand = new RelayCommand(() => { if (SelectedKey != null) System.Windows.Clipboard.SetText(SelectedKey.Path); }, KeyOk);
        ToggleSearchCommand = new RelayCommand(() => ShowSearch = !ShowSearch);
        FindCommand = new RelayCommand(Find, () => IsSearching || SearchText.Trim().Length > 0);
    }

    public void EnsureLoaded()
    {
        if (Roots.Count > 0) return;
        var computer = new RegKeyNode("Computer", "", null, lazy: true);
        Roots.Add(computer);
        computer.IsExpanded = true;
        computer.IsSelected = true;
        SelectedKey = computer;
        StatusText = "Double-click a value to edit it. Deleting anything saves a backup first.";
    }

    void LoadValues()
    {
        Values.Clear();
        if (SelectedKey is not { IsComputer: false } k) return;
        var vals = RegEditor.Values(k.Path);
        if (vals == null) { StatusText = "This key can't be opened (it may be protected or was deleted)."; return; }
        foreach (var v in vals) Values.Add(new RegValueRow { Value = v });
        StatusText = $"{k.Path}  ·  {vals.Count(v => !v.NotSet)} values";
    }

    /// <summary>Expands the tree down to a key and selects it (and a value, if given).</summary>
    public void Navigate(string path, string? valueName = null)
    {
        EnsureLoaded();
        var p = path.Trim();
        if (p.StartsWith("Computer", StringComparison.OrdinalIgnoreCase)) p = p[8..].TrimStart('\\');
        if (p.Length == 0) { Select(Roots[0]); return; }
        if (!RegPath.TryParse(p, out var hive, out var sub)) { Dialogs.Warn($"\"{path}\" isn't a registry path. Try something like HKEY_CURRENT_USER\\Software."); return; }

        var node = Roots[0];
        node.IsExpanded = true;
        var hiveName = RegPath.HiveName(hive);
        node = node.Children.FirstOrDefault(c => c.Name == hiveName);
        if (node == null) return;
        foreach (var part in sub.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node.IsExpanded = true;
            var next = node.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (next == null) { StatusText = $"Couldn't find \"{part}\" under {node.Path}"; break; }
            node = next;
        }
        Select(node);
        RevealRequested?.Invoke(node);
        if (valueName != null) SelectedValue = Values.FirstOrDefault(v => v.Value.Name.Equals(valueName, StringComparison.OrdinalIgnoreCase));
    }

    void Select(RegKeyNode node)
    {
        if (SelectedKey != null) SelectedKey.IsSelected = false;
        node.IsSelected = true;
        SelectedKey = node;
    }

    void Refresh()
    {
        if (SelectedKey is not { } k) return;
        k.LoadChildren(force: true);
        LoadValues();
    }

    void Guarded(Action action)
    {
        try { action(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    void NewKey()
    {
        if (SelectedKey is not { IsComputer: false } k) return;
        var name = RegDialogs.Prompt("New key", $"Name for the new key under\n{k.Path}", "New Key #1");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.Contains('\\')) { Dialogs.Warn("Key names can't contain a backslash."); return; }
        Guarded(() =>
        {
            RegEditor.CreateKey(k.Path, name);
            k.LoadChildren(force: true);
            k.IsExpanded = true;
            Navigate(k.Path + "\\" + name);
        });
    }

    void NewValue(string typeText)
    {
        if (SelectedKey is not { IsComputer: false } k || !int.TryParse(typeText, out var type)) return;
        var result = RegDialogs.EditValue(null, type, [], Values.Select(v => v.Value.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (result == null) return;
        Guarded(() =>
        {
            RegEditor.SetValue(k.Path, result.Value.Name, result.Value.Type, result.Value.Data, existed: false);
            LoadValues();
            SelectedValue = Values.FirstOrDefault(v => v.Value.Name == result.Value.Name);
        });
    }

    void Modify()
    {
        if (SelectedKey is not { IsComputer: false } k || SelectedValue is not { } row) return;
        var v = row.Value;
        var result = RegDialogs.EditValue(v.Name, v.NotSet ? 1 : v.Type, v.Data, null);
        if (result == null) return;
        Guarded(() =>
        {
            RegEditor.SetValue(k.Path, v.Name, result.Value.Type, result.Value.Data, existed: !v.NotSet);
            LoadValues();
            SelectedValue = Values.FirstOrDefault(x => x.Value.Name == v.Name);
        });
    }

    void RenameValue()
    {
        if (SelectedKey is not { } k || SelectedValue is not { } row) return;
        var name = RegDialogs.Prompt("Rename value", "New name", row.Value.Name);
        if (string.IsNullOrEmpty(name) || name == row.Value.Name) return;
        Guarded(() =>
        {
            RegEditor.RenameValue(k.Path, row.Value.Name, name);
            LoadValues();
            SelectedValue = Values.FirstOrDefault(x => x.Value.Name == name);
        });
    }

    void DeleteValue()
    {
        if (SelectedKey is not { } k || SelectedValue is not { } row) return;
        if (!Dialogs.Confirm($"Delete the value \"{row.Name}\"?\n\n{k.Path}\n\nA backup is saved first (see History).", "Delete", "Cancel", kind: DialogKind.Warning)) return;
        Guarded(() =>
        {
            RegEditor.DeleteValues(k.Path, [row.Value.Name]);
            LoadValues();
        });
    }

    void RenameKey()
    {
        if (SelectedKey is not { } k) return;
        var name = RegDialogs.Prompt("Rename key", "New name", k.Name);
        if (string.IsNullOrWhiteSpace(name) || name == k.Name) return;
        if (name.Contains('\\')) { Dialogs.Warn("Key names can't contain a backslash."); return; }
        Guarded(() =>
        {
            RegEditor.RenameKey(k.Path, name);
            k.Renamed(name);
            Address = "Computer\\" + k.Path;
            LoadValues();
        });
    }

    void DeleteKey()
    {
        if (SelectedKey is not { Parent: { } parent } k) return;
        if (!Dialogs.Confirm($"Delete this key and everything inside it?\n\n{k.Path}\n\nA backup (.reg) is saved first, so you can put it back from History.",
                "Delete", "Cancel", kind: DialogKind.Warning)) return;
        Guarded(() =>
        {
            RegEditor.DeleteKey(k.Path);
            parent.Children.Remove(k);
            Select(parent);
        });
    }

    void ExportKey()
    {
        if (SelectedKey is not { IsComputer: false } k) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export key", Filter = "Registry files (*.reg)|*.reg", FileName = RegBackupName(k.Name) + ".reg" };
        if (dlg.ShowDialog() != true) return;
        Guarded(() =>
        {
            RegEditor.Export(k.Path, dlg.FileName);
            StatusText = $"Exported to {dlg.FileName}";
        });
    }

    static string RegBackupName(string s) => FreeKeeper.Core.History.RegBackup.Sanitize(s);

    void Import()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import a .reg file", Filter = "Registry files (*.reg)|*.reg" };
        if (dlg.ShowDialog() != true) return;
        if (!Dialogs.Confirm($"Merge this file into the registry?\n\n{dlg.FileName}\n\nOnly import .reg files you trust.", "Import", "Cancel", kind: DialogKind.Warning)) return;
        Guarded(() =>
        {
            if (!FreeKeeper.Core.History.RegBackup.Import(dlg.FileName)) { Dialogs.Error("Windows couldn't import that file (it may need administrator rights)."); return; }
            FreeKeeper.Core.History.ActionLog.Add("Registry", $"Imported {dlg.FileName}");
            Refresh();
            StatusText = "Imported.";
        });
    }

    void Find()
    {
        if (IsSearching) { _searchCts?.Cancel(); return; }
        var text = SearchText.Trim();
        if (text.Length == 0) return;
        Hits.Clear();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;
        var start = SearchFromKey && SelectedKey is { IsComputer: false } k ? k.Path : "";
        var (keys, values, data, whole) = (SearchKeys, SearchValues, SearchData, WholeWord);
        IsSearching = true;
        SearchStatus = "Searching…";
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        var pending = new List<SearchHit>();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        string current = "";
        timer.Tick += (_, _) =>
        {
            lock (pending) { foreach (var h in pending) Hits.Add(h); pending.Clear(); }
            SearchStatus = $"{Hits.Count:N0} found · {current}";
        };
        timer.Start();
        Task.Run(() => RegEditor.Search(start, text, keys, values, data, whole,
                h => { lock (pending) pending.Add(h); }, s => current = s, ct), ct)
            .ContinueWith(t => dispatcher.BeginInvoke(() =>
            {
                timer.Stop();
                lock (pending) { foreach (var h in pending) Hits.Add(h); pending.Clear(); }
                IsSearching = false;
                SearchStatus = t.IsCanceled || t.Exception?.InnerException is OperationCanceledException
                    ? $"Stopped · {Hits.Count:N0} found"
                    : Hits.Count >= 5000 ? "Showing the first 5,000 matches" : $"{Hits.Count:N0} found";
            }));
    }
}
