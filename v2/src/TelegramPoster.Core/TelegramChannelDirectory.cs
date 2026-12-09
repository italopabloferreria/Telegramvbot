using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelegramPoster.Core;

public enum ChannelRole { Free, Vip }

public sealed record Publisher(long Id, string Username);
public sealed record RecentChannel(long Id, string Title, string Username)
{
    public string Display => string.IsNullOrWhiteSpace(Title) ? $"Destino {Id}" :
        string.IsNullOrWhiteSpace(Username) ? Title : $"{Title} · @{Username}";
}

public sealed record LinkedChannel(long Id, string Title, string Username, ChannelRole Role, long PublisherId, string VipBotAccess = "")
{
    public string Display => $"{Title} · {(Role == ChannelRole.Free ? "Gratuito" : "VIP")}";
}

public static class DestinationRules
{
    public static string ParseChannel(string input)
    {
        var text = input.Trim();
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) &&
            id is >= -1_997_852_516_352 and < 0)
            return id.ToString(CultureInfo.InvariantCulture);
        if (text.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.Host.Equals("t.me", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo))
        {
            var slug = uri.AbsolutePath.Trim('/');
            if (slug.StartsWith('+') || slug.StartsWith("joinchat/", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Este é um convite privado. Copie o link de uma publicação do canal ou use o ID negativo.");
            var parts = slug.Split('/');
            if (parts.Length is 3 or 4 && parts[0] == "c" &&
                long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var channel) &&
                channel is >= 1 and <= 997_852_516_352 &&
                parts.Skip(2).All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var message) && message > 0))
                return (-(1_000_000_000_000L + channel)).ToString(CultureInfo.InvariantCulture);
            if (parts.Length == 1 || (parts.Length is 2 or 3 &&
                parts.Skip(1).All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var message) && message > 0)))
                text = "@" + parts[0];
        }
        if (Regex.IsMatch(text, @"\A@[A-Za-z][A-Za-z0-9_]{3,31}\z", RegexOptions.CultureInvariant))
            return text;
        throw new ArgumentException("Informe um link t.me do canal ou de uma publicação, @usuário ou o ID negativo.");
    }

    public static void ValidateAccessLink(string link)
    {
        if (!Regex.IsMatch(link, @"\Ahttps://t\.me/[A-Za-z][A-Za-z0-9_]{2,27}bot(?:\?start=[A-Za-z0-9_-]{1,64})?\z",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            throw new ArgumentException("Informe o link HTTPS do bot de acesso (t.me/nomedobot ou t.me/nomedobot?start=…).");
    }
}

public sealed partial class TelegramVideoTransport
{
    public async Task<IReadOnlyList<RecentChannel>> FindRecentChannelsAsync(Publisher publisher,
        CancellationToken ct = default)
    {
        var webhook = await ReadAsync("getWebhookInfo", [], ct).ConfigureAwait(false);
        if (webhook.ValueKind != JsonValueKind.Object || !webhook.TryGetProperty("url", out var url) ||
            url.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Não foi possível checar a integração do bot. Use o link de uma publicação.");
        if (url.GetString() is { Length: > 0 })
            throw new InvalidOperationException("Este bot tem um webhook ativo. Não alterei a integração; use o link de uma publicação.");

        JsonElement updates;
        try
        {
            // Do not acknowledge or change the subscription, or hold a long poll.
            updates = await ReadAsync("getUpdates", new() { ["timeout"] = "0", ["limit"] = "100" }, ct)
                .ConfigureAwait(false);
        }
        catch (ApiRejection error) when (error.Status == 409)
        {
            throw new InvalidOperationException("Outra integração está recebendo atualizações deste bot. Use o link de uma publicação.");
        }
        if (updates.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("A API não retornou eventos recentes no formato esperado.");
        var found = new Dictionary<long, RecentChannel>();
        foreach (var update in updates.EnumerateArray())
        {
            if (update.ValueKind != JsonValueKind.Object ||
                !update.TryGetProperty("my_chat_member", out var change) || change.ValueKind != JsonValueKind.Object ||
                !change.TryGetProperty("chat", out var chat) || !Number(chat, "id", out long id) || id >= 0 ||
                !change.TryGetProperty("new_chat_member", out var member) || member.ValueKind != JsonValueKind.Object ||
                !member.TryGetProperty("user", out var user) || !Number(user, "id", out long botId) || botId != publisher.Id)
                continue;
            var type = String(chat, "type");
            if (type is not ("channel" or "supergroup" or "group"))
                continue;
            if (CanPublish(type, member))
                found[id] = new RecentChannel(id, String(chat, "title"), String(chat, "username"));
            else
                found.Remove(id);
        }
        return found.Values.OrderBy(x => x.Display, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<Publisher> GetPublisherAsync(CancellationToken ct = default)
    {
        var result = await ReadAsync("getMe", [], ct).ConfigureAwait(false);
        if (!Number(result, "id", out var id) || id <= 0 || !IsTrue(result, "is_bot"))
            throw new InvalidOperationException("O Telegram não confirmou a identidade do bot.");
        return new Publisher(id, String(result, "username"));
    }

    public async Task<LinkedChannel> VerifyDestinationAsync(string input, ChannelRole role, Publisher publisher,
        CancellationToken ct = default)
    {
        var reference = DestinationRules.ParseChannel(input);
        var chat = await ReadAsync("getChat", new() { ["chat_id"] = reference }, ct).ConfigureAwait(false);
        var type = String(chat, "type");
        if (!Number(chat, "id", out var chatId) || chatId >= 0 || type is not ("channel" or "supergroup" or "group"))
            throw new InvalidOperationException("O destino precisa ser um canal ou grupo administrado por você.");
        var member = await ReadAsync("getChatMember", new()
        {
            ["chat_id"] = chatId.ToString(CultureInfo.InvariantCulture),
            ["user_id"] = publisher.Id.ToString(CultureInfo.InvariantCulture)
        }, ct).ConfigureAwait(false);
        if (!CanPublish(type, member))
            throw new InvalidOperationException("Adicione o bot como administrador com permissão de publicar e tente novamente.");
        return new LinkedChannel(chatId, String(chat, "title"), String(chat, "username"), role, publisher.Id);
    }

    private async Task<JsonElement> ReadAsync(string method, Dictionary<string, string> fields, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_origin, $"/bot{_token}/{method}"))
        { Content = new FormUrlEncodedContent(fields) };
        try
        {
            using var response = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ApiRejection((int)response.StatusCode);
            await response.Content.LoadIntoBufferAsync(1024 * 1024, deadline.Token).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
            if (!IsTrue(doc.RootElement, "ok") || !doc.RootElement.TryGetProperty("result", out var item))
                throw new InvalidOperationException("O serviço não respondeu com dados válidos do Telegram.");
            return item.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            throw new InvalidOperationException(_mode == TelegramApiMode.Local
                ? $"A Bot API local não respondeu corretamente em 127.0.0.1:{_origin.Port}. Confira se o servidor oficial está rodando em modo local."
                : "Não foi possível verificar a conexão com a API hospedada. Confira a internet e tente novamente.");
        }
    }

    private static bool Number(JsonElement obj, string name, out long n)
    {
        n = 0;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var val) &&
            val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out n);
    }

    private static string String(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var val) &&
            val.ValueKind == JsonValueKind.String ? val.GetString() ?? "" : "";

    private static bool IsTrue(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var val) &&
            val.ValueKind == JsonValueKind.True;

    private static bool CanPublish(string type, JsonElement member)
    {
        var status = String(member, "status");
        return status == "creator" || (status == "administrator" &&
            (type != "channel" || IsTrue(member, "can_post_messages")));
    }
}
