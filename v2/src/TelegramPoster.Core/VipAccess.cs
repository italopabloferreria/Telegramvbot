using System.Text.RegularExpressions;

namespace TelegramPoster.Core;

public enum VipAccessStyle { Button, Hyperlink, Both }

public static class VipAccess
{
    public const string LinkLabel = "⬇ Acessar o VIP ⬇";

    public static string? Resolve(LinkedChannel? channel)
    {
        if (channel is not { Role: ChannelRole.Vip })
            return null;
        if (!string.IsNullOrWhiteSpace(channel.VipBotAccess))
        {
            DestinationRules.ValidateAccessLink(channel.VipBotAccess);
            return channel.VipBotAccess;
        }
        return IsPublicUsername(channel.Username) ? $"https://t.me/{channel.Username}" : null;
    }

    private static bool IsPublicUsername(string? name) => !string.IsNullOrEmpty(name) &&
        Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_]{3,31}\z", RegexOptions.CultureInvariant) &&
        !new[] { "joinchat", "addstickers", "addemoji", "passport", "proxy", "socks", "contact", "setlanguage",
            "share", "login", "confirmphone", "addlist", "invoice", "boost", "giftcode", "botinvite" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    public static void ValidatePostLink(string link)
    {
        const string prefix = "https://t.me/";
        if (link.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && IsPublicUsername(link[prefix.Length..]))
            return;
        try { DestinationRules.ValidateAccessLink(link); }
        catch (ArgumentException)
        {
            throw new ArgumentException("Escolha um canal VIP com acesso configurado ou informe um link HTTPS direto do canal público ou do bot de acesso.");
        }
    }

    public static (string Label, string Url, bool Button) Presentation(VipAccessStyle style, string url) => style switch
    {
        VipAccessStyle.Hyperlink => (LinkLabel, url, false),
        VipAccessStyle.Both => (LinkLabel, url, true),
        _ => ("", "", true)
    };

    public static void ValidateQueuedLink(string link, string caption, bool html, bool hideButton)
    {
        ValidatePostLink(link);
        if (hideButton && (!html ||
            !caption.EndsWith(CaptionPresets.Compose("", false, LinkLabel, link).Text, StringComparison.Ordinal)))
            throw new ArgumentException("A chamada VIP deste post está sem o hiperlink aprovado.");
    }
}

