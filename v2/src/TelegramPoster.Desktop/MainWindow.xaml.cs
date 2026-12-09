using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TelegramPoster.Core;

namespace TelegramPoster.Desktop;

public partial class MainWindow : Window
{
    private static readonly (string Title, string Note)[] Sections =
    [
        ("Fila de publicação", "Histórico e próximas aulas em um só lugar."),
        ("Editor de publicação", "Organize os arquivos, a legenda e o ritmo da sequência."),
        ("Biblioteca", "Separe as prévias das aulas completas."),
        ("Canais", "Vincule os canais e grupos que você administra."),
        ("Modelos", "Reaproveite mensagens já prontas."),
        ("Configurações", "Conecte o bot publicador à Bot API.")
    ];

    private readonly string _profile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelegramAutoPosterV2");
    private readonly StudioStore? _store;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private StudioState State => _store?.State ?? throw new InvalidOperationException("Perfil indisponível.");
    private string CredentialFile => Path.Combine(_profile, "publisher.bin");
    private string PreparedRoot => Path.Combine(_profile, "aulas-marcadas");
    private CancellationTokenSource? _preparation;
    private string _token = "";
    private bool _enabled;
    private bool _sending;
    private bool _busy;
    private bool _halted;
    private bool _ready;
    private long? _editorChannel;
    private long? _editorVipChannelId;
    private VipAccessStyle _editorVipStyle;
    private readonly Dictionary<string, MessageTemplate> _clipPresets = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        if (SystemParameters.HighContrast)
            ApplySystemContrast();
        try
        {
            _store = new StudioStore(_profile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _halted = true;
            Pages.IsEnabled = false;
            Notice.Text = "Não foi possível abrir o perfil. Verifique se outra instância está aberta ou se o arquivo local está acessível.";
            ShowPage(0);
            return;
        }
        try { _token = ReadToken(); }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Notice.Text = "A credencial não pôde ser aberta. Informe o token novamente em Configurações.";
        }

        ModePicker.SelectedIndex = State.Mode == TelegramApiMode.Local ? 0 : 1;
        PortInput.Text = State.Port.ToString(CultureInfo.InvariantCulture);
        WatermarkTextInput.Text = State.WatermarkText;
        WatermarkPositionInput.SelectedIndex = Enum.IsDefined(State.WatermarkPosition) ? (int)State.WatermarkPosition : 0;
        _ready = true;
        UpdateModeHint();
        RefreshLists();
        UpdateWatermark();
        ShowPage(_token.Length > 0 ? 0 : 5);
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        if (Environment.GetCommandLineArgs().Contains("--local-setup", StringComparer.Ordinal))
        {
            Loaded += (_, _) =>
            {
                ShowPage(5);
                ShowLocalApi();
            };
        }
        else
        {
            var args = Environment.GetCommandLineArgs();
            var sourceIndex = Array.IndexOf(args, "--preview-source");
            if (sourceIndex >= 0 && sourceIndex + 1 < args.Length)
            {
                var source = args[sourceIndex + 1];
                Loaded += async (_, _) =>
                {
                    ShowPage(1);
                    await PrepareCutsAsync(source);
                };
            }
        }
    }

    private void ApplySystemContrast()
    {
        var colors = Application.Current.Resources;
        colors["Ink"] = SystemColors.WindowTextBrush;
        colors["Muted"] = SystemColors.WindowTextBrush;
        colors["Line"] = SystemColors.WindowTextBrush;
        colors["Canvas"] = SystemColors.WindowBrush;
        colors["Accent"] = SystemColors.WindowTextBrush;
        colors["AccentSoft"] = SystemColors.WindowBrush;
    }

    private string ReadToken()
    {
        if (!File.Exists(CredentialFile))
            return "";
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(CredentialFile), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void WriteToken(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            var cipher = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            var temp = CredentialFile + ".tmp";
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, CredentialFile, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private void Save()
    {
        try { _store!.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _enabled = false;
            _halted = true;
            throw new InvalidOperationException("Não foi possível gravar o estado local. A fila foi bloqueada; não inicie outro envio.");
        }
    }

    private async Task Command(Func<Task> action, bool protectEditor = true)
    {
        if (_halted || _busy)
            return;
        if (protectEditor && (_sending || _enabled))
        {
            Notice.Text = "Pause a fila e espere o envio atual terminar para alterar a configuração.";
            return;
        }
        _busy = true;
        Pages.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Notice.Text = SafeError(ex); }
        finally
        {
            _busy = false;
            Pages.IsEnabled = !_halted;
            RefreshQueue();
        }
    }

    private Task Command(Action action, bool protectEditor = true) =>
        Command(() => { action(); return Task.CompletedTask; }, protectEditor);

    private static string SafeError(Exception ex) => ex switch
    {
        ApiRejection { Status: 401 } => "O Telegram rejeitou o token. Confira a credencial do BotFather.",
        ApiRejection { Status: 400 or 403 } => "A API rejeitou a operação. Confira o destino, a permissão do bot e a mídia.",
        ApiRejection { Status: 429 } => "O Telegram aplicou um limite temporário. Aguarde o tempo indicado.",
        ApiRejection or UncertainDelivery or ArgumentException or InvalidOperationException => ex.Message,
        IOException or UnauthorizedAccessException => "Não foi possível acessar a pasta ou o arquivo selecionado.",
        _ => "Não foi possível concluir a operação. Nenhuma tentativa automática será feita."
    };

    private TelegramVideoTransport CreateTransport() =>
        new(_token.Length > 0 && State.PublisherId > 0 ? _token :
            throw new InvalidOperationException("Teste e salve o bot em Configurações primeiro."), State.Mode, State.Port);

    private void Navigate(object sender, RoutedEventArgs e) =>
        ShowPage(int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture));

    private void ShowPage(int index)
    {
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < Nav.Children.Count; i++)
        {
            var button = (Button)Nav.Children[i];
            if (i == index)
            {
                button.Background = (Brush)FindResource("AccentSoft");
                button.BorderBrush = (Brush)FindResource("Line");
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
            }
        }
        PageTitle.Text = Sections[index].Title;
        PageSubtitle.Text = Sections[index].Note;
    }

    private void RefreshLists()
    {
        var old = _editorChannel;
        var list = State.Channels.ToArray();
        ChannelPicker.ItemsSource = list;
        ChannelList.ItemsSource = list;
        if (old is not null && list.FirstOrDefault(x => x.Id == old) is LinkedChannel selected)
            ChannelPicker.SelectedItem = selected;
        TemplateList.ItemsSource = State.Templates.ToArray();
        CurrentFree.Text = string.IsNullOrEmpty(State.FreeFolder) ? "Nenhuma pasta selecionada" : State.FreeFolder;
        CurrentVip.Text = string.IsNullOrEmpty(State.VipFolder) ? "Nenhuma pasta selecionada" : State.VipFolder;
        PublisherBadge.Text = _token.Length > 0 && State.PublisherId > 0
            ? $"@{State.PublisherName} · {(State.Mode == TelegramApiMode.Local ? "API local" : "API hospedada")}"
            : "Bot não configurado";
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        if (!_ready)
            return;
        var selection = (JobsGrid.SelectedItem as PostJob)?.Id;
        var jobs = State.Jobs.ToArray();
        JobsGrid.ItemsSource = jobs;
        if (selection is Guid id)
            JobsGrid.SelectedItem = jobs.FirstOrDefault(x => x.Id == id);
        EmptyQueue.Visibility = jobs.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateQueueStatus();
    }

    private void UpdateQueueStatus()
    {
        var job = QueueRules.Head(State);
        QueueHeadline.Text = _halted ? "Fila bloqueada" : _sending ? "Enviando um vídeo" : _enabled ? "Fila ativa" : "Fila pausada";
        QueueSummary.Text = job is null ? "Nenhuma publicação pendente." : job.Status switch
        {
            PostStatus.Uncertain or PostStatus.Failed => "A próxima aula aguarda sua revisão.",
            PostStatus.Sending => job.FileName,
            _ => $"Próximo envio: {QueueRules.Due(State, job).ToLocalTime():dd/MM HH:mm} ou depois"
        };
        RunButton.IsEnabled = !_halted && !_enabled && !_sending && !_busy && job is { Status: PostStatus.Pending };
        PauseButton.IsEnabled = _enabled;
        UpdateJobNote();
    }

    private void JobSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_ready)
            UpdateJobNote();
    }

    private void UpdateJobNote()
    {
        var job = JobsGrid.SelectedItem as PostJob;
        RetryButton.IsEnabled = !_enabled && !_sending && !_halted && job?.Status == PostStatus.Failed;
        CancelButton.IsEnabled = !_enabled && !_sending && !_halted && job?.Status is (PostStatus.Pending or PostStatus.Failed or PostStatus.Uncertain);
        JobNote.Text = job is null ? "Selecione um item para ver o diagnóstico." :
            string.IsNullOrEmpty(job.Note) ? $"{job.StatusLabel} · {job.Destination}" : job.Note;
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
        => UpdateModeHint();

    private void OpenLocalApi(object sender, RoutedEventArgs e) => ShowLocalApi();

    private void ShowLocalApi()
    {
        if (_enabled || _sending || _busy)
        {
            Notice.Text = "Pause a fila e aguarde o envio atual antes de configurar o servidor.";
            return;
        }
        var dialog = new LocalApiWindow(_profile) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Started)
            Notice.Text = "Servidor local respondendo. Bot e fila continuam no modo salvo. A migração ainda não foi feita.";
    }

    private TelegramApiMode ChosenMode =>
        ModePicker.SelectedIndex == 1 ? TelegramApiMode.Hosted : TelegramApiMode.Local;

    private void UpdateModeHint()
    {
        if (PortInput is null || ModeHint is null)
            return;
        var local = ChosenMode == TelegramApiMode.Local;
        PortInput.IsEnabled = local;
        ModeHint.Text = local
            ? "Até 2 GB por vídeo. Use Configurar servidor local para preparar e iniciar o serviço. Se o bot já usa a API hospedada, finalize a migração antes de testar."
            : "Até 50 MB por vídeo. Este é o modo alternativo; aulas maiores precisam do servidor local. Uma troca só é gravada depois do teste de conexão.";
    }

    private async void SaveSettings(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var mode = ChosenMode;
        if (!int.TryParse(PortInput.Text.Trim(), out var port) || port is < 1 or > 65535)
            throw new ArgumentException("A porta deve estar entre 1 e 65535.");
        var candidate = TokenInput.Password.Trim();
        if (candidate.Length == 0)
            candidate = _token;
        using var client = new TelegramVideoTransport(candidate, mode, port);
        Notice.Text = "Verificando a conexão sem publicar…";
        var publisher = await client.GetPublisherAsync();
        if (State.PublisherId != 0 && State.PublisherId != publisher.Id &&
            (State.Channels.Count > 0 || QueueRules.Head(State) is not null))
            throw new ArgumentException("Remova os vínculos e resolva a fila antes de trocar para outro bot.");
        WriteToken(candidate);
        State.PublisherId = publisher.Id;
        State.PublisherName = publisher.Username;
        State.Mode = mode;
        State.Port = port;
        Save();
        _token = candidate;
        TokenInput.Clear();
        Notice.Text = "Bot verificado e salvo neste perfil. Nenhuma postagem foi feita.";
        RefreshLists();
    });

    private async void LinkChannel(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var input = ChatInput.Text;
        var role = RolePicker.SelectedIndex == 1 ? ChannelRole.Vip : ChannelRole.Free;
        using var client = CreateTransport();
        Notice.Text = "Verificando identificação e permissões do canal…";
        var publisher = await client.GetPublisherAsync();
        if (publisher.Id != State.PublisherId)
            throw new InvalidOperationException("O token não corresponde ao bot salvo.");
        var channel = await client.VerifyDestinationAsync(input, role, publisher);
        var existing = State.Channels.SingleOrDefault(x => x.Id == channel.Id);
        if (existing is not null && existing.Role != role)
            throw new ArgumentException("Este destino já tem outro tipo. Resolva a fila e remova o vínculo antes de mudar.");
        if (!Confirm($"Vincular {channel.Display}? Confirme que é seu destino e que a classificação está correta."))
        {
            Notice.Text = "Vínculo cancelado.";
            return;
        }
        if (existing is not null)
        {
            State.Channels.Remove(existing);
            if (existing.PublisherId == channel.PublisherId && channel.Role == ChannelRole.Vip)
                channel = channel with { VipBotAccess = existing.VipBotAccess };
        }
        State.Channels.Add(channel);
        Save();
        RefreshLists();
        ChatInput.Clear();
        Notice.Text = $"{channel.Display} vinculado. Nenhuma postagem foi feita.";
    });

    private async void FindRecentChannels(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        RecentChannels.ItemsSource = null;
        RecentChannels.Visibility = Visibility.Collapsed;
        using var client = CreateTransport();
        Notice.Text = "Buscando mudanças recentes nas permissões do bot. Nenhuma postagem será feita.";
        var publisher = await client.GetPublisherAsync();
        if (publisher.Id != State.PublisherId)
            throw new InvalidOperationException("O token não corresponde ao bot salvo.");
        var recent = await client.FindRecentChannelsAsync(publisher);
        var choices = recent.Where(x => State.Channels.All(y => y.Id != x.Id)).ToArray();
        if (choices.Length == 0)
        {
            Notice.Text = "Não encontrei novos canais em eventos recentes. Copie o link de uma publicação do canal e cole abaixo.";
            return;
        }
        RecentChannels.ItemsSource = choices;
        RecentChannels.Visibility = Visibility.Visible;
        Notice.Text = "Selecione um resultado, escolha Gratuito ou VIP e clique em Verificar e vincular.";
    });

    private void UseRecentChannel(object sender, SelectionChangedEventArgs e)
    {
        if (RecentChannels.SelectedItem is RecentChannel channel)
            ChatInput.Text = channel.Id.ToString(CultureInfo.InvariantCulture);
    }

    private IReadOnlyList<LinkedChannel> VipChannels() => State.Channels
        .Where(c => c.Role == ChannelRole.Vip && c.PublisherId == State.PublisherId)
        .OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private LinkedChannel? FindVip(long? id) => VipChannels().FirstOrDefault(c => c.Id == id);

    private async void ConfigureListedVip(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (ChannelList.SelectedItem is not LinkedChannel listed || FindVip(listed.Id) is not { } channel)
            throw new ArgumentException("Selecione um destino VIP vinculado ao bot atual.");
        if (ConfigureVip(this, channel))
            Notice.Text = "Acesso salvo para este canal VIP. Nenhuma postagem foi feita.";
    });

    private bool ConfigureVip(Window owner, LinkedChannel channel)
    {
        if (_halted)
            throw new InvalidOperationException("O perfil está bloqueado para gravação. Reabra o aplicativo.");
        if (FindVip(channel.Id) is not { } current)
            throw new InvalidOperationException("O canal VIP não está mais vinculado ao bot atual.");
        var dialog = new VipAccessWindow(current, State.PublisherName) { Owner = owner };
        if (dialog.ShowDialog() != true)
            return false;
        var index = State.Channels.IndexOf(current);
        State.Channels[index] = current with { VipBotAccess = dialog.Result };
        Save();
        RefreshLists();
        UpdatePreview();
        return true;
    }

    private async void RemoveChannel(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (ChannelList.SelectedItem is not LinkedChannel channel)
            throw new ArgumentException("Selecione um destino para remover.");
        if (State.Jobs.Any(x => x.DestinationId == channel.Id && x.Status is not (PostStatus.Sent or PostStatus.Cancelled)))
            throw new ArgumentException("Resolva os itens pendentes deste canal antes de remover o vínculo.");
        if (!Confirm($"Remover o vínculo com {channel.Display}? Isso não altera o Telegram."))
            return;
        State.Channels.Remove(channel);
        Save();
        RefreshLists();
        Notice.Text = "Vínculo removido deste aplicativo.";
    });

    private async void ChooseFree(object sender, RoutedEventArgs e) => await Command(() => PickFolder(ChannelRole.Free));
    private async void ChooseVip(object sender, RoutedEventArgs e) => await Command(() => PickFolder(ChannelRole.Vip));
    private void PickFolder(ChannelRole role)
    {
        if (State.Jobs.Any(x => x.Role == role && x.Status is not (PostStatus.Sent or PostStatus.Cancelled)))
            throw new ArgumentException("Resolva os itens pendentes desse tipo antes de mudar a pasta.");
        var dialog = new OpenFolderDialog { Title = role == ChannelRole.Free ? "Pasta de prévias" : "Pasta de aulas completas" };
        if (dialog.ShowDialog(this) != true)
            return;
        var folder = Path.GetFullPath(dialog.FolderName);
        QueueRules.ValidateFolder(folder, State.Folder(role == ChannelRole.Free ? ChannelRole.Vip : ChannelRole.Free));
        if (role == ChannelRole.Free)
            State.FreeFolder = folder;
        else
            State.VipFolder = folder;
        Save();
        ClearEditorMedia();
        RefreshLists();
        UpdatePreview();
        Notice.Text = "Pasta selecionada. Abra o Editor para escolher os MP4.";
    }

    private async void AddVideos(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (ChannelPicker.SelectedItem is not LinkedChannel channel)
            throw new ArgumentException("Selecione um destino no Editor primeiro.");
        var folder = State.Folder(channel.Role);
        if (!Directory.Exists(folder))
            throw new ArgumentException("Selecione primeiro a pasta correspondente em Biblioteca.");
        var dialog = new OpenFileDialog { InitialDirectory = folder, Filter = "Vídeos MP4|*.mp4",
            Title = $"Selecione os vídeos para {channel.Display}", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;
        foreach (var path in dialog.FileNames)
            QueueRules.ValidateMedia(path, folder, State.Mode);
        foreach (var path in dialog.FileNames)
            if (!MediaList.Items.Cast<string>().Contains(path, StringComparer.OrdinalIgnoreCase))
                MediaList.Items.Add(path);
        UpdatePreview();
        Notice.Text = "Vídeos adicionados ao editor. Nenhuma postagem foi feita.";
    });

    private async void PrepareCuts(object sender, RoutedEventArgs e) => await PrepareCutsAsync(null);

    private Task PrepareCutsAsync(string? source) => Command(() =>
    {
        if (!Directory.Exists(State.VipFolder))
            throw new ArgumentException("Em Biblioteca, selecione primeiro a pasta de aulas completas.");
        var ffmpeg = WatermarkRenderer.FindExecutable() ??
            throw new InvalidOperationException("FFmpeg não encontrado no PATH deste computador.");
        var draftRoot = Path.Combine(_profile, "cortes-rascunho", Guid.NewGuid().ToString("N"));
        var dialog = new PreviewCutsWindow(State.VipFolder, draftRoot, ffmpeg, source, PickPreset) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedClips.Count == 0)
        {
            Notice.Text = "Nenhum corte foi importado ou enfileirado.";
            return;
        }

        var free = ChannelPicker.SelectedItem as LinkedChannel;
        if (free is not { Role: ChannelRole.Free })
        {
            var candidates = State.Channels.Where(x => x.Role == ChannelRole.Free).ToArray();
            if (candidates.Length != 1)
                throw new ArgumentException("Selecione o canal gratuito no Editor antes de transferir os cortes.");
            free = candidates[0];
        }
        if (MediaList.Items.Count > 0 && !Confirm("Substituir somente os vídeos ainda no Editor pelos cortes selecionados? A fila não será alterada."))
            return;

        var folder = State.FreeFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            var picker = new OpenFolderDialog { Title = "Escolha uma pasta separada para prévias do canal gratuito" };
            if (picker.ShowDialog(this) != true)
            {
                Notice.Text = "Nenhuma pasta foi escolhida. Os cortes não foram importados nem publicados.";
                return;
            }
            folder = Path.GetFullPath(picker.FolderName);
            QueueRules.ValidateFolder(folder, State.VipFolder);
        }
        QueueRules.ValidateFolder(folder, State.VipFolder);
        foreach (var clip in dialog.SelectedClips)
            QueueRules.ValidateMedia(clip.Path, dialog.DraftRoot, State.Mode);
        var outputDir = Path.Combine(folder, "Cortes do Telegram");
        Directory.CreateDirectory(outputDir);
        QueueRules.ValidateFolder(outputDir, State.VipFolder);
        var outputs = new List<string>();
        try
        {
            foreach (var clip in dialog.SelectedClips)
            {
                var output = Path.Combine(outputDir, $"previa-{outputs.Count + 1:00}-{Guid.NewGuid():N}.mp4");
                File.Copy(clip.Path, output, overwrite: false);
                outputs.Add(output);
                QueueRules.ValidateMedia(output, folder, State.Mode);
            }
            if (!QueueRules.SamePath(State.FreeFolder, folder))
            {
                State.FreeFolder = folder;
                Save();
                RefreshLists();
            }
        }
        catch
        {
            if (!_halted)
                foreach (var output in outputs)
                    try { File.Delete(output); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
        ChannelPicker.SelectedItem = free;
        ClearEditorMedia();
        for (var i = 0; i < outputs.Count; i++)
        {
            MediaList.Items.Add(outputs[i]);
            if (dialog.SelectedClips[i].Preset is { } preset)
                _clipPresets[outputs[i]] = preset;
        }
        MediaList.SelectedIndex = 0;
        Streamable.IsChecked = true;
        ShowPage(1);
        UpdatePreview();
        Notice.Text = $"{outputs.Count} corte(s) no Editor de {free.Display}. Revise a legenda e o link VIP; nada foi enfileirado ou publicado.";
    });

    private async void LoadFolder(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (ChannelPicker.SelectedItem is not LinkedChannel channel)
            throw new ArgumentException("Selecione um destino no Editor primeiro.");
        var folder = State.Folder(channel.Role);
        if (!Directory.Exists(folder))
            throw new ArgumentException("Selecione primeiro a pasta correspondente em Biblioteca.");
        var mode = State.Mode;
        var candidates = await Task.Run(() => Directory.EnumerateFiles(folder, "*.mp4", SearchOption.TopDirectoryOnly)
            .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)
            .Select(path =>
            {
                try { QueueRules.ValidateMedia(path, folder, mode); return (Path: path, Valid: true); }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                { return (Path: path, Valid: false); }
            }).ToArray());
        int added = 0;
        foreach (var item in candidates.Where(x => x.Valid))
        {
            if (MediaList.Items.Cast<string>().Contains(item.Path, StringComparer.OrdinalIgnoreCase))
                continue;
            MediaList.Items.Add(item.Path);
            added++;
        }
        UpdatePreview();
        Notice.Text = $"{added} vídeo(s) adicionado(s) ao editor, {candidates.Count(x => !x.Valid)} ignorado(s) por tamanho ou acesso. Confira a ordem antes de aprovar.";
    });

    private async void MoveUp(object sender, RoutedEventArgs e) => await Command(() => MoveFile(-1));
    private async void MoveDown(object sender, RoutedEventArgs e) => await Command(() => MoveFile(1));
    private void MoveFile(int step)
    {
        var from = MediaList.SelectedIndex;
        var to = from + step;
        if (from < 0 || to < 0 || to >= MediaList.Items.Count)
            return;
        var file = MediaList.Items[from];
        MediaList.Items.RemoveAt(from);
        MediaList.Items.Insert(to, file);
        MediaList.SelectedIndex = to;
        UpdatePreview();
    }
    private async void RemoveVideo(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (MediaList.SelectedItem is string path)
        {
            _clipPresets.Remove(path);
            MediaList.Items.Remove(path);
        }
        UpdatePreview();
    });

    private void ClearEditorMedia()
    {
        _clipPresets.Clear();
        MediaList.Items.Clear();
    }

    private void EditorChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        if (ReferenceEquals(sender, ChannelPicker) && ChannelPicker.SelectedItem is LinkedChannel current)
        {
            if (_editorChannel != current.Id)
            {
                ClearEditorMedia();
                _editorChannel = current.Id;
            }
        }
        UpdatePreview();
        UpdateWatermark();
    }

    private WatermarkSettings ReadWatermark() => new(WatermarkTextInput.Text.Trim(),
        (WatermarkPosition)Math.Max(0, WatermarkPositionInput.SelectedIndex));

    private void WatermarkChanged(object sender, RoutedEventArgs e)
    {
        if (_ready)
            UpdateWatermark();
    }

    private void UpdateWatermark()
    {
        var vip = ChannelPicker.SelectedItem is LinkedChannel { Role: ChannelRole.Vip };
        if (!vip && ApplyWatermark.IsChecked == true)
            ApplyWatermark.IsChecked = false;
        ApplyWatermark.IsEnabled = vip;

        var options = ReadWatermark();
        MarkSampleText.Text = options.Text.Length == 0 ? "Seu texto" : options.Text;
        (MarkSample.HorizontalAlignment, MarkSample.VerticalAlignment) = options.Position switch
        {
            WatermarkPosition.BottomLeft => (HorizontalAlignment.Left, VerticalAlignment.Bottom),
            WatermarkPosition.TopRight => (HorizontalAlignment.Right, VerticalAlignment.Top),
            WatermarkPosition.TopLeft => (HorizontalAlignment.Left, VerticalAlignment.Top),
            WatermarkPosition.Center => (HorizontalAlignment.Center, VerticalAlignment.Center),
            _ => (HorizontalAlignment.Right, VerticalAlignment.Bottom)
        };
    }

    private async void SaveWatermark(object sender, RoutedEventArgs e) => await Command(() =>
    {
        var options = ReadWatermark();
        if (options.Text.Length > 0)
            options.Validate();
        State.WatermarkText = options.Text;
        State.WatermarkPosition = options.Position;
        Save();
        Notice.Text = "Texto e posição salvos. A marca só é aplicada se você marcar a caixa em uma sequência VIP.";
    });

    private void CancelPreparation(object sender, RoutedEventArgs e)
    {
        CancelPreparationButton.IsEnabled = false;
        _preparation?.Cancel();
        Notice.Text = "Cancelando o preparo local…";
    }

    private static string RenderCaption(string template, string path, int position, bool html)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return template.Replace("{aula}", html ? System.Net.WebUtility.HtmlEncode(name) : name, StringComparison.Ordinal)
            .Replace("{ordem}", position.ToString("00", CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private void UpdatePreview()
    {
        PreviewTarget.Text = (ChannelPicker.SelectedItem as LinkedChannel)?.Display ?? "Escolha um destino";
        var index = Math.Max(0, MediaList.SelectedIndex);
        var file = MediaList.Items.Count == 0 ? null : (string)MediaList.Items[index];
        var clippreset = FindClipPreset(file);
        var template = clippreset ?? ReadEditorPreset();
        var role = (ChannelPicker.SelectedItem as LinkedChannel)?.Role;
        var access = ResolveAccess(template, role);
        var expanded = file is null ? template.Caption : RenderCaption(template.Caption, file, index + 1, template.Html);
        PreviewVideo.Text = file is null ? "Nenhum vídeo selecionado" : Path.GetFileName(file);
        PreviewPreset.Text = clippreset is null ? "Legenda base" : $"Modelo deste clipe: {clippreset.Name}";
        PreviewCaption.Text = string.IsNullOrWhiteSpace(expanded) && string.IsNullOrWhiteSpace(access.Label)
            ? "Sem legenda" : expanded;
        var modelVip = FindVip(_editorVipChannelId);
        ManualEditorLinks.Visibility = _editorVipChannelId.HasValue ? Visibility.Collapsed : Visibility.Visible;
        EditorVipMode.Visibility = _editorVipChannelId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        EditorVipMode.Text = modelVip is null ? "Canal VIP do modelo não está mais vinculado."
            : $"Acesso nas prévias: {modelVip.Title}";
        if (template.VipChannelId.HasValue && role == ChannelRole.Free && access.Link.Length == 0)
            PreviewPreset.Text += " · acesso VIP ainda não configurado";
        PreviewHyperlink.Text = access.Label.Trim();
        PreviewHyperlink.Visibility = PreviewHyperlink.Text.Length > 0 && access.Url.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewCta.Visibility = role == ChannelRole.Free && !access.HideButton && access.Link.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        ClipPresetButton.IsEnabled = MediaList.SelectedItem is string;
        ClearClipPresetButton.IsEnabled = MediaList.SelectedItem is string && clippreset is not null;
    }

    private MessageTemplate? FindClipPreset(string? path) =>
        path is not null && _clipPresets.TryGetValue(path, out var template) ? template : null;

    private string EffectiveVipLink(MessageTemplate template) =>
        string.IsNullOrWhiteSpace(template.AccessLink) ? AccessLink.Text.Trim() : template.AccessLink.Trim();

    private (string Link, string Label, string Url, bool HideButton) ResolveAccess(
        MessageTemplate template, ChannelRole? role)
    {
        if (role != ChannelRole.Vip && template.VipChannelId is { } id)
        {
            var link = VipAccess.Resolve(FindVip(id)) ?? "";
            var presentation = VipAccess.Presentation(template.VipStyle, link);
            return (link, presentation.Label, presentation.Url, !presentation.Button);
        }
        return (role == ChannelRole.Free ? EffectiveVipLink(template) : "",
            template.HyperlinkLabel ?? "", template.HyperlinkUrl ?? "", false);
    }

    private MessageTemplate ReadEditorPreset() => new(TemplateName.Text.Trim(), Caption.Text.Trim(),
        Markup.IsChecked == true, _editorVipChannelId.HasValue ? "" : AccessLink.Text.Trim(),
        _editorVipChannelId.HasValue ? "" : CaptionLinkLabel.Text.Trim(),
        _editorVipChannelId.HasValue ? "" : CaptionLinkUrl.Text.Trim(), _editorVipChannelId, _editorVipStyle);

    private MessageTemplate? PickPreset(Window owner, MessageTemplate? initial)
    {
        var dialog = new PresetPickerWindow(() => State.Templates.ToArray(), SavePreset, initial, VipChannels, ConfigureVip) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.SelectedPreset : null;
    }

    private async void ChooseEditorPreset(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (PickPreset(this, _editorVipChannelId.HasValue ? ReadEditorPreset() : null) is { } preset)
            ApplyPresetToEditor(preset);
    });

    private async void ChooseEditorClipPreset(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (MediaList.SelectedItem is string path && PickPreset(this, FindClipPreset(path)) is { } preset)
        {
            _clipPresets[path] = preset;
            UpdatePreview();
        }
    });

    private async void ClearEditorClipPreset(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (MediaList.SelectedItem is string path)
            _clipPresets.Remove(path);
        UpdatePreview();
    });

    private async void ImportCaption(object sender, RoutedEventArgs e) => await Command(() =>
    {
        var dialog = new OpenFileDialog { Filter = "Legenda UTF-8|*.txt", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;
        if (new FileInfo(dialog.FileName).Length > 65_536)
            throw new ArgumentException("A legenda selecionada está grande demais.");
        Caption.Text = File.ReadAllText(dialog.FileName, new UTF8Encoding(false, true));
        Notice.Text = "Legenda importada. Revise o texto no editor antes de aprovar.";
    });

    private async void SaveTemplate(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (SavePreset(this, ReadEditorPreset()))
            Notice.Text = "Modelo salvo. Reutilize na tela Modelos.";
    });

    private bool SavePreset(Window owner, MessageTemplate preset)
    {
        if (_halted)
            throw new InvalidOperationException("O perfil está bloqueado para gravação. Reabra o aplicativo.");
        var name = preset.Name;
        if (name.Length is < 1 or > 100 || (preset.Caption.Length == 0 &&
            string.IsNullOrWhiteSpace(preset.AccessLink) && string.IsNullOrWhiteSpace(preset.HyperlinkLabel) && !preset.VipChannelId.HasValue))
            throw new ArgumentException("Informe um nome e escreva a legenda, o hiperlink ou o botão VIP.");
        var access = ResolveAccess(preset, ChannelRole.Free);
        CaptionPresets.Compose(preset.Caption, preset.Html, access.Label, access.Url);
        if (preset.VipChannelId.HasValue)
            VipAccess.ValidatePostLink(access.Link);
        else if (!string.IsNullOrWhiteSpace(preset.AccessLink))
            VipAccess.ValidatePostLink(preset.AccessLink);
        if (State.Templates.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) &&
            MessageBox.Show(owner, $"Substituir o modelo {name}?", Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        State.Templates.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        State.Templates.Add(preset);
        Save();
        TemplateList.ItemsSource = State.Templates.ToArray();
        return true;
    }

    private async void ApplyTemplate(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (TemplateList.SelectedItem is not MessageTemplate template)
            throw new ArgumentException("Selecione um modelo primeiro.");
        ApplyPresetToEditor(template);
    });

    private void ApplyPresetToEditor(MessageTemplate template)
    {
        _editorVipChannelId = template.VipChannelId;
        _editorVipStyle = template.VipStyle;
        Caption.Text = template.Caption;
        Markup.IsChecked = template.Html;
        if (!string.IsNullOrWhiteSpace(template.AccessLink))
            AccessLink.Text = template.AccessLink;
        CaptionLinkLabel.Text = template.HyperlinkLabel ?? "";
        CaptionLinkUrl.Text = template.HyperlinkUrl ?? "";
        TemplateName.Text = template.Name;
        UpdatePreview();
        ShowPage(1);
        Notice.Text = "Modelo aplicado à legenda base do Editor. Nada foi publicado.";
    }

    private async void RemoveTemplate(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (TemplateList.SelectedItem is not MessageTemplate template)
            throw new ArgumentException("Selecione um modelo primeiro.");
        if (!Confirm($"Remover o modelo {template.Name}?"))
            return;
        State.Templates.Remove(template);
        Save();
        RefreshLists();
        Notice.Text = "Modelo removido.";
    });

    private async void Enqueue(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (ChannelPicker.SelectedItem is not LinkedChannel channel || MediaList.Items.Count == 0)
            throw new ArgumentException("Selecione um destino e adicione ao menos um vídeo.");
        if (!int.TryParse(Gap.Text, out int gap) || gap is < 1 or > 10080)
            throw new ArgumentException("Use um intervalo entre 1 minuto e 7 dias (10080 minutos).");
        var folder = State.Folder(channel.Role);
        var due = DateTimeOffset.UtcNow;
        if (Schedule.Text.Trim().Length > 0 &&
            !DateTimeOffset.TryParseExact(Schedule.Text.Trim(), "dd/MM/yyyy HH:mm",
                CultureInfo.GetCultureInfo("pt-BR"), DateTimeStyles.AssumeLocal, out due))
            throw new ArgumentException("Use a agenda no formato dd/mm/aaaa hh:mm, ou deixe em branco.");
        var list = MediaList.Items.Cast<string>().ToArray();
        var defaultPreset = ReadEditorPreset();
        var contents = list.Select((path, index) =>
        {
            var preset = FindClipPreset(path) ?? defaultPreset;
            try
            {
                var access = ResolveAccess(preset, channel.Role);
                if (channel.Role == ChannelRole.Free)
                    VipAccess.ValidatePostLink(access.Link);
                var expanded = RenderCaption(preset.Caption, path, index + 1, preset.Html);
                var caption = CaptionPresets.Compose(expanded, preset.Html, access.Label, access.Url);
                return (Caption: caption, access.Link, access.HideButton);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"Vídeo {index + 1}: {ex.Message}", ex);
            }
        }).ToArray();
        WatermarkSettings? mark = ApplyWatermark.IsChecked == true && channel.Role == ChannelRole.Vip ? ReadWatermark() : null;
        mark?.Validate();
        var ffmpeg = mark is null ? null : WatermarkRenderer.FindExecutable() ??
            throw new InvalidOperationException("FFmpeg não encontrado no PATH. Desmarque a opção ou instale o FFmpeg para aplicar a marca.");
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        var markSummary = mark is null ? "" : " Será gerada uma cópia com marca-d’água; os originais não serão modificados.";
        if (!Confirm($"Enfileirar {list.Length} vídeo(s) para {channel.Display}, um por vez, com intervalo de {gap} min?{markSummary} O envio só começa quando você ativa a fila."))
            return;
        Notice.Text = "Conferindo os arquivos e preparando a sequência…";
        var batch = new List<PostJob>();
        var generated = new List<string>();
        var committed = false;
        using var prepare = new CancellationTokenSource();
        _preparation = prepare;
        CancelPreparationButton.IsEnabled = true;
        CancelPreparationButton.Visibility = Visibility.Visible;
        try
        {
            foreach (var path in list)
            {
                QueueRules.ValidateMedia(path, folder, State.Mode);
                var content = contents[batch.Count];
                var hash = await QueueRules.FingerprintAsync(path, prepare.Token);
                if (batch.Any(x => x.Hash == hash) ||
                    State.Jobs.Any(x => x.DestinationId == channel.Id && x.Hash == hash && x.Status != PostStatus.Cancelled))
                    throw new ArgumentException("Há conteúdo repetido nessa sequência ou no histórico desse destino.");
                var jobId = Guid.NewGuid();
                PreparedVideo? output = null;
                if (mark is not null && ffmpeg is not null)
                {
                    Notice.Text = $"Gerando a cópia marcada {batch.Count + 1} de {list.Length}. Nenhuma publicação foi iniciada.";
                    output = await WatermarkRenderer.RenderAsync(ffmpeg, font, path, hash,
                        PreparedRoot, jobId, mark, State.Mode, prepare.Token);
                    generated.Add(output.Path);
                }
                batch.Add(new PostJob
                {
                    Id = jobId, Path = path, Hash = hash, Folder = folder, PublisherId = channel.PublisherId,
                    PreparedPath = output?.Path, PreparedHash = output?.Hash,
                    DestinationId = channel.Id, Destination = channel.Display, Role = channel.Role,
                    Caption = content.Caption.Text, AccessLink = content.Link, Html = content.Caption.Html,
                    HideAccessButton = content.HideButton,
                    Streamable = output is not null || Streamable.IsChecked == true,
                    GapMinutes = gap, ScheduledAt = due,
                    Note = output is not null ? "Cópia MP4 com marca-d’água preparada para o VIP." : ""
                });
            }
            prepare.Token.ThrowIfCancellationRequested();
            if (mark is not null)
            {
                State.WatermarkText = mark.Text;
                State.WatermarkPosition = mark.Position;
            }
            State.Jobs.AddRange(batch);
            Save();
            committed = true;
            ApplyWatermark.IsChecked = false;
            ClearEditorMedia();
            UpdatePreview();
            ShowPage(0);
            Notice.Text = "Sequência salva. Confira o destino e ative a fila apenas quando quiser publicar.";
        }
        catch (OperationCanceledException) when (prepare.IsCancellationRequested)
        {
            Notice.Text = "Preparo cancelado. Nenhum item novo foi enfileirado ou publicado.";
        }
        finally
        {
            if (!committed && !_halted)
                foreach (var output in generated)
                    WatermarkRenderer.DeleteUnqueued(PreparedRoot, output);
            _preparation = null;
            CancelPreparationButton.Visibility = Visibility.Collapsed;
        }
    });

    private async void StartQueue(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (QueueRules.Head(State) is not { Status: PostStatus.Pending } job)
            throw new ArgumentException("Resolva a pendência no primeiro item da fila.");
        using var client = CreateTransport();
        if (!Confirm($"Ativar publicações reais? Próximo destino: {job.Destination}. O app ficará enviando uma aula por vez até pausar."))
            return;
        Notice.Text = "Verificando a identidade do bot antes de ativar…";
        var publisher = await client.GetPublisherAsync();
        if (publisher.Id != State.PublisherId)
            throw new InvalidOperationException("A credencial não corresponde ao bot salvo.");
        _enabled = true;
        Notice.Text = "Fila ativa. Mantenha o aplicativo aberto e o PC ligado.";
    }, protectEditor: false);

    private void PauseQueue(object sender, RoutedEventArgs e)
    {
        _enabled = false;
        Notice.Text = _sending ? "Pausa solicitada. O vídeo atual pode terminar; nenhum outro será iniciado." : "Fila pausada.";
        UpdateQueueStatus();
    }

    private async void RetryJob(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (JobsGrid.SelectedItem is not PostJob { Status: PostStatus.Failed } job)
            return;
        job.Status = PostStatus.Pending;
        job.Note = "Recolocada na fila; o horário mínimo continua valendo.";
        Save();
        Notice.Text = "Item recolocado. Ative a fila quando estiver pronto.";
    });

    private async void CancelJob(object sender, RoutedEventArgs e) => await Command(() =>
    {
        if (JobsGrid.SelectedItem is not PostJob job ||
            job.Status is not (PostStatus.Pending or PostStatus.Failed or PostStatus.Uncertain))
            return;
        var uncertain = job.Status == PostStatus.Uncertain;
        if (!Confirm(uncertain
                ? "Você conferiu o canal? Cancelar não apaga eventual post já publicado. Se a entrega não ocorreu, você pode criar uma nova sequência depois."
                : "Cancelar este item localmente? A mensagem não será enviada."))
            return;
        job.Status = PostStatus.Cancelled;
        job.Note = uncertain ? "Envio incerto arquivado após revisão manual." : "Cancelada manualmente.";
        Save();
        Notice.Text = "Item cancelado nesta fila.";
    });

    private async Task TickAsync()
    {
        if (!_enabled || _sending || _busy || _halted)
            return;
        var head = QueueRules.Head(State);
        if (head is null || head.Status != PostStatus.Pending)
        {
            _enabled = false;
            UpdateQueueStatus();
            return;
        }
        if (QueueRules.Next(State, DateTimeOffset.UtcNow) is not PostJob job)
            return;
        _sending = true;
        UploadBar.Value = 0;
        UpdateQueueStatus();
        try
        {
            var channel = QueueRules.VerifyJob(State, job, PreparedRoot);
            using var client = CreateTransport();
            var publisher = await client.GetPublisherAsync();
            if (publisher.Id != job.PublisherId)
                throw new InvalidOperationException("O bot atual não é o usado para aprovar esta publicação.");
            var actual = await client.VerifyDestinationAsync(channel.Id.ToString(CultureInfo.InvariantCulture), channel.Role, publisher);
            if (actual.Id != job.DestinationId)
                throw new InvalidOperationException("O destino retornado não corresponde ao destino vinculado.");
            if (!_enabled)
                return;
            QueueRules.VerifyJob(State, job, PreparedRoot);
            job.Status = PostStatus.Sending;
            job.Note = "Conferindo os bytes aprovados e enviando ao Telegram.";
            Save();
            RefreshQueue();
            var progress = new Progress<UploadProgress>(x =>
            {
                UploadBar.Value = x.TotalBytes > 0 ? 100.0 * x.BytesWritten / x.TotalBytes : 0;
                if (x.BytesWritten == x.TotalBytes && _sending)
                    QueueHeadline.Text = "Aguardando confirmação do Telegram";
            });
            var id = await client.SendVideoAsync(job.DestinationId, job.PreparedPath ?? job.Path,
                job.Caption, job.Html, job.Streamable, progress,
                approvedHash: job.PreparedHash ?? job.Hash, accessBotLink: job.HideAccessButton ? "" : job.AccessLink);
            QueueRules.Confirm(State, job, id, DateTimeOffset.UtcNow);
            Save();
            Notice.Text = $"Publicação confirmada em {job.Destination}. O intervalo será respeitado.";
        }
        catch (Exception e)
        {
            _enabled = false;
            if (!_halted)
            {
                var known = e is ApiRejection or ArgumentException or FileNotFoundException or DirectoryNotFoundException;
                var uncertain = e is UncertainDelivery || (job.Status == PostStatus.Sending && !known);
                job.Status = uncertain ? PostStatus.Uncertain : PostStatus.Failed;
                job.Note = uncertain ? "Confira no canal antes de cancelar ou preparar um novo envio." : SafeError(e);
                if (e is ApiRejection { RetryAfter: TimeSpan retry })
                {
                    job.NotBefore = DateTimeOffset.UtcNow.Add(retry);
                    job.Note += $" Tente após {job.NotBefore.Value.ToLocalTime():dd/MM HH:mm:ss}.";
                }
                try { Save(); } catch (InvalidOperationException) { }
            }
            Notice.Text = _halted ? "Falha ao gravar a fila. Feche e confira o histórico antes de retomar." :
                "Fila pausada: " + job.Note;
        }
        finally
        {
            _sending = false;
            RefreshQueue();
        }
    }

    private bool Confirm(string text) =>
        MessageBox.Show(this, text, "Telegram Auto Poster V2", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_sending || _busy)
        {
            _enabled = false;
            e.Cancel = true;
            Notice.Text = "Aguarde a operação atual terminar antes de fechar. A fila foi pausada.";
            UpdateQueueStatus();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _store?.Dispose();
        base.OnClosed(e);
    }
}
