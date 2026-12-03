using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ModManager;

public partial class ProfileEditorWindow : Window
{
    private readonly ProfileEditorData data;
    private readonly Dictionary<string, ProfileModInfo> options;
    private readonly HashSet<string> selected;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal ProfileEditorWindow(ProfileEditorData data, bool captureCurrent)
    {
        this.data = data;
        options = data.Options.Where(item => data.HiddenNames?.Contains(item.Name) != true).ToDictionary(item => item.Name, Names);
        selected = data.Profile is { } original
            ? original.EnabledMods.Where(id => data.HiddenNames?.Contains(id) != true).ToHashSet(Names)
            : captureCurrent ? data.Entries.Where(entry => entry.CanToggle && !entry.Disabled && options.ContainsKey(entry.DisplayName))
                .Select(entry => entry.DisplayName).ToHashSet(Names)
            : new(Names);
        InitializeComponent();
        Title = data.Profile is not null ? TextFor("ViewEditPreset") : captureCurrent ? TextFor("SaveCurrentStateAsNewPreset") : TextFor("NewPreset");
        NameInput.Text = data.Profile?.Name ?? "";
        NameInput.IsReadOnly = !CanEdit;
        CopyButton.Visibility = DeleteButton.Visibility = data.Profile is null ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = CopyButton.IsEnabled = DeleteButton.IsEnabled = CanEdit;
        SyncNotice.Text = string.Join(" ", new[]
        {
            data.VisibleRenameCount > 0 ? FormatText("UpdatedNamesFromHistory", data.VisibleRenameCount) : null,
            data.Warning,
            CanEdit ? null : TextFor("RecoverTheInterruptedOperationBeforeEditingThePreset")
        }.OfType<string>());
        RefreshLists();
        Loaded += (_, _) => (data.Profile is null ? NameInput : Search).Focus();
    }

    public bool CanEdit => !data.Pending;
    internal string SavedName { get; private set; } = "";
    internal string[] EnabledNames => selected.ToArray();
    internal bool SaveAsCopy { get; private set; }
    internal bool DeleteRequested { get; private set; }

    private void RefreshLists()
    {
        var sorted = selected.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var found = sorted.Where(options.ContainsKey).ToArray();
        var missing = sorted.Length - found.Length;
        MembersTitle.Text = FormatText("ToEnable", found.Length) + (missing > 0 ? FormatText("Missing", missing) : "");
        Members.ItemsSource = sorted.Where(id => !options.ContainsKey(id))
            .Select(id => new ProfileModInfo(id, TextFor("MissingLabel")))
            .Concat(found.Select(id => options[id])).ToArray();
        RefreshCandidates();
    }

    private void RefreshCandidates()
    {
        var query = Search.Text.Trim();
        var matches = options.Values.Where(item => !selected.Contains(item.Name) && (query.Length == 0 || item.Matches(query))).ToArray();
        Candidates.ItemsSource = matches;
        SearchStatus.Text = matches.Length == 0 ? TextFor("NoMatchingModsToAdd") : FormatText("AvailableToAdd", matches.Length);
    }

    private void SearchChanged(object sender, RoutedEventArgs e)
    {
        if (Candidates is not null && SearchStatus is not null)
            RefreshCandidates();
    }

    private void AddMember(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProfileModInfo item })
            Add(item);
    }

    private void Add(ProfileModInfo item)
    {
        if (!CanEdit)
            return;
        if (ModProfiles.EnabledConflicts(selected.Append(item.Name)).FirstOrDefault() is { } conflict)
        {
            Notice.Text = conflict;
            return;
        }
        if (selected.Add(item.Name))
        {
            Notice.Text = "";
            RefreshLists();
        }
    }

    private void RemoveMember(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProfileModInfo item })
            Remove(item);
    }

    private void Remove(ProfileModInfo item)
    {
        if (CanEdit && selected.Remove(item.Name))
        {
            Notice.Text = "";
            RefreshLists();
        }
    }

    private void SearchKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Candidates.Items.Count > 0)
        {
            Add((ProfileModInfo)(Candidates.SelectedItem ?? Candidates.Items[0]));
            e.Handled = true;
        }
    }

    private void MemberKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Members.SelectedItem is ProfileModInfo item)
        {
            Remove(item);
            e.Handled = true;
        }
    }

    private void Save(object sender, RoutedEventArgs e) => Finish(asCopy: false);
    private void SaveCopy(object sender, RoutedEventArgs e) => Finish(asCopy: true);

    private void Finish(bool asCopy)
    {
        if (!CanEdit)
            return;
        var name = NameInput.Text.Trim();
        if (asCopy && Names.Equals(name, data.Profile?.Name))
        {
            var number = 1;
            do
            {
                var suffix = number == 1 ? TextFor("PresetCopySuffix") : FormatText("PresetNumberedCopySuffix", number);
                var baseName = data.Profile!.Name;
                name = ModNaming.LimitDescription(baseName, 80 - suffix.Length) + suffix;
                number++;
            } while (data.PresetNames.Contains(name, Names));
        }
        if (name.Length == 0)
            Notice.Text = TextFor("EnterAPresetName");
        else if ((asCopy || !Names.Equals(name, data.Profile?.Name)) && data.PresetNames.Contains(name, Names))
            Notice.Text = TextFor("ThisPresetNameIsAlreadyInUseChoose");
        else if (ModProfiles.EnabledConflicts(selected).FirstOrDefault() is { } conflict)
            Notice.Text = conflict;
        else
        {
            SavedName = name;
            SaveAsCopy = asCopy;
            DialogResult = true;
        }
    }

    private void DeleteProfile(object sender, RoutedEventArgs e)
    {
        if (CanEdit && data.Profile is { } saved && new DeleteConfirmationDialog(this, TextFor("DeletePreset"),
                FormatText("DeletePresetFormat", saved.Name), TextFor("DeletePresetAdvice")).ShowDialog() == true)
        {
            DeleteRequested = true;
            DialogResult = true;
        }
    }
}
