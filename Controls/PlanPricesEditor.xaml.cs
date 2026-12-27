using System.Globalization;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Globalization.NumberFormatting;

namespace AgentsWinBar.Controls;

/// <summary>
/// What each account pays a month, one row per account: the plan, how it is billed, the list price, the discount and the price that gives. The price can
/// be typed over; "Custom" then stands in the discount's place until a dropdown puts the list price back. An unticked account does not count.
/// </summary>
public sealed partial class PlanPricesEditor : UserControl
{
    /// <summary>The width one row per account needs. With less, an account's dropdowns go under its name.</summary>
    public const double WideWidth = 776;
    private const double NarrowWidth = 508;
    /// <summary>From a price box's edge to its number, so the caption above and the total below line up with it.</summary>
    private const double PayInset = 6;
    private const string Dash = "—";

    /// <summary>One account's controls and what they show now.</summary>
    private sealed class Row(DashboardProvider provider, AccountPrice price)
    {
        public DashboardProvider Provider { get; } = provider;
        public AccountPrice Price { get; set; } = price;
        /// <summary>The plan the discount dropdown's items are for.</summary>
        public ListedPlan? DiscountsFor { get; set; }
        /// <summary>The discount dropdown's last item, "Custom": hidden unless the price is one.</summary>
        public ComboBoxItem? CustomItem { get; set; }
        public required CheckBox Counts { get; init; }
        /// <summary>The icon and the name, which fade with the list price while the account does not count.</summary>
        public FrameworkElement[] Labels { get; set; } = [];
        public required ComboBox Plan { get; init; }
        public required ComboBox Billing { get; init; }
        public required TextBlock OnlyBilling { get; init; }
        public required TextBlock List { get; init; }
        public required ComboBox Discount { get; init; }
        public required TextBlock OnlyDiscount { get; init; }
        public required NumberBox Pay { get; init; }
    }

    private readonly List<Row> _rows = [];
    private readonly TextBlock _total;
    private bool _syncing;

    /// <summary>The owner changed an account's price.</summary>
    public event Action<DashboardProvider, AccountPrice>? PriceChanged;

    public PlanPricesEditor(IReadOnlyList<DashboardProvider> accounts, DashboardViewSettings view, double availableWidth)
    {
        InitializeComponent();
        var narrow = availableWidth < WideWidth;
        Width = narrow ? Math.Clamp(availableWidth, 0, NarrowWidth) : WideWidth;
        void Column(double width, GridUnitType unit = GridUnitType.Pixel) => Table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, unit) });
        Column(44);
        Column(1, GridUnitType.Star);
        if (!narrow) Column(158);
        Column(100);
        Column(52);
        if (!narrow) Column(162);
        Column(narrow ? 104 : 88);
        var last = Table.ColumnDefinitions.Count - 1;

        // Wide: name, plan, billing, list, discount, price. Narrow: name, list, price over plan, billing, discount.
        NextRow();
        if (!narrow)
        {
            Caption("Plan", 2);
            Caption("Billing", 3);
            Caption("Discount", 5);
        }
        var listCaption = Caption("List", narrow ? 3 : 4, right: true);
        ToolTipService.SetToolTip(listCaption, $"Public US list price a month for one seat, checked on {PlanPriceList.CheckedOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}");
        Caption("$ a month", last, right: true);
        foreach (var account in accounts) AddAccount(account, AccountPricing.For(account, view), narrow, last);

        NextRow();
        var line = new Border { Style = (Style)Resources["Line"] };
        Grid.SetColumnSpan(line, last + 1);
        Place(line, 0);
        NextRow();
        var source = new TextBlock
        {
            Text = $"List prices as of {PlanPriceList.CheckedOn.ToString("MMM yyyy", CultureInfo.InvariantCulture)}", Style = (Style)Resources["ColumnCaption"], VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumnSpan(source, narrow ? 2 : 3);
        Place(source, 0);
        var totalCaption = new TextBlock { Text = "Total", Style = (Style)Resources["ListPrice"] };
        Place(totalCaption, last - 1);
        _total = new TextBlock { Style = (Style)Resources["AccountName"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, PayInset, 0) };
        Place(_total, last);
        ShowTotal();
    }

    private int CurrentRow => Table.RowDefinitions.Count - 1;

    private void NextRow() => Table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

    private void Place(FrameworkElement element, int column)
    {
        Grid.SetRow(element, CurrentRow);
        Grid.SetColumn(element, column);
        Table.Children.Add(element);
    }

    private TextBlock Caption(string text, int column, bool right = false)
    {
        // In line with the text inside the controls below it
        var caption = new TextBlock
        {
            Text = text, Style = (Style)Resources["ColumnCaption"], TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            Margin = right ? new Thickness(0, 0, column == Table.ColumnDefinitions.Count - 1 ? PayInset : 0, 0) : new Thickness(10, 0, 0, 0)
        };
        Place(caption, column);
        return caption;
    }

    private void AddAccount(DashboardProvider account, AccountPrice price, bool narrow, int last)
    {
        ComboBox Choice(string name)
        {
            var box = new ComboBox { Style = (Style)Resources["Choice"] };
            AutomationProperties.SetName(box, $"{account.DisplayName}, {name}");
            return box;
        }
        TextBlock Text(string style) => new() { Style = (Style)Resources[style] };
        var row = new Row(account, price)
        {
            Counts = new CheckBox { Style = (Style)Resources["Counts"] }, Plan = Choice("plan"), Billing = Choice("billing"), OnlyBilling = Text("OnlyValue"), List = Text("ListPrice"), Discount = Choice("discount"), OnlyDiscount = Text("OnlyValue"),
            Pay = new NumberBox
            {
                Minimum = 0, Maximum = (double)DashboardViewSettings.MaxPlanPrice, PlaceholderText = "Not set", FontSize = 13, MinHeight = 28,
                VerticalAlignment = VerticalAlignment.Center, NumberFormatter = new DecimalFormatter { FractionDigits = 2, IntegerDigits = 1, IsGrouped = false }
            }
        };
        AutomationProperties.SetName(row.Pay, $"{account.DisplayName}, dollars a month");
        AutomationProperties.SetName(row.Counts, $"{account.DisplayName}, counts towards your plans' value");
        ToolTipService.SetToolTip(row.Counts, "Counts towards the total and what your use is worth");
        // The keyboard follows an account's sum: whether it counts, plan, billing, discount, then the price, also where the price is drawn above them
        var order = _rows.Count * 5;
        foreach (var part in new Control[] { row.Counts, row.Plan, row.Billing, row.Discount, row.Pay }) part.TabIndex = order++;

        NextRow();
        var icon = new Viewbox { Width = 14, Height = 14, Child = new PathIcon { Data = DashboardFormat.Icon(account.Id), Style = (Style)Resources["AccountIcon"] } };
        var lead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        lead.Children.Add(row.Counts);
        lead.Children.Add(icon);
        Place(lead, 0);
        var name = Text("AccountName");
        name.Text = account.DisplayName;
        ToolTipService.SetToolTip(name, string.IsNullOrWhiteSpace(account.Plan) ? account.DisplayName : $"{account.DisplayName}\nReported plan: {account.Plan}");
        Place(name, 1);
        row.Labels = [icon, name, row.List, row.OnlyBilling, row.OnlyDiscount];
        Place(row.List, narrow ? 3 : 4);
        if (!narrow) PlaceChoices(2, 3, 5);
        Place(row.Pay, last);
        if (narrow)
        {
            Grid.SetColumnSpan(name, 2);
            NextRow();
            foreach (var part in new FrameworkElement[] { row.Discount, row.OnlyDiscount }) Grid.SetColumnSpan(part, 2);
            // The gap to the next account is larger than the one between an account's own two lines
            foreach (var part in new FrameworkElement[] { row.Plan, row.Billing, row.Discount }) part.Margin = new Thickness(0, 0, 0, 8);
            foreach (var part in new[] { row.OnlyBilling, row.OnlyDiscount }) part.Margin = new Thickness(10, 0, 0, 8);
            PlaceChoices(1, 2, 3);
        }
        void PlaceChoices(int plan, int billing, int discount)
        {
            Place(row.Plan, plan);
            Place(row.Billing, billing);
            Place(row.OnlyBilling, billing);
            Place(row.Discount, discount);
            Place(row.OnlyDiscount, discount);
        }

        foreach (var plan in PlanPriceList.For(account.Id)) AddItem(row.Plan, plan.Name, plan);
        AddItem(row.Billing, "Monthly", false);
        AddItem(row.Billing, "Annual", true);
        _rows.Add(row);
        Show(row);
        // The box has no alignment of its own
        row.Pay.Loaded += (_, _) => { if (InputOf(row.Pay) is { } input) input.TextAlignment = TextAlignment.Right; };
        row.Counts.Checked += (_, _) => Change(row, p => p with { Excluded = false });
        row.Counts.Unchecked += (_, _) => Change(row, p => p with { Excluded = true });
        row.Plan.SelectionChanged += (_, _) => Change(row, p => row.Plan.SelectedItem is ComboBoxItem { Tag: ListedPlan plan } ? p.WithPlan(plan) : p);
        row.Billing.SelectionChanged += (_, _) => Change(row, p => row.Billing.SelectedItem is ComboBoxItem { Tag: bool annual } ? p.WithBilling(annual) : p);
        row.Discount.SelectionChanged += (_, _) => Change(row, p => row.Discount.SelectedItem is ComboBoxItem item && item != row.CustomItem ? p.WithDiscount(item.Tag as PlanDiscount) : p);
        row.Pay.ValueChanged += (_, _) => Change(row, p => p.WithPrice(double.IsFinite(row.Pay.Value) ? Math.Round((decimal)row.Pay.Value, 2) : null));
    }

    private static TextBox? InputOf(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as TextBox ?? InputOf(child)) is { } found) return found;
        }
        return null;
    }

    private ComboBoxItem AddItem(ComboBox box, string text, object? tag)
    {
        var item = new ComboBoxItem { Content = text, Tag = tag, ContentTemplate = (DataTemplate)Resources["ChoiceTemplate"] };
        box.Items.Add(item);
        return item;
    }

    private void Change(Row row, Func<AccountPrice, AccountPrice> change)
    {
        if (_syncing) return;
        try
        {
            var price = change(row.Price);
            var changed = price != row.Price;
            row.Price = price;
            // Also when nothing changed: an emptied box shows the list price again. After this event, because it can change the
            // selection of the dropdown that raised it
            DispatcherQueue.TryEnqueue(() =>
            {
                try { Show(row); }
                catch (Exception ex) { App.LogHandled("Showing a plan price failed", ex); }
            });
            if (!changed) return;
            ShowTotal();
            PriceChanged?.Invoke(row.Provider, price);
        }
        catch (Exception ex) { App.LogHandled("Changing a plan price failed", ex); }
    }

    private void Show(Row row)
    {
        var price = row.Price;
        _syncing = true;
        try
        {
            row.Counts.IsChecked = !price.Excluded;
            foreach (var part in new Control[] { row.Plan, row.Billing, row.Discount, row.Pay }) part.IsEnabled = !price.Excluded;
            foreach (var part in row.Labels) part.Opacity = price.Excluded ? 0.4 : 1;

            row.Plan.SelectedItem = row.Plan.Items.OfType<ComboBoxItem>().First(i => (i.Tag as ListedPlan)?.Id == price.Plan.Id);

            var bothBillings = price.Plan.Offers(false) && price.Plan.Offers(true);
            if (bothBillings) row.Billing.SelectedIndex = price.Annual ? 1 : 0;
            DashboardFormat.SetVisible(row.Billing, bothBillings);
            DashboardFormat.SetVisible(row.OnlyBilling, !bothBillings);
            row.OnlyBilling.Text = price.Plan.Offers(false) ? price.ListPrice == 0 ? Dash : "Monthly" : price.Plan.Offers(true) ? "Annual" : Dash;

            row.List.Text = price.ListPrice is { } list ? CostFormatter.Money(list).Replace(".00", string.Empty) + (price.Plan.PlusUsage ? "+" : string.Empty) : Dash;
            ToolTipService.SetToolTip(row.List, price.Plan.PlusUsage ? "Per seat, plus usage" : null);

            var custom = price.IsCustom && price.Expected != null;
            var discounts = custom || price.Plan.Discounts.Count > 0;
            // Only for another plan, which another dropdown picks: this one may still be closing on the item just picked, and WinUI crashes
            // when its items go away then
            if (row.DiscountsFor != price.Plan)
            {
                row.DiscountsFor = price.Plan;
                row.Discount.Items.Clear();
                AddItem(row.Discount, "None", null);
                foreach (var discount in price.Plan.Discounts)
                    if (AddItem(row.Discount, discount.Name, discount) is var item && discount.Note != null) ToolTipService.SetToolTip(item, discount.Note);
                row.CustomItem = AddItem(row.Discount, "Custom", null);
            }
            if (row.CustomItem is { } customItem)
            {
                customItem.IsEnabled = custom;
                DashboardFormat.SetVisible(customItem, custom);
            }
            row.Discount.SelectedIndex = custom ? row.Discount.Items.Count - 1
                : row.Discount.Items.ToList().FindIndex(i => (i as ComboBoxItem)?.Tag as PlanDiscount == price.Discount);
            DashboardFormat.SetVisible(row.Discount, discounts);
            DashboardFormat.SetVisible(row.OnlyDiscount, !discounts);
            row.OnlyDiscount.Text = price.Expected is > 0 ? "None" : Dash;

            row.Pay.Value = price.Price is { } pay ? (double)pay : double.NaN;
        }
        finally { _syncing = false; }
    }

    private void ShowTotal() => DashboardFormat.SetText(_total, CostFormatter.Money(_rows.Where(r => !r.Price.Excluded).Sum(r => r.Price.Price ?? 0)));
}
