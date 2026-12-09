using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TelegramPoster.Core;

namespace TelegramPoster.Desktop;

public partial class PreviewCutsWindow : Window
{
    private readonly string _vipFolder;
    private readonly string _ffmpeg;
    private readonly string? _initialSource;
    private readonly Func<Window, MessageTemplate?, MessageTemplate?> _pickPreset;
    private MessageTemplate? _batchPreset;
    private readonly ObservableCollection<Draft> _clips = [];
    private readonly Queue<RenderRequest> _jobs = [];
    private readonly ClipMarkers _marks = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private string? _source;
    private double _duration;
    private bool _sourceReady;
    private bool _loading;
    private bool _playing;
    private bool _syncSlider;
    private int _clipNumber;
    private CancellationTokenSource? _activeRender;
    private RenderRequest? _current;

    internal string DraftRoot { get; }
    internal sealed record ChosenClip(string Path, MessageTemplate? Preset);
    internal IReadOnlyList<ChosenClip> SelectedClips { get; private set; } = [];
    private sealed record RenderRequest(string Source, PreviewRange Range, int Number);
    private sealed class Draft(string path, string display) : INotifyPropertyChanged
    {
        private MessageTemplate? _preset;
        public string Path { get; } = path;
        public string Display { get; } = display;
        public bool Chosen { get; set; }
        public bool HasPreset => _preset is not null;
        public string CaptionLabel => _preset?.Name ?? "Usa a legenda padrão";
        public event PropertyChangedEventHandler? PropertyChanged;
        public MessageTemplate? Preset
        {
            get => _preset;
            set
            {
                _preset = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CaptionLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPreset)));
            }
        }
    }

    internal PreviewCutsWindow(string vipFolder, string draftRoot, string ffmpeg, string? initialSource,
        Func<Window, MessageTemplate?, MessageTemplate?> pickPreset)
    {
        _vipFolder = vipFolder;
        _ffmpeg = ffmpeg;
        _initialSource = initialSource;
        _pickPreset = pickPreset;
        DraftRoot = draftRoot;
        InitializeComponent();
        DraftList.ItemsSource = _clips;
        _clock.Tick += (_, _) => UpdatePlayhead();
        Loaded += InitialLoad;
    }

    private async void InitialLoad(object sender, RoutedEventArgs args)
    {
        Loaded -= InitialLoad;
        _clock.Start();
        if (!string.IsNullOrWhiteSpace(_initialSource))
            await SetSource(_initialSource);
    }

    private async void PickSource(object sender, RoutedEventArgs e)
    {
        if (_loading || _activeRender is not null)
            return;
        var open = new OpenFileDialog { Title = "Abrir aula completa", InitialDirectory = _vipFolder,
            Filter = "Vídeo MP4|*.mp4", CheckFileExists = true };
        if (open.ShowDialog(this) != true)
            return;
        if (_clips.Count > 0 && MessageBox.Show(this, "Abrir outra aula? Os cortes atuais saem desta lista. Os arquivos locais não serão apagados.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await SetSource(open.FileName);
    }

    private async Task SetSource(string path)
    {
        if (_loading)
            return;
        _loading = true;
        UpdateControls();
        try
        {
            QueueRules.ValidateMedia(path, _vipFolder, TelegramApiMode.Local);
            CutStatus.Text = "Lendo a aula completa…";
            var duration = await PreviewCuts.DurationAsync(_ffmpeg, path);
            SourcePlayer.Close();
            _sourceReady = _playing = false;
            _source = path;
            _duration = duration;
            _marks.Clear();
            _clips.Clear();
            _clipNumber = 0;
            _syncSlider = true;
            Timeline.Maximum = Math.Max(1, _duration);
            Timeline.Value = 0;
            _syncSlider = false;
            SourceTitle.Text = Path.GetFileName(path);
            SourceInfo.Text = $"{PreviewCuts.FormatTime(_duration)} · arquivo original, somente leitura";
            PlayerHint.Text = "Clique em Reproduzir para assistir à aula.";
            PlayerHint.Visibility = Visibility.Visible;
            SourcePlayer.Source = new Uri(path, UriKind.Absolute);
            SourcePlayer.Pause();
            UpdatePlayhead();
            CutStatus.Text = "Reproduza, marque início e fim, e gere o clipe sem interromper o vídeo.";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or
            UnauthorizedAccessException or Win32Exception)
        {
            CutStatus.Text = Describe(error);
        }
        finally
        {
            _loading = false;
            UpdateControls();
        }
    }

    private void SourceOpened(object sender, RoutedEventArgs e)
    {
        _sourceReady = true;
        PlayerHint.Visibility = Visibility.Collapsed;
        UpdatePlayhead();
        UpdateControls();
    }

    private void SourceEnded(object sender, RoutedEventArgs e)
    {
        _playing = false;
        UpdatePlayhead();
        UpdateControls();
    }

    private void SourceFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _sourceReady = _playing = false;
        PlayerHint.Text = "O player do Windows não abriu o MP4.";
        PlayerHint.Visibility = Visibility.Visible;
        CutStatus.Text = "O vídeo não abriu no player integrado. Confira o formato do MP4 e o suporte de mídia do Windows.";
        UpdateControls();
    }

    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        if (_source is null || _loading)
            return;
        if (_playing)
            PauseSource();
        else
        {
            if (_sourceReady && CurrentTime() >= _duration - 0.15)
                Seek(0);
            _playing = true;
            SourcePlayer.Play();
        }
        UpdateControls();
    }

    private void PauseSource()
    {
        if (_sourceReady)
            SourcePlayer.Pause();
        _playing = false;
        UpdateControls();
    }

    private double CurrentTime() =>
        _sourceReady ? Math.Clamp(SourcePlayer.Position.TotalSeconds, 0, _duration) : 0;

    private void Seek(double value)
    {
        if (!_sourceReady)
            return;
        SourcePlayer.Position = TimeSpan.FromSeconds(Math.Clamp(value, 0, _duration));
        UpdatePlayhead();
    }

    private void TimelineMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_syncSlider && _sourceReady)
            Seek(e.NewValue);
    }
    private void SeekBackward(object sender, RoutedEventArgs e) => Seek(CurrentTime() - 5);
    private void SeekForward(object sender, RoutedEventArgs e) => Seek(CurrentTime() + 5);
    private void UpdatePlayhead()
    {
        var now = CurrentTime();
        _syncSlider = true;
        Timeline.Value = now;
        _syncSlider = false;
        Playhead.Text = $"{FineTime(now)} / {PreviewCuts.FormatTime(_duration)}";
    }

    private void MarkStart(object sender, RoutedEventArgs e)
    {
        if (!_sourceReady)
            return;
        _marks.MarkStart(CurrentTime());
        CutStatus.Text = "Início marcado. Continue assistindo e marque o fim no ponto desejado.";
        UpdateControls();
    }

    private void MarkEnd(object sender, RoutedEventArgs e)
    {
        if (!_sourceReady)
            return;
        try
        {
            _marks.MarkEnd(CurrentTime(), _duration);
            CutStatus.Text = "Intervalo pronto. Clique em Gerar clipe; o vídeo continuará no mesmo player.";
        }
        catch (ArgumentException error)
        {
            CutStatus.Text = error.Message;
        }
        UpdateControls();
    }

    private void Generate(object sender, RoutedEventArgs e)
    {
        try
        {
            var snapshot = _marks.Snapshot(_duration);
            QueueRenders([snapshot]);
            _marks.Clear();
            UpdateControls();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        { CutStatus.Text = error.Message; }
    }

    private void MakeSuggested(object sender, RoutedEventArgs e)
    {
        try { QueueRenders(PreviewCuts.Suggest(_duration)); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        { CutStatus.Text = error.Message; }
    }

    private void QueueRenders(IReadOnlyList<PreviewRange> ranges)
    {
        var source = _source ?? throw new InvalidOperationException("Selecione a aula completa primeiro.");
        if (_clips.Count + _jobs.Count + (_current is null ? 0 : 1) + ranges.Count > 20)
            throw new ArgumentException("Há 20 cortes nesta sessão. Leve os escolhidos ao Editor antes de gerar mais.");
        foreach (var range in ranges)
            range.Validate(_duration);
        foreach (var range in ranges)
            _jobs.Enqueue(new RenderRequest(source, range, ++_clipNumber));
        if (_activeRender is null)
            _ = DrainRenders();
        else
            CutStatus.Text = $"Clipe adicionado ao preparo local · {_jobs.Count} aguardando. Continue marcando no vídeo.";
    }

    // No player methods here. Each job owns a snapshot captured at click time.
    private async Task DrainRenders()
    {
        using var cancel = new CancellationTokenSource();
        _activeRender = cancel;
        var made = 0;
        var failures = 0;
        string? lastError = null;
        try
        {
            while (!cancel.IsCancellationRequested && _jobs.TryDequeue(out var request))
            {
                _current = request;
                UpdateControls();
                var range = request.Range;
                var timing = $"{FineTime(range.Start)}–{FineTime(range.End)}";
                CutStatus.Text = $"Gerando clipe {request.Number:00} · {timing}. Você pode continuar assistindo e marcando.";
                try
                {
                    var path = await PreviewCuts.RenderAsync(_ffmpeg, request.Source, DraftRoot, range, cancel.Token);
                    _clips.Add(new Draft(path, $"Clipe {request.Number:00} · {timing}"));
                    made++;
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or
                    UnauthorizedAccessException or Win32Exception)
                {
                    failures++;
                    lastError = Describe(error);
                }
            }

            CutStatus.Text = cancel.IsCancellationRequested
                ? "Geração cancelada. Os clipes prontos continuam na lista; nada foi publicado."
                : failures > 0
                    ? $"{made} pronto(s), {failures} não gerado(s). {lastError}"
                    : $"{made} clipe(s) pronto(s). Continue marcando ou revise os clipes na lista.";
        }
        finally
        {
            _jobs.Clear();
            _current = null;
            _activeRender = null;
            UpdateControls();
        }
    }

    private void Abort(object sender, RoutedEventArgs e)
    {
        _activeRender?.Cancel();
        _jobs.Clear();
        UpdateControls();
        CutStatus.Text = "Cancelando as gerações; a reprodução não será interrompida.";
    }

    private void ReviewClip(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Draft clip })
            return;
        PauseSource();
        try { Process.Start(new ProcessStartInfo(clip.Path) { UseShellExecute = true }); }
        catch (Win32Exception) { CutStatus.Text = "Não encontrei um player do Windows associado ao MP4."; }
    }

    private void ChooseBatchPreset(object sender, RoutedEventArgs e)
    {
        if (_pickPreset(this, _batchPreset) is not { } preset)
            return;
        _batchPreset = preset;
        BatchPresetLabel.Text = $"Legenda padrão: {preset.Name}";
        ClearBatchPresetButton.IsEnabled = true;
    }

    private void ClearBatchPreset(object sender, RoutedEventArgs e)
    {
        _batchPreset = null;
        BatchPresetLabel.Text = "Sem legenda padrão nesta seleção";
        ClearBatchPresetButton.IsEnabled = false;
    }

    private void ChooseClipPreset(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Draft clip } && _pickPreset(this, clip.Preset ?? _batchPreset) is { } preset)
            clip.Preset = preset;
    }

    private void ClearClipPreset(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Draft clip })
            clip.Preset = null;
    }

    private void DraftChecked(object sender, RoutedEventArgs e)
    {
        if (CountLabel is not null)
            _ = Dispatcher.InvokeAsync(UpdateControls);
    }

    private void UpdateControls()
    {
        if (CountLabel is null)
            return;
        var rendering = _activeRender is not null;
        var cancelling = _activeRender?.IsCancellationRequested == true;
        var hasSlots = _clips.Count + _jobs.Count + (_current is null ? 0 : 1) < 20;
        var selected = _clips.Count(x => x.Chosen);
        SourceButton.IsEnabled = !_loading && !rendering;
        CloseButton.IsEnabled = !_loading && !rendering;
        PlayButton.IsEnabled = !_loading && _source is not null;
        PlayButton.Content = _playing ? "Pausar" : "Reproduzir";
        RewindButton.IsEnabled = ForwardButton.IsEnabled = Timeline.IsEnabled = _sourceReady && !_loading;
        MarkStartButton.IsEnabled = _sourceReady && !_loading;
        MarkEndButton.IsEnabled = MarkStartButton.IsEnabled && _marks.Start.HasValue;
        GenerateButton.IsEnabled = MarkStartButton.IsEnabled && _marks.Ready && hasSlots && !cancelling;
        SuggestButton.IsEnabled = !_loading && _source is not null && hasSlots && !cancelling;
        AbortButton.Visibility = rendering ? Visibility.Visible : Visibility.Collapsed;
        AbortButton.IsEnabled = rendering && !cancelling;
        UseButton.IsEnabled = !_loading && !rendering && selected > 0;
        CountLabel.Text = rendering
            ? $"{selected} selecionado(s) · {_jobs.Count} aguardando"
            : $"{selected} selecionado(s) · nada será enviado";
        var start = _marks.Start;
        var end = _marks.End;
        MarkReadout.Text = $"Início: {(start.HasValue ? FineTime(start.Value) : "—")}     " +
            $"Fim: {(end.HasValue ? FineTime(end.Value) : "—")}     " +
            $"Duração: {(start.HasValue && end.HasValue ? (end.Value - start.Value).ToString("0.0", CultureInfo.CurrentCulture) + " s" : "—")}";
    }

    private static string FineTime(double seconds)
    {
        var value = TimeSpan.FromSeconds(seconds);
        return value.ToString(seconds >= 3600 ? @"hh\:mm\:ss\.f" : @"mm\:ss\.f", CultureInfo.InvariantCulture);
    }

    private static string Describe(Exception error) =>
        error is ArgumentException or InvalidOperationException ? error.Message :
            "Não consegui acessar o vídeo ou iniciar o FFmpeg. Confira o arquivo e tente de novo.";

    private void UseSelected(object sender, RoutedEventArgs e)
    {
        if (_loading || _activeRender is not null)
            return;
        SelectedClips = _clips.Where(x => x.Chosen).Select(x => new ChosenClip(x.Path, x.Preset ?? _batchPreset)).ToArray();
        if (SelectedClips.Count > 0)
            DialogResult = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_loading || _activeRender is not null)
        {
            CutStatus.Text = "Aguarde ou cancele as gerações antes de fechar.";
            e.Cancel = true;
        }
        else
        {
            _clock.Stop();
            SourcePlayer.Close();
        }
        base.OnClosing(e);
    }
}
