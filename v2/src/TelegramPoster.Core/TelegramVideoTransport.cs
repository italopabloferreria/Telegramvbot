using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelegramPoster.Core;

public enum TelegramApiMode { Hosted, Local }

public readonly record struct UploadProgress(long BytesWritten, long TotalBytes);

public sealed class ApiRejection(int status, TimeSpan? retryAfter = null)
    : Exception($"O Telegram rejeitou o envio (código {status}). Consulte o canal, as permissões e o formato do arquivo.")
{
    public int Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed class UncertainDelivery()
    : Exception("O envio ficou sem confirmação. Confira o canal antes de reenviar.");

public sealed partial class TelegramVideoTransport : IDisposable
{
    public const long HostedMaximumBytes = 50_000_000;
    public const long LocalMaximumBytes = 2_000_000_000;

    private readonly HttpClient _client;
    private readonly Uri _origin;
    private readonly string _token;
    private readonly TelegramApiMode _mode;

    public TelegramVideoTransport(string token, TelegramApiMode mode, int localPort = 8081)
        : this(token, mode, localPort, new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        }) { }

    internal TelegramVideoTransport(string token, TelegramApiMode mode, int localPort, HttpMessageHandler handler)
    {
        if (!Regex.IsMatch(token, @"\A[0-9]{5,16}:[A-Za-z0-9_-]{20,120}\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("O formato do token do bot é inválido.");
        if (localPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(localPort));
        _mode = mode;
        _token = token;
        _origin = mode switch
        {
            TelegramApiMode.Hosted => new Uri("https://api.telegram.org/"),
            TelegramApiMode.Local => new Uri($"http://127.0.0.1:{localPort}/"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static long MaxBytes(TelegramApiMode mode) => mode switch
    {
        TelegramApiMode.Hosted => HostedMaximumBytes,
        TelegramApiMode.Local => LocalMaximumBytes,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static void ValidateSize(long bytes, TelegramApiMode mode)
    {
        if (bytes <= 0)
            throw new ArgumentException("O vídeo está vazio.");
        if (bytes > MaxBytes(mode))
            throw new ArgumentException(mode == TelegramApiMode.Hosted
                ? "O vídeo supera 50 MB. Para enviar a aula inteira, configure a Bot API local."
                : "O vídeo supera 2 GB. Prepare uma cópia menor antes de publicar.");
    }

    // Destination and streaming suitability must be verified by the caller.
    // This function does not retry or attempt to renegotiate the Bot API route.
    public async Task<int> SendVideoAsync(
        long chatId,
        string path,
        string caption = "",
        bool htmlCaption = false,
        bool supportsStreaming = false,
        IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? approvedHash = null,
        string? accessBotLink = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (chatId >= 0)
            throw new ArgumentException("Selecione um canal ou grupo já vinculado.");
        if (!string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Selecione um vídeo MP4. O app não publica aulas como documento.");

        const int chunkBytes = 128 * 1024;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: chunkBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
        ValidateSize(file.Length, _mode);
        if (approvedHash is not null)
        {
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)
                .ConfigureAwait(false));
            if (!string.Equals(actualHash, approvedHash, StringComparison.Ordinal))
                throw new ArgumentException("O arquivo mudou após a aprovação. Revise e enfileire uma nova versão.");
            file.Position = 0;
        }

        // Stream the file as a single multipart field. This also works for a
        // loopback service with a different filesystem (e.g. a WSL container).
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(chatId.ToString(CultureInfo.InvariantCulture)), "chat_id");
        if (!string.IsNullOrWhiteSpace(caption))
        {
            multipart.Add(new StringContent(caption), "caption");
            if (htmlCaption)
                multipart.Add(new StringContent("HTML"), "parse_mode");
        }
        if (supportsStreaming)
            multipart.Add(new StringContent("true"), "supports_streaming");
        if (!string.IsNullOrWhiteSpace(accessBotLink))
        {
            VipAccess.ValidatePostLink(accessBotLink);
            var keyboard = new { inline_keyboard = new[] { new[] { new { text = "Acessar o VIP", url = accessBotLink } } } };
            multipart.Add(new StringContent(JsonSerializer.Serialize(keyboard)), "reply_markup");
        }

        using var video = new StreamingContent(file, file.Length, chunkBytes, progress);
        video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        // Use a stable multipart name, not a potentially sensitive local path.
        multipart.Add(video, "video", "aula.mp4");
        // Anchor the path: the colon in a bare relative token path could be read as a URI scheme.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_origin, $"/bot{_token}/sendVideo"))
        {
            Content = multipart
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromHours(4));
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            // Buffer at most 1 MiB of response JSON, never the uploaded video.
            await response.Content.LoadIntoBufferAsync(1024 * 1024, deadline.Token).ConfigureAwait(false);
            using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: deadline.Token)
                .ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok))
                throw new UncertainDelivery();
            if (ok.ValueKind == JsonValueKind.True && response.IsSuccessStatusCode &&
                root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("message_id", out var messageId) &&
                messageId.ValueKind == JsonValueKind.Number &&
                messageId.TryGetInt32(out int id) && id > 0)
            {
                return id;
            }
            var status = (int)response.StatusCode;
            if (ok.ValueKind == JsonValueKind.False && status is >= 400 and < 500 &&
                root.TryGetProperty("error_code", out var code) && code.ValueKind == JsonValueKind.Number &&
                code.TryGetInt32(out var parsedCode) && parsedCode == status)
            {
                TimeSpan? retryAfter = null;
                if (status == 429 && root.TryGetProperty("parameters", out var parameters) &&
                    parameters.ValueKind == JsonValueKind.Object &&
                    parameters.TryGetProperty("retry_after", out var seconds) &&
                    seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out var delay) &&
                    delay > 0)
                {
                    retryAfter = TimeSpan.FromSeconds(delay);
                }
                throw new ApiRejection(status, retryAfter);
            }
            throw new UncertainDelivery();
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or OperationCanceledException or JsonException)
        {
            // Once HTTP starts, even cancellation might leave a published post.
            // Do not chain errors that may contain the credential-bearing URL.
            throw new UncertainDelivery();
        }
    }

    public void Dispose() => _client.Dispose();

    private sealed class StreamingContent(
        Stream source, long size, int chunkBytes, IProgress<UploadProgress>? progress) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = size;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream target, TransportContext? context, CancellationToken cancellationToken)
        {
            source.Position = 0;
            var buffer = new byte[chunkBytes];
            long sent = 0;
            long lastReport = 0;
            while (sent < size)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(chunkBytes, size - sent)),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    throw new IOException("O arquivo mudou durante o envio.");
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                sent += read;
                if (sent == size || sent - lastReport >= 2 * 1024 * 1024)
                {
                    progress?.Report(new UploadProgress(sent, size));
                    lastReport = sent;
                }
            }
        }
    }
}
