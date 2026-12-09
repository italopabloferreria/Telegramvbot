using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace TelegramPoster.Desktop;

public partial class LocalApiWindow : Window
{
    private readonly LocalApiBootstrap _bootstrap;
    private bool _busy;
    internal LocalApiWindow(string profile)
    {
        InitializeComponent();
        _bootstrap = new LocalApiBootstrap(profile);
        ProvisionButton.Visibility = _bootstrap.HasInstaller ? Visibility.Visible : Visibility.Collapsed;
        if (_bootstrap.HasStoredCredentials)
            Status.Text = "Há credenciais salvas. Para reutilizá-las, deixe ambos os campos vazios. O token do bot não será alterado.";
        Loaded += (_, _) => ApiId.Focus();
    }

    internal bool Started { get; private set; }

    private async void Provision(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        _busy = true;
        ProvisionButton.IsEnabled = StartButton.IsEnabled = CloseButton.IsEnabled = false;
        Status.Text = "Preparando a distribuição e baixando componentes oficiais. Isso pode levar alguns minutos…";
        try
        {
            await _bootstrap.ProvisionAsync();
            Status.Text = "Servidor preparado. Agora informe o App api_id e o App api_hash e clique em Salvar e iniciar.";
        }
        catch (Exception error)
        {
            Status.Text = error is InvalidOperationException ? error.Message :
                "Não foi possível preparar o servidor. Abra o guia do WSL ou confira o instalador.";
        }
        finally
        {
            _busy = false;
            ProvisionButton.IsEnabled = StartButton.IsEnabled = CloseButton.IsEnabled = true;
        }
    }

    private void OpenWslGuide(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://learn.microsoft.com/windows/wsl/install") { UseShellExecute = true });
        }
        catch (Win32Exception) { Status.Text = "Abra learn.microsoft.com/windows/wsl/install no navegador."; }
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        if (_busy || Started)
            return;
        _busy = true;
        var id = ApiId.Text;
        var hash = ApiHash.Password;
        ApiHash.Clear();
        ProvisionButton.IsEnabled = StartButton.IsEnabled = ApiId.IsEnabled = ApiHash.IsEnabled = CloseButton.IsEnabled = false;
        Status.Text = "Iniciando o serviço local e verificando a porta 8081…";
        try
        {
            await _bootstrap.StartAsync(id, hash);
            Started = true;
            ApiId.Clear();
            Status.Text = "Servidor respondendo em 127.0.0.1:8081. Seu bot e a fila continuam no modo anterior; a migração ainda não foi feita.";
        }
        catch (Exception error)
        {
            Status.Text = error switch
            {
                ArgumentException or InvalidOperationException => error.Message,
                CryptographicException or IOException or UnauthorizedAccessException => "Não foi possível acessar as credenciais locais ou iniciar o serviço.",
                _ => "Não foi possível iniciar o serviço local. Nenhuma migração ou postagem foi solicitada."
            };
        }
        finally
        {
            _busy = false;
            CloseButton.IsEnabled = true;
            ProvisionButton.IsEnabled = StartButton.IsEnabled = ApiHash.IsEnabled = ApiId.IsEnabled = !Started;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_busy)
            e.Cancel = true;
        base.OnClosing(e);
    }
}
