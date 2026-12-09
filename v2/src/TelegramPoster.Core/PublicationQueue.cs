using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelegramPoster.Core;

public enum PostStatus { Pending, Sending, Sent, Failed, Uncertain, Cancelled }

public sealed record MessageTemplate(string Name, string Caption, bool Html, string AccessLink,
    string HyperlinkLabel = "", string HyperlinkUrl = "", long? VipChannelId = null, VipAccessStyle VipStyle = VipAccessStyle.Button)
{
    public override string ToString() => Name;
}

public sealed class PostJob
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public long DestinationId { get; init; }
    public string Destination { get; init; } = "";
    public ChannelRole Role { get; init; }
    public long PublisherId { get; init; }
    public string Path { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Hash { get; init; } = "";
    public string? PreparedPath { get; init; }
    public string? PreparedHash { get; init; }
    public string Caption { get; init; } = "";
    public string AccessLink { get; init; } = "";
    public bool HideAccessButton { get; init; }
    public bool Html { get; init; }
    public bool Streamable { get; init; }
    public int GapMinutes { get; init; }
    public DateTimeOffset ScheduledAt { get; init; }
    public PostStatus Status { get; set; }
    public int? MessageId { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public string Note { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public string TimeLabel => ScheduledAt.ToLocalTime().ToString("dd/MM HH:mm");
    public string StatusLabel => Status switch
    {
        PostStatus.Pending => "Na fila", PostStatus.Sending => "Enviando", PostStatus.Sent => "Confirmada",
        PostStatus.Failed => "Requer atenção", PostStatus.Uncertain => "Envio incerto", _ => "Cancelada"
    };
}

public sealed class StudioState
{
    public int Version { get; init; } = 1;
    public long PublisherId { get; set; }
    public string PublisherName { get; set; } = "";
    public TelegramApiMode Mode { get; set; } = TelegramApiMode.Local;
    public int Port { get; set; } = 8081;
    public string FreeFolder { get; set; } = "";
    public string VipFolder { get; set; } = "";
    public string WatermarkText { get; set; } = "";
    public WatermarkPosition WatermarkPosition { get; set; } = WatermarkPosition.BottomRight;
    public DateTimeOffset? NextUpload { get; set; }
    public List<LinkedChannel> Channels { get; init; } = [];
    public List<PostJob> Jobs { get; init; } = [];
    public List<MessageTemplate> Templates { get; init; } = [];
    public string Folder(ChannelRole role) => role == ChannelRole.Free ? FreeFolder : VipFolder;
}

public sealed class StudioStore : IDisposable
{
    private readonly FileStream _lease;
    private readonly string _path;
    public StudioState State { get; }
    public StudioStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "studio.json");
        _lease = new FileStream(Path.Combine(folder, "studio.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            State = File.Exists(_path)
                ? JsonSerializer.Deserialize<StudioState>(File.ReadAllText(_path)) ??
                    throw new InvalidDataException("O estado salvo está vazio.")
                : new StudioState();
            if (State.Version != 1)
                throw new InvalidDataException("A versão do estado salvo não é compatível.");
            if (QueueRules.Recover(State))
                Save();
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    public void Save()
    {
        var temp = _path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, State);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, _path, overwrite: true);
    }

    public void Dispose() => _lease.Dispose();
}

public static class QueueRules
{
    public static bool Recover(StudioState state)
    {
        var changed = false;
        foreach (var job in state.Jobs.Where(x => x.Status == PostStatus.Sending))
        {
            job.Status = PostStatus.Uncertain;
            job.Note = "Aplicativo interrompido durante o envio. Confira o canal.";
            changed = true;
        }
        return changed;
    }

    public static PostJob? Head(StudioState state) =>
        state.Jobs.FirstOrDefault(x => x.Status is not (PostStatus.Sent or PostStatus.Cancelled));

    public static PostJob? Next(StudioState state, DateTimeOffset now) =>
        Head(state) is { Status: PostStatus.Pending } job &&
        now >= Due(state, job) ? job : null;

    public static DateTimeOffset Due(StudioState state, PostJob job) =>
        new[] { job.ScheduledAt, job.NotBefore ?? DateTimeOffset.MinValue,
            state.NextUpload ?? DateTimeOffset.MinValue }.Max();

    public static void Confirm(StudioState state, PostJob job, int messageId, DateTimeOffset now)
    {
        job.Status = PostStatus.Sent;
        job.MessageId = messageId;
        job.Note = $"Telegram confirmou · mensagem {messageId}";
        state.NextUpload = now.AddMinutes(job.GapMinutes);
    }

    public static LinkedChannel VerifyJob(StudioState state, PostJob job, string? preparedRoot = null)
    {
        var destination = state.Channels.SingleOrDefault(x => x.Id == job.DestinationId);
        if (destination is null || destination.Role != job.Role || destination.PublisherId != job.PublisherId ||
            state.PublisherId != job.PublisherId)
            throw new InvalidOperationException("O bot, canal ou tipo de conteúdo mudou desde a aprovação.");
        if (!SamePath(state.Folder(job.Role), job.Folder))
            throw new InvalidOperationException("A pasta vinculada mudou desde a aprovação.");
        ValidateMedia(job.Path, job.Folder, state.Mode);
        if (job.PreparedPath is not null || job.PreparedHash is not null)
        {
            if (job.Role != ChannelRole.Vip || preparedRoot is null || job.PreparedPath is null ||
                job.PreparedHash is null || !Regex.IsMatch(job.PreparedHash, @"\A[0-9A-F]{64}\z") ||
                !SamePath(job.PreparedPath, Path.Combine(preparedRoot, job.Id.ToString("N"), "marcado.mp4")))
                throw new InvalidOperationException("A versão com marca-d’água só pode ser usada na aula VIP que a gerou.");
            ValidateMedia(job.PreparedPath, preparedRoot, state.Mode);
        }
        if (job.Role == ChannelRole.Free)
            VipAccess.ValidateQueuedLink(job.AccessLink, job.Caption, job.Html, job.HideAccessButton);
        return destination;
    }

    public static bool SamePath(string a, string b) => !string.IsNullOrWhiteSpace(a) &&
        !string.IsNullOrWhiteSpace(b) && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static bool IsBelow(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative != "." && relative != ".." && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static void ValidateFolder(string folder, string other)
    {
        if (!Directory.Exists(folder))
            throw new ArgumentException("Selecione uma pasta existente.");
        if (!string.IsNullOrWhiteSpace(other) &&
            (SamePath(folder, other) || IsBelow(folder, other) || IsBelow(other, folder)))
            throw new ArgumentException("Prévias e aulas completas precisam de pastas separadas, sem sobreposição.");
        BlockReparse(folder);
    }

    public static void ValidateMedia(string path, string folder, TelegramApiMode mode)
    {
        if (string.IsNullOrWhiteSpace(folder) || !IsBelow(folder, path))
            throw new ArgumentException("O vídeo não está na pasta do tipo de conteúdo selecionado.");
        if (!string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException("Selecione um MP4 existente.");
        BlockReparse(path);
        TelegramVideoTransport.ValidateSize(new FileInfo(path).Length, mode);
    }

    private static void BlockReparse(string path)
    {
        // Reject junctions and symlinks along the entire path to the selected media.
        for (var p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
        {
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Links, junções e atalhos de pasta não podem ser usados como origem.");
        }
    }

    public static async Task<string> FingerprintAsync(string path, CancellationToken ct = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
    }

    public static void ValidateCaption(string caption, bool html)
    {
        var visible = html ? System.Net.WebUtility.HtmlDecode(Regex.Replace(caption, "<[^>]*>", "")) : caption;
        if (visible.Length > 1024)
            throw new ArgumentException("A legenda precisa ter até 1.024 caracteres após a formatação.");
    }
}
