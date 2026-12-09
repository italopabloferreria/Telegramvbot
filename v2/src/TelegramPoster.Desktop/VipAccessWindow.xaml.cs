using System.Windows;
using TelegramPoster.Core;

namespace TelegramPoster.Desktop;

public partial class VipAccessWindow : Window
{
    private readonly string _publisherName;
    internal string Result { get; private set; } = "";

    internal VipAccessWindow(LinkedChannel channel, string publisherName)
    {
        _publisherName = publisherName;
        InitializeComponent();
        ChannelName.Text = channel.Title;
        AccessAddress.Text = channel.VipBotAccess ?? "";
        if (!string.IsNullOrWhiteSpace(channel.Username))
            Help.Text += " Deixe em branco para usar o endereço público.";
        Loaded += (_, _) => AccessAddress.Focus();
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            var link = AccessAddress.Text.Trim();
            if (link.Length > 0)
            {
                if (link.StartsWith('@'))
                    link = "https://t.me/" + link[1..];
                else if (link.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase))
                    link = "https://" + link;
                DestinationRules.ValidateAccessLink(link);
                if (new Uri(link).AbsolutePath.Trim('/').Equals(_publisherName, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Use o bot que recebe clientes, não o bot publicador deste app.");
            }
            Result = link;
            DialogResult = true;
        }
        catch (ArgumentException ex) { Error.Text = ex.Message; }
    }
}
