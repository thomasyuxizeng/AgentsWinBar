using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using AgentsWinBar.Helpers;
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
    private ObservableCollection<ProviderConfigViewModel>? _providers;
    private readonly List<ProviderConfigViewModel> _watched = [];
    private readonly Dictionary<(ProviderConfigViewModel, MiniDisplay), ComboBox> _boxes = [];
    private readonly List<(ProviderConfigViewModel Provider, UIElement Label)> _labels = [];
    private bool _loading;

    public MiniDisplaysCard() => InitializeComponent();

    /// <summary>Shows the choices of <paramref name="providers"/>, or detaches from them when null.</summary>
    internal void SetProviders(ObservableCollection<ProviderConfigViewModel>? providers)
    {
        if (_providers != null) _providers.CollectionChanged -= OnProvidersChanged;
        _providers = providers;
        if (_providers != null) _providers.CollectionChanged += OnProvidersChanged;
        Rebuild();
    }

    // Moved up or down, or reloaded: rebuild the rows (three at most)
    private void OnProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    // An account added or removed (or its graphs toggle changed): its provider's choices change
    private void OnAccountsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var provider in _watched.Where(p => ReferenceEquals(p.AdditionalAccounts, sender)))
        {
            LoadChoices(provider, MiniDisplay.Strip);
            LoadChoices(provider, MiniDisplay.Overlay);
        }
    }

    private void OnProviderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ProviderConfigViewModel provider) return;
        switch (e.PropertyName)
        {
            case nameof(ProviderConfigViewModel.IsEnabled):
                UpdateEnabled(provider);
                break;
            // Changed from outside the boxes, as when the chosen account is removed
            case nameof(ProviderConfigViewModel.StripChoice) when !_loading:
                LoadChoices(provider, MiniDisplay.Strip);
                break;
            case nameof(ProviderConfigViewModel.OverlayChoice) when !_loading:
                LoadChoices(provider, MiniDisplay.Overlay);
                break;
        }
        UpdateEmptyNote();
    }

    private void Rebuild()
    {
        foreach (var provider in _watched)
        {
            provider.PropertyChanged -= OnProviderPropertyChanged;
            provider.AdditionalAccounts.CollectionChanged -= OnAccountsChanged;
        }
        _watched.Clear();
        _boxes.Clear();
        _labels.Clear();
        ChoicesGrid.Children.Clear();
        ChoicesGrid.RowDefinitions.Clear();
        if (_providers is not { Count: > 0 } providers)
        {
            EmptyNote.Visibility = Visibility.Collapsed;
            return;
        }

        ChoicesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddCell(ColumnHeader("Taskbar strip"), 0, 1);
        AddCell(ColumnHeader("Overlay"), 0, 2);
        foreach (var provider in providers)
        {
            var row = ChoicesGrid.RowDefinitions.Count;
            ChoicesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = ProviderLabel(provider);
            AddCell(label, row, 0);
            _labels.Add((provider, label));
            foreach (var display in new[] { MiniDisplay.Strip, MiniDisplay.Overlay })
            {
                var box = new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0,
                    Tag = (provider, display)
                };
                AutomationProperties.SetName(box, $"{provider.DisplayName} on the {(display == MiniDisplay.Strip ? "taskbar strip" : "overlay")}");
                box.SelectionChanged += OnChoiceChanged;
                _boxes[(provider, display)] = box;
                AddCell(box, row, display == MiniDisplay.Strip ? 1 : 2);
                LoadChoices(provider, display);
            }
            UpdateEnabled(provider);
            provider.PropertyChanged += OnProviderPropertyChanged;
            provider.AdditionalAccounts.CollectionChanged += OnAccountsChanged;
            _watched.Add(provider);
        }
        UpdateEmptyNote();
    }

    private void AddCell(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        ChoicesGrid.Children.Add(element);
    }

    private static TextBlock ColumnHeader(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static StackPanel ProviderLabel(ProviderConfigViewModel provider)
    {
        var icon = new Viewbox
        {
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new PathIcon
            {
                Data = ProviderIcons.GetGeometry(provider.Id),
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
            }
        };
        var name = new TextBlock { Text = provider.DisplayName, VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            Children = { icon, name }
        };
    }

    /// <summary>"Main", every additional account and "None"; the saved choice selected (main when its account is gone).</summary>
    private void LoadChoices(ProviderConfigViewModel provider, MiniDisplay display)
    {
        if (!_boxes.TryGetValue((provider, display), out var box)) return;
        var choice = provider.GetChoice(display);
        _loading = true;
        try
        {
            box.Items.Clear();
            var main = new ComboBoxItem { Content = "Main", Tag = MiniDisplayChoice.Main };
            box.Items.Add(main);
            box.SelectedItem = main;
            foreach (var account in provider.AdditionalAccounts)
            {
                var item = new ComboBoxItem { Content = account.Label, Tag = MiniDisplayChoice.Account(account.Id) };
                box.Items.Add(item);
                if (choice.Shown && account.Id == choice.AccountId) box.SelectedItem = item;
            }
            var none = new ComboBoxItem { Content = "None", Tag = MiniDisplayChoice.None };
            box.Items.Add(none);
            if (!choice.Shown) box.SelectedItem = none;
            // The view model follows what the box shows, so a choice whose account is gone reads as main everywhere
            provider.SetChoice(display, (MiniDisplayChoice)((ComboBoxItem)box.SelectedItem).Tag);
        }
        finally { _loading = false; }
    }

    private void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { Tag: (ProviderConfigViewModel provider, MiniDisplay display) } box ||
            box.SelectedItem is not ComboBoxItem { Tag: MiniDisplayChoice choice }) return;
        _loading = true;
        try { provider.SetChoice(display, choice); }
        finally { _loading = false; }
        UpdateEmptyNote();
    }

    /// <summary>A provider switched off above keeps its choices but cannot be changed until it is switched back on.</summary>
    private void UpdateEnabled(ProviderConfigViewModel provider)
    {
        foreach (var display in new[] { MiniDisplay.Strip, MiniDisplay.Overlay })
            if (_boxes.TryGetValue((provider, display), out var box)) box.IsEnabled = provider.IsEnabled;
        foreach (var (owner, label) in _labels)
            if (ReferenceEquals(owner, provider)) label.Opacity = provider.IsEnabled ? 1 : 0.5;
    }

    /// <summary>Says which display stays hidden because no enabled provider is picked for it.</summary>
    private void UpdateEmptyNote()
    {
        var providers = _watched.Where(p => p.IsEnabled).ToList();
        var strip = providers.Any(p => p.StripChoice.Shown);
        var overlay = providers.Any(p => p.OverlayChoice.Shown);
        EmptyNote.Text = (strip, overlay) switch
        {
            (false, false) => "Nothing is picked for the taskbar strip or the overlay, so both stay hidden.",
            (false, true) => "Nothing is picked for the taskbar strip, so it stays hidden.",
            (true, false) => "Nothing is picked for the overlay, so it stays hidden.",
            _ => string.Empty
        };
        EmptyNote.Visibility = EmptyNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
