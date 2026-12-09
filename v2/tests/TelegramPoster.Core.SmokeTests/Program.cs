using System.Net;
using System.Text.Json;
using System.Diagnostics;
using TelegramPoster.Core;

const long TestChannel = -1001234567890;
const long LargeVideoBytes = 51_000_000;
var token = string.Concat("1234567890", ":", new string('x', 35));
var checks = new List<(string Name, Func<Task> Run)>();

void Check(string name, Action check) => checks.Add((name, () => { check(); return Task.CompletedTask; }));
void CheckAsync(string name, Func<Task> check) => checks.Add((name, check));
static void Assert(bool condition)
{
    if (!condition)
        throw new InvalidOperationException("A condição esperada não foi atendida.");
}

static async Task<T> Expect<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T error) { return error; }
    throw new InvalidOperationException($"Era esperado {typeof(T).Name}.");
}

Check("Biblioteca tem 100 legendas distintas, pesquisáveis e sem destino embutido", () =>
{
    var catalog = CaptionPresets.Initial;
    Assert(catalog.Count == 100 && catalog.Select(x => x.Caption).Distinct().Count() == 100 &&
        catalog.Select(x => x.Name).Distinct().Count() == 100);
    Assert(catalog.All(x => x.HyperlinkUrl.Length == 0 && x.AccessLink.Length == 0));
    Assert(catalog.Count(x => CaptionPresets.Matches(x, "depois da previa")) == 10);
    Assert(!catalog.Any(x => CaptionPresets.Matches(x, "texto inexistente")));
    foreach (var preset in catalog)
        Assert(!CaptionPresets.Compose(preset.Caption, preset.Html, "", "").Html);
});

Check("Legenda clicável preserva texto literal e HTML; modelos antigos continuam válidos", () =>
{
    var linked = CaptionPresets.Compose("Prévias < &", false, "Veja <agora>", "https://example.com/acesso?a=1&b=2");
    Assert(linked.Html && linked.Text.Contains("&lt; &amp;") && linked.Text.Contains("a=1&amp;b=2") &&
        linked.Text.EndsWith("Veja &lt;agora&gt;</a>", StringComparison.Ordinal));
    var markup = CaptionPresets.Compose("<b>VIP</b>", true, "Acessar", "https://example.com");
    Assert(markup.Text.StartsWith("<b>VIP</b>", StringComparison.Ordinal));
    var old = JsonSerializer.Deserialize<MessageTemplate>(
        """{"Name":"teste","Caption":"legenda","Html":false,"AccessLink":""}""")!;
    Assert(string.IsNullOrEmpty(old.HyperlinkUrl) && string.IsNullOrEmpty(old.HyperlinkLabel));
    Assert(CaptionPresets.Compose(old.Caption, old.Html, old.HyperlinkLabel, old.HyperlinkUrl).Text == "legenda");
    var saved = new MessageTemplate("Teste", "Legenda", false, "", "Abrir bot", "https://example.com");
    Assert(JsonSerializer.Deserialize<MessageTemplate>(JsonSerializer.Serialize(saved)) == saved);
});

CheckAsync("Legenda rejeita hiperlink incompleto, inseguro e caption acima do limite", async () =>
{
    foreach (var url in new[] { "", "http://example.com", "file:///C:/download", "https://user:password@example.com" })
        await Expect<ArgumentException>(() =>
        {
            CaptionPresets.Compose("Prévia", false, "Acessar", url);
            return Task.CompletedTask;
        });
    await Expect<ArgumentException>(() =>
    {
        CaptionPresets.Compose(new string('a', 1024), false, "VIP", "https://example.com");
        return Task.CompletedTask;
    });
});

Check("Seletor VIP reutiliza bot cadastrado; canal público usa o endereço conhecido; privado não gera convite", () =>
{
    var vip = new LinkedChannel(TestChannel, "VIP", "", ChannelRole.Vip, 25);
    Assert(VipAccess.Resolve(vip) is null);
    Assert(VipAccess.Resolve(vip with { Username = "canal_publico" }) == "https://t.me/canal_publico");
    Assert(VipAccess.Resolve(vip with { Username = "canal_publico", VipBotAccess = "https://t.me/aulas_bot?start=turma" }) ==
        "https://t.me/aulas_bot?start=turma");
    Assert(VipAccess.Resolve(vip with { Role = ChannelRole.Free, Username = "gratis" }) is null);
    var old = JsonSerializer.Deserialize<LinkedChannel>(
        """{"Id":-1001234567890,"Title":"VIP","Username":"","Role":1,"PublisherId":25}""")!;
    Assert(VipAccess.Resolve(old) is null);
});

CheckAsync("Botão, hiperlink e ambos preservam o formato e não aceitam convite privado", async () =>
{
    const string route = "https://t.me/aulas_bot?start=turma";
    Assert(VipAccess.Presentation(VipAccessStyle.Button, route) == ("", "", true));
    Assert(VipAccess.Presentation(VipAccessStyle.Hyperlink, route) == (VipAccess.LinkLabel, route, false));
    Assert(VipAccess.Presentation(VipAccessStyle.Both, route) == (VipAccess.LinkLabel, route, true));
    var caption = CaptionPresets.Compose("Veja a prévia", false, VipAccess.LinkLabel, route);
    VipAccess.ValidateQueuedLink(route, caption.Text, caption.Html, true);
    VipAccess.ValidateQueuedLink("https://t.me/canal_publico", "texto", false, false);
    foreach (var bad in new[] { "https://t.me/+convite", "https://t.me/joinchat/convite",
        "https://t.me/c/01234567/99", "https://t.me/share", "https://t.me/login", "https://example.com/vip" })
        await Expect<ArgumentException>(() => { VipAccess.ValidatePostLink(bad); return Task.CompletedTask; });
    await Expect<ArgumentException>(() =>
    {
        VipAccess.ValidateQueuedLink(route, "Sem chamada", false, true);
        return Task.CompletedTask;
    });
});

static HttpResponseMessage Json(HttpStatusCode code, string payload) =>
    new(code) { Content = new StringContent(payload) };

var root = Directory.CreateTempSubdirectory("telegram-poster-v2-");
var path = Path.Combine(root.FullName, "aula-teste.mp4");
var largePath = Path.Combine(root.FullName, "aula-grande-teste.mp4");
var otherPath = Path.Combine(root.FullName, "aula-teste.txt");
using (var file = File.Create(path)) { file.SetLength(5_000_000); }
using (var file = File.Create(largePath)) { file.SetLength(LargeVideoBytes); }
File.WriteAllText(otherPath, "não é um MP4");

Check("50 MB/2 GB: teto incluído por arquivo", () =>
{
    TelegramVideoTransport.ValidateSize(50_000_000, TelegramApiMode.Hosted);
    TelegramVideoTransport.ValidateSize(2_000_000_000, TelegramApiMode.Local);
});
Check("perfil novo abre em modo local; perfil hospedado existente é preservado", () =>
{
    Assert(new StudioState().Mode == TelegramApiMode.Local);
    var saved = JsonSerializer.Deserialize<StudioState>("""{"Version":1,"Mode":0,"Port":8081}""");
    Assert(saved?.Mode == TelegramApiMode.Hosted && saved.Port == 8081);
});
CheckAsync("bloqueia tamanho acima do teto e arquivo vazio", async () =>
{
    await Expect<ArgumentException>(() => { TelegramVideoTransport.ValidateSize(50_000_001, TelegramApiMode.Hosted); return Task.CompletedTask; });
    await Expect<ArgumentException>(() => { TelegramVideoTransport.ValidateSize(2_000_000_001, TelegramApiMode.Local); return Task.CompletedTask; });
    await Expect<ArgumentException>(() => { TelegramVideoTransport.ValidateSize(0, TelegramApiMode.Local); return Task.CompletedTask; });
});
CheckAsync("bloqueia destino pessoal, extensão incompatível e pré-cancelamento antes de chamar a rede", async () =>
{
    var handler = new Stub((_, _) => throw new InvalidOperationException("Chamada de rede inesperada."));
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Hosted, 8081, handler);
    await Expect<ArgumentException>(() => client.SendVideoAsync(123, path));
    await Expect<ArgumentException>(() => client.SendVideoAsync(TestChannel, otherPath));
    await Expect<OperationCanceledException>(() => client.SendVideoAsync(TestChannel, path, cancellationToken: new(true)));
    Assert(handler.Calls == 0);
});
CheckAsync("51 MB: hospedado bloqueia antes da rede; local transmite em blocos e informa progresso", async () =>
{
    var shouldNotSend = new Stub((_, _) => throw new InvalidOperationException("Chamada de rede inesperada."));
    using var cloud = new TelegramVideoTransport(token, TelegramApiMode.Hosted, 8081, shouldNotSend);
    await Expect<ArgumentException>(() => cloud.SendVideoAsync(TestChannel, largePath));
    Assert(shouldNotSend.Calls == 0);
    var progress = new InlineProgress();
    var handler = new Stub(async (req, ct) =>
    {
        Assert(req.RequestUri?.Host == "127.0.0.1" && req.RequestUri.Port == 8081);
        Assert(req.RequestUri?.AbsolutePath.EndsWith("/sendVideo", StringComparison.Ordinal) == true);
        Assert(req.Content is MultipartFormDataContent);
        var multipart = (MultipartFormDataContent)req.Content!;
        var video = multipart.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "video");
        var type = video.Headers.ContentType?.MediaType;
        Assert(type == "video/mp4" && video.Headers.ContentLength == LargeVideoBytes);
        Assert(multipart.Count(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "video") == 1);
        var streaming = multipart.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "supports_streaming");
        Assert(await streaming.ReadAsStringAsync(ct) == "true");
        var keyboard = multipart.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "reply_markup");
        Assert((await keyboard.ReadAsStringAsync(ct)).Contains("https://t.me/aulas_bot?start=vip", StringComparison.Ordinal));
        await using var sink = new CountingSink();
        await multipart.CopyToAsync(sink, ct);
        Assert(sink.Total > LargeVideoBytes && sink.Largest <= 128 * 1024);
        return Json(HttpStatusCode.OK, """{"ok":true,"result":{"message_id":42}}""");
    });
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Local, 8081, handler);
    Assert(await client.SendVideoAsync(TestChannel, largePath, supportsStreaming: true, progress: progress,
        accessBotLink: "https://t.me/aulas_bot?start=vip") == 42);
    Assert(handler.Calls == 1 && progress.Last == new UploadProgress(LargeVideoBytes, LargeVideoBytes));
});
CheckAsync("modo hospedado usa HTTPS e preserva retry_after do Telegram", async () =>
{
    var handler = new Stub((req, _) =>
    {
        Assert(req.RequestUri?.Scheme == "https" && req.RequestUri.Host == "api.telegram.org");
        return Task.FromResult(Json(HttpStatusCode.TooManyRequests,
            """{"ok":false,"error_code":429,"parameters":{"retry_after":23}}"""));
    });
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Hosted, 8081, handler);
    var error = await Expect<ApiRejection>(() => client.SendVideoAsync(TestChannel, path));
    Assert(error.Status == 429 && error.RetryAfter == TimeSpan.FromSeconds(23) && handler.Calls == 1);
});
CheckAsync("falha após iniciar HTTP não tenta de novo nem expõe a URL com token", async () =>
{
    var handler = new Stub((req, _) => throw new HttpRequestException("Falha em " + req.RequestUri));
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Local, 8081, handler);
    var error = await Expect<UncertainDelivery>(() => client.SendVideoAsync(TestChannel, path));
    Assert(handler.Calls == 1 && !error.ToString().Contains(token, StringComparison.Ordinal) && error.InnerException is null);
});
CheckAsync("resposta ambígua não vira confirmação", async () =>
{
    var handler = new Stub((_, _) => Task.FromResult(Json(HttpStatusCode.OK,
        """{"ok":true,"result":{"message_id":0}}""")));
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Hosted, 8081, handler);
    await Expect<UncertainDelivery>(() => client.SendVideoAsync(TestChannel, path));
});
CheckAsync("vínculo verifica bot, canal e permissão sem publicar", async () =>
{
    var permission = true;
    var handler = new Stub((req, _) =>
    {
        var reply = req.RequestUri!.Segments.Last() switch
        {
            "getMe" => """{"ok":true,"result":{"id":1234567890,"is_bot":true,"username":"aulas_bot"}}""",
            "getChat" => """{"ok":true,"result":{"id":-1001234567890,"type":"channel","title":"Aulas"}}""",
            "getChatMember" when permission => """{"ok":true,"result":{"status":"administrator","can_post_messages":true}}""",
            "getChatMember" => """{"ok":true,"result":{"status":"administrator","can_post_messages":false}}""",
            _ => throw new InvalidOperationException("Operação não esperada.")
        };
        return Task.FromResult(Json(HttpStatusCode.OK, reply));
    });
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Local, 8081, handler);
    var bot = await client.GetPublisherAsync();
    var channel = await client.VerifyDestinationAsync("https://t.me/aulas", ChannelRole.Vip, bot);
    Assert(channel.Id == TestChannel && channel.PublisherId == bot.Id && channel.Role == ChannelRole.Vip);
    Assert(DestinationRules.ParseChannel("https://t.me/c/1234567890/42") == "-1001234567890");
    Assert(DestinationRules.ParseChannel("t.me/aulas/42") == "@aulas");
    permission = false;
    await Expect<InvalidOperationException>(() => client.VerifyDestinationAsync("@aulas", ChannelRole.Free, bot));
    await Expect<ArgumentException>(() => client.VerifyDestinationAsync("https://t.me/+privado", ChannelRole.Vip, bot));
    Assert(handler.Calls == 5);
});
CheckAsync("busca recente lê apenas candidatos de administração sem confirmar atualizações", async () =>
{
    var webhook = false;
    var handler = new Stub(async (req, ct) =>
    {
        var method = req.RequestUri!.Segments.Last();
        if (method == "getWebhookInfo")
            return Json(HttpStatusCode.OK, webhook ? """{"ok":true,"result":{"url":"https://example.com/hook"}}"""
                : """{"ok":true,"result":{"url":""}}""");
        Assert(method == "getUpdates");
        var form = await req.Content!.ReadAsStringAsync(ct);
        Assert(form.Contains("timeout=0", StringComparison.Ordinal));
        Assert(!form.Contains("offset", StringComparison.Ordinal) && !form.Contains("allowed_updates", StringComparison.Ordinal));
        return Json(HttpStatusCode.OK, """
        {"ok":true,"result":[
         {"my_chat_member":{"chat":{"id":-1001234567890,"type":"channel","title":"Privado"},"new_chat_member":{"user":{"id":12},"status":"administrator","can_post_messages":true}}},
         {"my_chat_member":{"chat":{"id":-1001234567891,"type":"channel","title":"Revogado"},"new_chat_member":{"user":{"id":12},"status":"administrator","can_post_messages":true}}},
         {"my_chat_member":{"chat":{"id":-1001234567891,"type":"channel","title":"Revogado"},"new_chat_member":{"user":{"id":12},"status":"left"}}},
         {"my_chat_member":{"chat":{"id":-1001234567892,"type":"channel","title":"Sem publicar"},"new_chat_member":{"user":{"id":12},"status":"administrator","can_post_messages":false}}},
         {"my_chat_member":{"chat":{"id":-1001234567893,"type":"channel","title":"Outro bot"},"new_chat_member":{"user":{"id":13},"status":"administrator","can_post_messages":true}}},
         {"message":{"chat":{"id":-1001234567894,"type":"channel","title":"Ignorado"}}}
        ]}
        """);
    });
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Local, 8081, handler);
    var candidates = await client.FindRecentChannelsAsync(new Publisher(12, "teste_bot"));
    Assert(candidates.Count == 1 && candidates[0].Id == TestChannel);
    webhook = true;
    await Expect<InvalidOperationException>(() => client.FindRecentChannelsAsync(new Publisher(12, "teste_bot")));
    Assert(handler.Calls == 3);
});
CheckAsync("serviço local indisponível mostra a porta e não revela a credencial nem muda de rota", async () =>
{
    var handler = new Stub((req, _) => throw new HttpRequestException("Falha em " + req.RequestUri));
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Local, 8090, handler);
    var error = await Expect<InvalidOperationException>(() => client.GetPublisherAsync());
    Assert(error.Message.Contains("127.0.0.1:8090", StringComparison.Ordinal));
    Assert(handler.Calls == 1 && !error.ToString().Contains(token, StringComparison.Ordinal));
});
Check("fila aguarda o intervalo após confirmação e não pula erro/incerteza", () =>
{
    var state = new StudioState();
    var now = DateTimeOffset.UtcNow;
    var first = new PostJob { ScheduledAt = now, GapMinutes = 15 };
    var second = new PostJob { ScheduledAt = now, GapMinutes = 15 };
    state.Jobs.AddRange([first, second]);
    Assert(QueueRules.Next(state, now) == first);
    first.Status = PostStatus.Sending;
    Assert(QueueRules.Next(state, now) is null);
    Assert(QueueRules.Recover(state) && first.Status == PostStatus.Uncertain);
    Assert(QueueRules.Next(state, now.AddMinutes(60)) is null);
    QueueRules.Confirm(state, first, 42, now.AddMinutes(8));
    Assert(QueueRules.Next(state, now.AddMinutes(22)) is null);
    Assert(QueueRules.Next(state, now.AddMinutes(23)) == second);
    second.Status = PostStatus.Failed;
    Assert(QueueRules.Next(state, now.AddDays(1)) is null);
});
CheckAsync("hash divergente bloqueia a mídia antes de qualquer upload", async () =>
{
    var handler = new Stub((_, _) => throw new InvalidOperationException("Não deve chamar a rede."));
    using var client = new TelegramVideoTransport(token, TelegramApiMode.Hosted, 8081, handler);
    await Expect<ArgumentException>(() => client.SendVideoAsync(TestChannel, path, approvedHash: new string('A', 64)));
    Assert(handler.Calls == 0);
});
CheckAsync("raízes cruzadas e mídia VIP em destino gratuito são rejeitadas", async () =>
{
    var vip = Directory.CreateDirectory(Path.Combine(root.FullName, "vip"));
    var free = Directory.CreateDirectory(Path.Combine(root.FullName, "free"));
    var video = Path.Combine(vip.FullName, "vip.mp4");
    File.WriteAllBytes(video, [1, 2, 3]);
    try
    {
        QueueRules.ValidateFolder(free.FullName, vip.FullName);
        await Expect<ArgumentException>(() => { QueueRules.ValidateFolder(vip.FullName, root.FullName); return Task.CompletedTask; });
        await Expect<ArgumentException>(() => { QueueRules.ValidateMedia(video, free.FullName, TelegramApiMode.Hosted); return Task.CompletedTask; });
    }
    finally
    {
        File.Delete(video);
        vip.Delete();
        free.Delete();
    }
});
CheckAsync("persistência recupera o envio interrompido e impede instância concorrente", async () =>
{
    var profile = Path.Combine(root.FullName, "profile");
    try
    {
        using (var store = new StudioStore(profile))
        {
            store.State.Jobs.Add(new PostJob { Status = PostStatus.Sending });
            store.State.Templates.Add(new MessageTemplate("Modelo de prévia", "Aula nova", false, ""));
            store.Save();
            await Expect<IOException>(() => { using var second = new StudioStore(profile); return Task.CompletedTask; });
        }
        using var reload = new StudioStore(profile);
        Assert(reload.State.Jobs.Single().Status == PostStatus.Uncertain);
        Assert(reload.State.Templates.Single().Name == "Modelo de prévia");
    }
    finally
    {
        File.Delete(Path.Combine(profile, "studio.json"));
        File.Delete(Path.Combine(profile, "studio.lock"));
        Directory.Delete(profile);
    }
});
CheckAsync("marca fica fora do filtro e somente o item VIP pode usar a cópia", async () =>
{
    var options = new WatermarkSettings("Marca 50%: d’água %{pts}", WatermarkPosition.TopLeft);
    var filter = WatermarkRenderer.VideoFilter(options);
    Assert(filter.Contains("textfile=watermark.txt:expansion=none", StringComparison.Ordinal));
    Assert(!filter.Contains(options.Text, StringComparison.Ordinal));
    Assert(filter.Contains("x=w*0.04:y=h*0.05", StringComparison.Ordinal));
    var vip = Directory.CreateDirectory(Path.Combine(root.FullName, "watermark-vip"));
    var free = Directory.CreateDirectory(Path.Combine(root.FullName, "watermark-free"));
    var assets = Directory.CreateDirectory(Path.Combine(root.FullName, "watermark-copies"));
    var id = Guid.NewGuid();
    var owned = Directory.CreateDirectory(Path.Combine(assets.FullName, id.ToString("N")));
    var original = Path.Combine(vip.FullName, "source.mp4");
    var otherOriginal = Path.Combine(free.FullName, "preview.mp4");
    var prepared = Path.Combine(owned.FullName, "marcado.mp4");
    try
    {
        foreach (var file in new[] { original, otherOriginal, prepared })
            File.WriteAllBytes(file, [1, 2, 3]);
        var hash = await QueueRules.FingerprintAsync(prepared);
        var f = new StudioState { PublisherId = 123, VipFolder = vip.FullName, FreeFolder = free.FullName };
        f.Channels.Add(new LinkedChannel(TestChannel, "Teste", "teste", ChannelRole.Vip, 123));
        f.Channels.Add(new LinkedChannel(TestChannel - 1, "Prévia", "previa", ChannelRole.Free, 123));
        var job = new PostJob { Id = id, Role = ChannelRole.Vip, DestinationId = TestChannel,
            PublisherId = 123, Folder = vip.FullName, Path = original, PreparedPath = prepared, PreparedHash = hash };
        Assert(QueueRules.VerifyJob(f, job, assets.FullName).Role == ChannelRole.Vip);
        var invalid = new PostJob { Id = id, Role = ChannelRole.Free, DestinationId = TestChannel - 1,
            PublisherId = 123, Folder = free.FullName, Path = otherOriginal, PreparedPath = prepared, PreparedHash = hash,
            AccessLink = "https://t.me/aulas_bot" };
        await Expect<InvalidOperationException>(() =>
        {
            QueueRules.VerifyJob(f, invalid, assets.FullName);
            return Task.CompletedTask;
        });
        var plain = new PostJob { Role = ChannelRole.Free, DestinationId = TestChannel - 1,
            PublisherId = 123, Folder = free.FullName, Path = otherOriginal, AccessLink = "https://t.me/aulas_bot" };
        Assert(QueueRules.VerifyJob(f, plain, assets.FullName).Role == ChannelRole.Free);
    }
    finally
    {
        File.Delete(original);
        File.Delete(otherOriginal);
        File.Delete(prepared);
        owned.Delete();
        vip.Delete();
        free.Delete();
        assets.Delete();
    }
});
CheckAsync("sugestões têm três trechos válidos, e a duração integral não pode virar corte", async () =>
{
    var ranges = PreviewCuts.Suggest(631.9);
    Assert(ranges.Count == 3 && ranges[0] == new PreviewRange(126, 25) &&
        ranges[1] == new PreviewRange(284, 25) && ranges[2] == new PreviewRange(442, 25));
    foreach (var range in ranges)
        range.Validate(631.9);
    await Expect<ArgumentException>(() => { new PreviewRange(0, 20).Validate(20); return Task.CompletedTask; });
    await Expect<ArgumentException>(() => { new PreviewRange(19, 2).Validate(20); return Task.CompletedTask; });
    Assert(PreviewCuts.TryParseTime("02:06", out var seconds) && seconds == 126);
    Assert(!PreviewCuts.TryParseTime("02:90", out _));
});
CheckAsync("cada clique em Gerar congela seu intervalo antes de marcar o próximo", async () =>
{
    var markers = new ClipMarkers();
    await Expect<ArgumentException>(() => { markers.MarkEnd(5, 80); return Task.CompletedTask; });
    markers.MarkStart(3.2);
    markers.MarkEnd(8.4, 80);
    var first = markers.Snapshot(80);
    markers.Clear();
    markers.MarkStart(14.1);
    await Expect<ArgumentException>(() => { markers.MarkEnd(12, 80); return Task.CompletedTask; });
    Assert(!markers.Ready);
    markers.MarkEnd(28.0, 80);
    var next = markers.Snapshot(80);
    Assert(Math.Abs(first.Start - 3.2) < 0.01 && Math.Abs(first.End - 8.4) < 0.01);
    Assert(Math.Abs(next.Start - 14.1) < 0.01 && Math.Abs(next.End - 28.0) < 0.01);
});
if (Environment.GetEnvironmentVariable("TELEGRAM_POSTER_TEST_CUTS") == "1")
{
    CheckAsync("FFmpeg gera apenas o trecho solicitado e não altera o original", async () =>
    {
        var ffmpeg = WatermarkRenderer.FindExecutable() ?? throw new InvalidOperationException("FFmpeg ausente.");
        var original = Path.Combine(root.FullName, "teste-corte.mp4");
        var generated = Path.Combine(root.FullName, "cortes");
        string? clip = null;
        try
        {
            await RunFfmpeg(ffmpeg, "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=12:duration=4",
                "-c:v", "libx264", original);
            var before = await QueueRules.FingerprintAsync(original);
            clip = await PreviewCuts.RenderAsync(ffmpeg, original, generated, new PreviewRange(1, 2));
            var seconds = await PreviewCuts.DurationAsync(ffmpeg, clip);
            Assert(Math.Abs(seconds - 2) < 0.2 && QueueRules.IsBelow(generated, clip));
            Assert(before == await QueueRules.FingerprintAsync(original));
        }
        finally
        {
            if (clip is not null)
                File.Delete(clip);
            if (Directory.Exists(generated) && !Directory.EnumerateFileSystemEntries(generated).Any())
                Directory.Delete(generated);
            File.Delete(original);
        }
    });
}
if (Environment.GetEnvironmentVariable("TELEGRAM_POSTER_TEST_WATERMARK") == "1")
{
    CheckAsync("FFmpeg real imprime o texto no canto escolhido e preserva os bytes do vídeo original", async () =>
    {
        var ffmpeg = WatermarkRenderer.FindExecutable() ?? throw new InvalidOperationException("FFmpeg ausente.");
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        var original = Path.Combine(root.FullName, "marca original.mp4");
        var generated = Path.Combine(root.FullName, "marca renderizada");
        var outputs = new List<PreparedVideo>();
        try
        {
            await RunFfmpeg(ffmpeg, "-f", "lavfi", "-i", "color=black:s=640x360:d=1:r=12",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-shortest", "-c:v", "libx264",
                "-pix_fmt", "yuv420p", "-c:a", "aac", original);
            var before = await QueueRules.FingerprintAsync(original);
            foreach (var position in new[] { WatermarkPosition.TopLeft, WatermarkPosition.BottomRight, WatermarkPosition.Center })
            {
                var output = await WatermarkRenderer.RenderAsync(ffmpeg, font, original, before, generated,
                    Guid.NewGuid(), new WatermarkSettings("Marca d’água: 50% %{pts}", position), TelegramApiMode.Local);
                outputs.Add(output);
                Assert(output.Hash != before && output.Hash == await QueueRules.FingerprintAsync(output.Path));
                var pix = await RunFfmpeg(ffmpeg, "-i", output.Path, "-frames:v", "1",
                    "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
                Assert(pix.Length == 640 * 360 * 3);
                var bright = Enumerable.Range(0, 640 * 360).Where(i => pix[i * 3] > 140).ToArray();
                Assert(bright.Length > 30);
                var x = bright.Average(i => i % 640);
                var y = bright.Average(i => i / 640);
                Assert(position switch
                {
                    WatermarkPosition.TopLeft => x < 230 && y < 90,
                    WatermarkPosition.BottomRight => x > 410 && y > 270,
                    _ => Math.Abs(x - 320) < 45 && Math.Abs(y - 180) < 25
                });
            }
            Assert(before == await QueueRules.FingerprintAsync(original));
        }
        finally
        {
            foreach (var output in outputs)
                WatermarkRenderer.DeleteUnqueued(generated, output.Path);
            if (Directory.Exists(generated) && !Directory.EnumerateFileSystemEntries(generated).Any())
                Directory.Delete(generated);
            File.Delete(original);
        }
    });
}

static async Task<byte[]> RunFfmpeg(string ffmpeg, params string[] args)
{
    var s = new ProcessStartInfo(ffmpeg)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n" }.Concat(args))
        s.ArgumentList.Add(arg);
    using var process = Process.Start(s) ?? throw new InvalidOperationException();
    using var buffer = new MemoryStream();
    var stdout = process.StandardOutput.BaseStream.CopyToAsync(buffer);
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    await stdout;
    var errors = await stderr;
    if (process.ExitCode != 0)
        throw new InvalidOperationException(errors);
    return buffer.ToArray();
}

try
{
    foreach (var (name, run) in checks)
    {
        await run();
        Console.WriteLine($"OK: {name}");
    }
    Console.WriteLine($"{checks.Count}/{checks.Count} verificações offline, nenhuma chamada ao Telegram.");
}
finally
{
    File.Delete(path);
    File.Delete(largePath);
    File.Delete(otherPath);
    Directory.Delete(root.FullName);
}

file sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> dispatch) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        return dispatch(request, cancellationToken);
    }
}

file sealed class InlineProgress : IProgress<UploadProgress>
{
    public UploadProgress Last { get; private set; }
    public void Report(UploadProgress value) => Last = value;
}

file sealed class CountingSink : MemoryStream
{
    public long Total { get; private set; }
    public int Largest { get; private set; }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Total += count;
        Largest = Math.Max(Largest, count);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Total += buffer.Length;
        Largest = Math.Max(Largest, buffer.Length);
        return ValueTask.CompletedTask;
    }
}
