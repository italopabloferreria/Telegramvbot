using System.Windows;
using System.Windows.Controls;
using TelegramPoster.Core;

namespace TelegramPoster.Desktop;

public partial class PresetPickerWindow : Window
{
    private readonly Func<IReadOnlyList<MessageTemplate>> _saved;
    private readonly Func<Window, MessageTemplate, bool> _save;
    private readonly Func<IReadOnlyList<LinkedChannel>> _channels;
    private readonly Func<Window, LinkedChannel, bool> _configure;
    private sealed record Choice(string Title, LinkedChannel? Channel);
    private LinkedChannel? SelectedChannel => (VipChannelPicker.SelectedItem as Choice)?.Channel;
    private VipAccessStyle StyleChoice => (VipAccessStyle)Math.Max(0, VipStylePicker.SelectedIndex);
    private bool _populating;

    private bool _ready;
    private bool _refreshing;

    internal MessageTemplate? SelectedPreset { get; private set; }

    internal PresetPickerWindow(Func<IReadOnlyList<MessageTemplate>> saved,
        Func<Window, MessageTemplate, bool> save, MessageTemplate? initial,
        Func<IReadOnlyList<LinkedChannel>> channels, Func<Window, LinkedChannel, bool> configure)
    {
        _saved = saved;
        _save = save;
        _channels = channels;
        _configure = configure;
        InitializeComponent();
        Scope.SelectedIndex = 0;
        _ready = true;
        RefreshList();
        RefreshChannels(initial?.VipChannelId, initial?.VipChannelId is null);
        if (initial is null)
            Results.SelectedIndex = Results.Items.Count > 0 ? 0 : -1;
        else
            Populate(initial);
    }

    private void Refresh(object sender, RoutedEventArgs e) => RefreshList();

    private void RefreshList()
    {
        if (!_ready)
            return;
        try
        {
            _refreshing = true;
            IEnumerable<MessageTemplate> items = Scope.SelectedIndex switch
            {
                1 => _saved().OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
                2 => _saved().OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Concat(CaptionPresets.Initial),
                _ => CaptionPresets.Initial
            };
            var filtered = items.Where(x => CaptionPresets.Matches(x, Search.Text)).ToArray();
            var selected = Results.SelectedItem as MessageTemplate;
            Results.ItemsSource = filtered;
            if (selected is not null && filtered.Contains(selected))
                Results.SelectedItem = selected;
            ResultCount.Text = filtered.Length == 1 ? "1 resultado" : $"{filtered.Length} resultados";
        }
        finally { _refreshing = false; }
    }

    private void SelectPreset(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && Results.SelectedItem is MessageTemplate preset)
            Populate(preset);
    }

    private void Populate(MessageTemplate preset)
    {
        _populating = true;
        PresetName.Text = preset.Name;
        Body.Text = preset.Caption;
        HtmlBody.IsChecked = preset.Html;
        LinkLabel.Text = preset.HyperlinkLabel ?? "";
        LinkAddress.Text = preset.HyperlinkUrl ?? "";
        BotAddress.Text = preset.AccessLink ?? "";
        if (preset.VipChannelId is { } id)
            RefreshChannels(id);
        else if (LinkAddress.Text.Length > 0 || BotAddress.Text.Length > 0)
        {
            VipChannelPicker.SelectedIndex = 0;
            ManualPanel.IsExpanded = true;
        }
        if (preset.VipChannelId.HasValue)
            VipStylePicker.SelectedIndex = (int)preset.VipStyle;
        _populating = false;
        Status.Text = "Você pode ajustar antes de usar ou salvar uma cópia.";
        UpdateVipSelection(this, new RoutedEventArgs());
    }

    private void NewPreset(object sender, RoutedEventArgs e)
    {
        Results.SelectedIndex = -1;
        Populate(new MessageTemplate("", "", false, ""));
        Status.Text = "Dê um nome ao modelo e escreva a legenda.";
        PresetName.Focus();
    }

    private void RefreshChannels(long? desired, bool autoSelect = false)
    {
        var all = _channels();
        Choice[] choices = [new Choice("Nenhum · usar links manuais", null),
            ..all.Select(channel => new Choice(channel.Title, channel))];
        VipChannelPicker.ItemsSource = choices;
        VipChannelPicker.SelectedItem = desired.HasValue
            ? choices.FirstOrDefault(x => x.Channel?.Id == desired.Value) ?? choices[0]
            : autoSelect && choices.Length == 2 ? choices[1] : choices[0];
    }

    private void UpdateVipSelection(object sender, RoutedEventArgs e)
    {
        if (!_ready || _populating)
            return;
        var channel = SelectedChannel;
        var route = VipAccess.Resolve(channel);
        var automatic = channel is not null;
        var preview = automatic
            ? VipAccess.Presentation(StyleChoice, route ?? "")
            : (Label: LinkLabel.Text.Trim(), Url: LinkAddress.Text.Trim(), Button: BotAddress.Text.Trim().Length > 0);
        ManualPanel.Visibility = automatic ? Visibility.Collapsed : Visibility.Visible;
        VipStylePanel.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
        ConfigureAccessButton.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
        VipRouteHint.Text = channel is null
            ? (_channels().Count == 0 ? "Não há canal VIP vinculado a este bot. Adicione em Canais." : "Escolha o canal que os leitores devem acessar; isso não muda o destino da postagem.")
            : route is null ? "Canal privado. Cadastre uma vez o bot que dá acesso ao VIP. Nenhum convite privado será publicado."
            : (string.IsNullOrWhiteSpace(channel.VipBotAccess) ? "Endereço público preenchido: " : "Bot de acesso salvo: ") + route;
        LinkPreview.Text = preview.Label;
        LinkPreview.Visibility = preview.Label.Length > 0 && preview.Url.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AccessButtonPreview.Visibility = preview.Button && (!automatic || route is not null) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConfigureAccess(object sender, RoutedEventArgs e)
    {
        try
        {
            if (SelectedChannel is { } channel && _configure(this, channel))
                RefreshChannels(channel.Id);
        }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
    }

    private MessageTemplate ReadPreset()
    {
        var name = PresetName.Text.Trim();
        var caption = Body.Text.Trim();
        var html = HtmlBody.IsChecked == true;
        if (SelectedChannel is { } selected)
        {
            if (name.Length is < 1 or > 100)
                throw new ArgumentException("Informe um nome para o modelo.");
            var route = VipAccess.Resolve(selected) ??
                throw new ArgumentException("Cadastre o bot de acesso do VIP privado ou escolha Nenhum para editar sem preencher o acesso.");
            var display = VipAccess.Presentation(StyleChoice, route);
            CaptionPresets.Compose(caption, html, display.Label, display.Url);
            return new MessageTemplate(name, caption, html, "", VipChannelId: selected.Id, VipStyle: StyleChoice);
        }
        var button = BotAddress.Text.Trim();
        var label = LinkLabel.Text.Trim();
        var url = LinkAddress.Text.Trim();
        if (name.Length is < 1 or > 100 || (caption.Length == 0 && label.Length == 0 && button.Length == 0))
            throw new ArgumentException("Informe um nome e escreva a legenda, o hiperlink ou o botão VIP.");
        CaptionPresets.Compose(caption, html, label, url);
        if (button.Length != 0)
            VipAccess.ValidatePostLink(button);
        return new MessageTemplate(name, caption, html, button, label, url);
    }

    private void SavePreset(object sender, RoutedEventArgs e)
    {
        try
        {
            var preset = ReadPreset();
            if (!_save(this, preset))
                return;
            Scope.SelectedIndex = 1;
            Search.Clear();
            RefreshList();
            Results.SelectedItem = preset;
            Status.Text = "Modelo salvo. Ele estará disponível em Meus modelos.";
        }
        catch (ArgumentException ex) { Status.Text = ex.Message; }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
    }

    private void UsePreset(object sender, RoutedEventArgs e)
    {
        try
        {
            SelectedPreset = ReadPreset();
            DialogResult = true;
        }
        catch (ArgumentException ex) { Status.Text = ex.Message; }
    }
}
