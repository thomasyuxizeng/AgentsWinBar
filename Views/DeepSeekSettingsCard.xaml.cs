using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AgentsWinBar.Views;

/// <summary>Which DeepSeek routes each place shows: a row per route, a column per place. Changes stay on the copy until Settings is saved.</summary>
public sealed partial class DeepSeekSettingsCard : UserControl
{
    private static readonly DeepSeekPlace[] Places = [DeepSeekPlace.Dashboard, DeepSeekPlace.Flyout, DeepSeekPlace.Strip, DeepSeekPlace.Overlay];

    private readonly List<(CheckBox Box, DeepSeekPlace Place, DeepSeekRoute Route)> _boxes = [];
    private DeepSeekDisplaySettings? _settings;
    private bool _loading;

    /// <summary>A route was switched on or off somewhere.</summary>
    internal event EventHandler? Changed;

    public DeepSeekSettingsCard()
    {
        InitializeComponent();
        Logo.Data = ProviderIcons.GetGeometry(DeepSeekReadings.Id);
        foreach (var route in Enum.GetValues<DeepSeekRoute>())
        {
            var row = Matrix.RowDefinitions.Count;
            Matrix.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Add(new TextBlock { Text = DeepSeekReadings.RouteName(route), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, row, 0);
            for (var i = 0; i < Places.Length; i++)
            {
                var place = Places[i];
                if (!DeepSeekDisplaySettings.CanShow(place, route))
                {
                    Add((FrameworkElement)((DataTemplate)Resources["NoMeterTemplate"]).LoadContent(), row, i + 1);
                    continue;
                }
                // Without content, so only the box itself: it sits in the middle under its caption
                var box = new CheckBox { MinWidth = 0, Width = 20, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
                AutomationProperties.SetName(box, $"{DeepSeekReadings.RouteName(route)} on the {Name(place)}");
                box.Checked += (_, _) => OnToggled(place, route, true);
                box.Unchecked += (_, _) => OnToggled(place, route, false);
                _boxes.Add((box, place, route));
                Add(box, row, i + 1);
            }
        }

        void Add(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Matrix.Children.Add(element);
        }

        static string Name(DeepSeekPlace place) => place switch
        {
            DeepSeekPlace.Dashboard => "dashboard",
            DeepSeekPlace.Flyout => "flyout",
            DeepSeekPlace.Strip => "taskbar display",
            _ => "overlay"
        };
    }

    /// <summary>Shows and edits <paramref name="settings"/>, or lets go of them when null.</summary>
    internal void SetSettings(DeepSeekDisplaySettings? settings)
    {
        _settings = settings;
        if (settings == null) return;
        _loading = true;
        try { foreach (var (box, place, route) in _boxes) box.IsChecked = settings.Routes(place).Contains(route); }
        finally { _loading = false; }
    }

    private void OnToggled(DeepSeekPlace place, DeepSeekRoute route, bool shown)
    {
        if (_loading || _settings == null) return;
        _settings.Set(place, route, shown);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
