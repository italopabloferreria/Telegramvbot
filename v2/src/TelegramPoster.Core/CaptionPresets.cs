using System.Globalization;
using System.Net;

namespace TelegramPoster.Core;

public readonly record struct FinalCaption(string Text, bool Html);

public static class CaptionPresets
{
    // Initial texts are read-only, with no destinations, URLs, or links prefilled.
    public static IReadOnlyList<MessageTemplate> Initial { get; } = Array.AsReadOnly(Build());

    private static MessageTemplate[] Build()
    {
        (string Group, string Header)[] themes =
        [
            ("Convite direto", "⭐ Acesse o vídeo completo no VIP"),
            ("Depois da prévia", "🎬 Você viu um trecho. Quer continuar?"),
            ("Do começo ao fim", "▶️ Assista à versão completa"),
            ("Uma amostra", "👀 Esta é só a prévia"),
            ("Acesso ao canal", "🔓 Como chegar ao VIP"),
            ("No seu ritmo", "⏯️ Continue quando quiser"),
            ("Conteúdo completo", "🎥 O vídeo inteiro está no VIP"),
            ("Chamada curta", "✨ Prévia por aqui. Completo no VIP."),
            ("Para quem quer mais", "💬 Quer ver o restante?"),
            ("Próximo passo", "➡️ Da prévia ao vídeo completo")
        ];
        string[] messages =
        [
            "Gostou do trecho? Veja como acessar o vídeo completo no VIP.",
            "Esta publicação mostra uma parte do vídeo. Confira como acessar a versão completa.",
            "Quer ir direto ao conteúdo completo? Saiba como entrar no VIP.",
            "Se quiser seguir do ponto em que parou, consulte as instruções de acesso.",
            "Prefere assistir do começo ao fim? Confira como funciona o acesso ao VIP.",
            "Quer ver o restante? Acesse o VIP para continuar.",
            "Conheça o VIP e assista ao vídeo no seu ritmo.",
            "O trecho termina aqui. Confira as orientações para assistir ao restante.",
            "Se esta prévia despertou seu interesse, veja como encontrar o vídeo completo.",
            "Selecione Acessar o VIP para conferir a versão completa."
        ];
        return themes.SelectMany((theme, row) => messages.Select((_, col) =>
            new MessageTemplate($"{theme.Group} · {col + 1:00}",
                $"{theme.Header}\n\n{messages[(col + row * 3) % messages.Length]}",
                false, ""))).ToArray();
    }

    public static FinalCaption Compose(string expandedText, bool html, string? label, string? url)
    {
        label = label?.Trim() ?? "";
        url = url?.Trim() ?? "";
        if (url.Length == 0 && label.Length == 0)
        {
            QueueRules.ValidateCaption(expandedText, html);
            return new FinalCaption(expandedText, html);
        }
        if (label.Length is < 1 or > 100 || label.Any(char.IsControl) || url.Length is < 1 or > 2048 ||
            url.Any(char.IsWhiteSpace) || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("Para adicionar um hiperlink informe texto e uma URL HTTPS sem credenciais.");

        var text = html ? expandedText : WebUtility.HtmlEncode(expandedText);
        var anchor = $"<a href=\"{WebUtility.HtmlEncode(uri.AbsoluteUri)}\">{WebUtility.HtmlEncode(label)}</a>";
        var formatted = string.IsNullOrWhiteSpace(text) ? anchor : $"{text}\n\n{anchor}";
        QueueRules.ValidateCaption(formatted, true);
        return new FinalCaption(formatted, true);
    }

    public static bool Matches(MessageTemplate preset, string search)
    {
        var comparison = CultureInfo.GetCultureInfo("pt-BR").CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return string.IsNullOrWhiteSpace(search) || comparison.IndexOf(preset.Name, search.Trim(), options) >= 0 ||
            comparison.IndexOf(preset.Caption, search.Trim(), options) >= 0;
    }
}
