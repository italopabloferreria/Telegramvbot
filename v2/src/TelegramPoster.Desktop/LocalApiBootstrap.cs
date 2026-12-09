using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelegramPoster.Desktop;

internal sealed class LocalApiBootstrap(string profile)
{
    internal const int Port = 8081;
    private static readonly byte[] Purpose = "TelegramAutoPosterV2:LocalApi:v1"u8.ToArray();
    private string SecretFile => Path.Combine(profile, "local-api.protected");
    internal bool HasStoredCredentials => File.Exists(SecretFile);

    internal static bool IsValid(string appId, string appHash) =>
        Regex.IsMatch(appId, @"\A[0-9]{1,10}\z", RegexOptions.CultureInvariant) &&
        int.TryParse(appId, out var id) && id > 0 &&
        Regex.IsMatch(appHash, @"\A[0-9a-fA-F]{32}\z", RegexOptions.CultureInvariant);

    private void Save(string id, string hash)
    {
        var clear = Encoding.UTF8.GetBytes($"{id}\n{hash}");
        Directory.CreateDirectory(profile);
        try
        {
            var cipher = ProtectedData.Protect(clear, Purpose, DataProtectionScope.CurrentUser);
            var temp = SecretFile + ".tmp";
            using (var write = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write.Write(cipher);
                write.Flush(flushToDisk: true);
            }
            File.Move(temp, SecretFile, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private (string Id, string Hash) Read()
    {
        var clear = ProtectedData.Unprotect(File.ReadAllBytes(SecretFile), Purpose, DataProtectionScope.CurrentUser);
        try
        {
            var values = Encoding.UTF8.GetString(clear).Split('\n');
            if (values.Length != 2 || !IsValid(values[0], values[1]))
                throw new InvalidDataException("O registro local não pôde ser lido.");
            return (values[0], values[1]);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private static string ProvisionScript => Path.Combine(AppContext.BaseDirectory, "local-api", "provision.ps1");
    internal bool HasInstaller => File.Exists(ProvisionScript);

    internal async Task ProvisionAsync()
    {
        if (!HasInstaller)
            throw new InvalidOperationException("Use o instalador OnlyPolemic para obter os arquivos do servidor local.");
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", ProvisionScript })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Não foi possível começar o preparo.");
        await process.WaitForExitAsync();
        switch (process.ExitCode)
        {
            case 0: return;
            case 30: throw new InvalidOperationException("O WSL 2 não está pronto. Abra o guia de instalação, habilite o WSL e reinicie o Windows.");
            case 31: throw new InvalidOperationException("Não consegui preparar a distribuição. Confira a internet e o WSL 2, depois tente novamente.");
            case 32: throw new InvalidOperationException("A imagem do servidor não foi validada. Reinstale com um pacote íntegro.");
            case 33: throw new InvalidOperationException("Uma distribuição ou disco existente não foi alterado. Use a instalação existente ou faça backup antes de reparar.");
            default: throw new InvalidOperationException("A preparação não terminou. Confira se o Windows permite executar o assistente do instalador.");
        }
    }

    private static async Task<bool> PortOccupiedAsync()
    {
        using var socket = new TcpClient();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, Port, deadline.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return false; }
    }

    internal async Task StartAsync(string enteredId, string enteredHash)
    {
        if (await PortOccupiedAsync())
            throw new InvalidOperationException("A porta 8081 já está em uso. Nenhuma credencial foi alterada; o servidor não foi reiniciado.");

        var useSaved = string.IsNullOrWhiteSpace(enteredId) && string.IsNullOrWhiteSpace(enteredHash);
        if (useSaved && !HasStoredCredentials)
            throw new ArgumentException("Informe o App api_id e o App api_hash.");
        (string id, string hash) = useSaved ? Read() : (enteredId.Trim(), enteredHash.Trim());
        if (!IsValid(id, hash))
            throw new ArgumentException("Confira o App api_id (número) e o App api_hash (32 caracteres hexadecimais).");

        var wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        var start = new ProcessStartInfo(wsl)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in new[] { "-d", "PolemicBotApi", "--cd", "/", "-u", "botapi", "--exec",
            "/usr/local/bin/polemic-bot-api", Port.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Não foi possível iniciar o WSL.");
        try
        {
            // The child receives credentials on stdin, never in command-line arguments.
            process.StandardInput.NewLine = "\n";
            await process.StandardInput.WriteLineAsync(id);
            await process.StandardInput.WriteLineAsync(hash);
            process.StandardInput.Close();

            using var http = new HttpClient(new SocketsHttpHandler
            { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
            { Timeout = TimeSpan.FromSeconds(1), MaxResponseContentBufferSize = 16 * 1024 };
            for (var i = 0; i < 30; i++)
            {
                if (process.HasExited)
                    break;
                if (await IsExpectedHttpAsync(http) && !process.HasExited)
                {
                    if (!useSaved)
                        Save(id, hash);
                    return;
                }
                await Task.Delay(500);
            }
            throw new InvalidOperationException("O servidor não confirmou o endereço local. Confira se a distribuição PolemicBotApi está disponível.");
        }
        catch
        {
            // Ends only the process started above; never touches another WSL distribution.
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            throw;
        }
    }

    private static async Task<bool> IsExpectedHttpAsync(HttpClient http)
    {
        try
        {
            using var response = await http.GetAsync($"http://127.0.0.1:{Port}/");
            if (response.StatusCode != HttpStatusCode.NotFound)
                return false;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("ok", out var status) && status.ValueKind == JsonValueKind.False &&
                doc.RootElement.TryGetProperty("error_code", out var code) &&
                code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) && number == 404;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        { return false; }
    }
}
