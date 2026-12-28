using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using AgentsWinBar.Models;
using AgentsWinBar.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Views;

/// <summary>
/// What the taskbar strip and the overlay show for each provider: its main account, an additional account or nothing.
/// Changes stay on the view models until Settings is saved.
/// </summary>
public sealed partial class MiniDisplaysCard : UserControl
{
    private static readonly MiniDisplay[] Displays = [MiniDisplay.Strip, MiniDisplay.Overlay];

    private sealed record Row(ProviderConfigViewModel Provider, MiniDisplay Display, UIElement Label, ComboBox Box);

    private ObservableCollection<ProviderConfigViewModel>? _providers;
    private readonly List<ProviderConfigViewModel> _watched = [];
    private readonly List<Row> _rows = [];
    private DeepSeekDisplaySettings? _deepSeek;
    private bool _stripOn;
    private bool _overlayOn;
    private bool _loading;

    public MiniDisplaysCard() => InitializeComponent();

    /// <summary>What a display has to show may have changed (see <see cref="HasContent"/>).</summary>
    internal event EventHandler? ContentChanged;

    /// <summary>Whether an enabled provider or a DeepSeek route is picked for <paramref name="display"/>; without one it stays hidden.</summary>
    internal bool HasContent(MiniDisplay display) => _watched.Any(p => p.IsEnabled && p.GetChoice(display).Shown) ||
        _deepSeek?.Routes(DeepSeekDisplaySettings.PlaceOf(display)).Count > 0;

    /// <summary>The DeepSeek routes, which have a card of their own but count as something to show here.</summary>
    internal void SetDeepSeek(DeepSeekDisplaySettings? settings)
    {
        _deepSeek = settings;
        UpdateNotes();
    }

    /// <summary>Shows the choices of <paramref name="providers"/>, or detaches from them when null.</summary>
    internal void SetProviders(ObservableCollection<ProviderConfigViewModel>? providers)
    {
        if (_providers != null) _providers.CollectionChanged -= OnProvidersChanged;
        _providers = providers;
        if (_providers != null) _providers.CollectionChanged += OnProvidersChanged;
        Rebuild();
    }

    /// <summary>The displays' own switches (under Behavior), so the card can say when a display is switched off.</summary>
    internal void SetDisplaysOn(bool strip, bool overlay)
    {
        (_stripOn, _overlayOn) = (strip, overlay);
        UpdateNotes();
    }

    // Moved up or down, or reloaded: rebuild the rows (three per display at most)
    private void OnProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    // An account added or removed (or its graphs toggle changed): its provider's choices change
    private void OnAccountsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in _rows.Where(r => ReferenceEquals(r.Provider.AdditionalAccounts, sender))) LoadChoices(row);
        UpdateNotes();
    }

    private void OnProviderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading) return;
        foreach (var row in _rows.Where(r => ReferenceEquals(r.Provider, sender)))
        {
            if (e.PropertyName == nameof(ProviderConfigViewModel.IsEnabled)) UpdateEnabled(row);
            // Changed from outside the boxes, as when the chosen account is removed
            else if (e.PropertyName is nameof(ProviderConfigViewModel.StripChoice) or nameof(ProviderConfigViewModel.OverlayChoice))
                LoadChoices(row);
        }
        UpdateNotes();
    }

    private void Rebuild()
    {
        foreach (var provider in _watched)
        {
            provider.PropertyChanged -= OnProviderPropertyChanged;
            provider.AdditionalAccounts.CollectionChanged -= OnAccountsChanged;
        }
        _watched.Clear();
        _rows.Clear();
        _watched.AddRange(_providers ?? []);

        foreach (var display in Displays)
        {
            var grid = display == MiniDisplay.Strip ? StripRows : OverlayRows;
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var provider in _watched)
            {
                var row = CreateRow(provider, display);
                Grid.SetRow((FrameworkElement)row.Label, grid.RowDefinitions.Count);
                Grid.SetRow(row.Box, grid.RowDefinitions.Count);
                Grid.SetColumn(row.Box, 1);
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.Children.Add(row.Label);
                grid.Children.Add(row.Box);
                _rows.Add(row);
                LoadChoices(row);
                UpdateEnabled(row);
            }
        }

        foreach (var provider in _watched)
        {
            provider.PropertyChanged += OnProviderPropertyChanged;
            provider.AdditionalAccounts.CollectionChanged += OnAccountsChanged;
        }
        UpdateNotes();
    }

    private Row CreateRow(ProviderConfigViewModel provider, MiniDisplay display)
    {
        var label = (FrameworkElement)((DataTemplate)Resources["ProviderLabelTemplate"]).LoadContent();
        label.DataContext = provider;
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        AutomationProperties.SetName(box, $"{provider.DisplayName} on the {(display == MiniDisplay.Strip ? "taskbar display" : "overlay")}");
        var row = new Row(provider, display, label, box);
        box.SelectionChanged += (_, _) => OnChoiceChanged(row);
        return row;
    }

    /// <summary>The main account, every additional account and "Off"; the saved choice selected (main when its account is gone).</summary>
    private void LoadChoices(Row row)
    {
        var choice = row.Provider.GetChoice(row.Display);
        _loading = true;
        try
        {
            row.Box.Items.Clear();
            ComboBoxItem Add(string text, MiniDisplayChoice value)
            {
                var item = new ComboBoxItem { Content = text, Tag = value, ContentTemplate = (DataTemplate)Resources["ChoiceTemplate"] };
                row.Box.Items.Add(item);
                if (value == choice) row.Box.SelectedItem = item;
                return item;
            }

            var main = Add("Main", MiniDisplayChoice.Main);
            foreach (var account in row.Provider.AdditionalAccounts) Add(account.Label, MiniDisplayChoice.Account(account.Id));
            Add("Off", MiniDisplayChoice.None);
            row.Box.SelectedItem ??= main;
            // The view model follows what the box shows, so a choice whose account is gone reads as main everywhere
            row.Provider.SetChoice(row.Display, SelectedChoice(row));
        }
        finally { _loading = false; }
        ShowFullLabel(row);
    }

    private static MiniDisplayChoice SelectedChoice(Row row) =>
        row.Box.SelectedItem is ComboBoxItem { Tag: MiniDisplayChoice choice } ? choice : MiniDisplayChoice.Main;

    /// <summary>The tooltip of a box carries an additional account's whole label, which the box may shorten.</summary>
    private static void ShowFullLabel(Row row) => ToolTipService.SetToolTip(row.Box,
        SelectedChoice(row).AccountId != null ? (row.Box.SelectedItem as ComboBoxItem)?.Content : null);

    private void OnChoiceChanged(Row row)
    {
        if (_loading || row.Box.SelectedItem == null) return;
        _loading = true;
        try { row.Provider.SetChoice(row.Display, SelectedChoice(row)); }
        finally { _loading = false; }
        ShowFullLabel(row);
        UpdateNotes();
    }

    /// <summary>A provider switched off above keeps its choices but cannot be changed until it is switched back on.</summary>
    private static void UpdateEnabled(Row row)
    {
        row.Box.IsEnabled = row.Provider.IsEnabled;
        row.Label.Opacity = row.Provider.IsEnabled ? 1 : 0.5;
    }

    /// <summary>Says why a display is not on screen: it is switched off, or no enabled provider is picked for it.</summary>
    private void UpdateNotes()
    {
        ShowNote(StripNote, _stripOn, HasContent(MiniDisplay.Strip));
        ShowNote(OverlayNote, _overlayOn, HasContent(MiniDisplay.Overlay));
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowNote(TextBlock note, bool isOn, bool hasContent)
    {
        note.Text = _watched.Count == 0 ? string.Empty
            : !isOn ? "Off in Behavior"
            : !hasContent ? "Hidden: nothing picked"
            : string.Empty;
        note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
