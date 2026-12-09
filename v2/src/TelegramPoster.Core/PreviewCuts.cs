using System.Diagnostics;
using System.Globalization;

namespace TelegramPoster.Core;

public sealed record PreviewRange(double Start, double Duration)
{
    public double End => Start + Duration;

    public void Validate(double sourceDuration)
    {
        if (!double.IsFinite(Start) || !double.IsFinite(Duration) || !double.IsFinite(sourceDuration) ||
            Start < 0 || Duration is < 1 or > 120 || End > sourceDuration + 0.001 || Duration >= sourceDuration)
            throw new ArgumentException("Escolha um trecho de 1 a 120 s dentro do vídeo, menor que o original.");
    }
}

public sealed class ClipMarkers
{
    public double? Start { get; private set; }
    public double? End { get; private set; }
    public bool Ready => Start.HasValue && End.HasValue;

    public void MarkStart(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new ArgumentException("Posicione o vídeo antes de marcar o início.");
        Start = seconds;
        End = null;
    }

    public void MarkEnd(double seconds, double total)
    {
        End = null;
        if (Start is not double start)
            throw new ArgumentException("Clique em Marcar início primeiro.");
        if (!double.IsFinite(seconds) || seconds <= start)
            throw new ArgumentException("Avance para depois do início e marque o fim novamente.");
        var picked = new PreviewRange(start, seconds - start);
        picked.Validate(total);
        End = seconds;
    }

    public PreviewRange Snapshot(double total)
    {
        if (Start is not double start || End is not double end)
            throw new ArgumentException("Marque o início e o fim no player.");
        var range = new PreviewRange(start, end - start);
        range.Validate(total);
        return range;
    }

    public void Clear() => Start = End = null;
}

public static class PreviewCuts
{
    public static IReadOnlyList<PreviewRange> Suggest(double total)
    {
        if (!double.IsFinite(total) || total < 3)
            throw new ArgumentException("O vídeo precisa ter pelo menos 3 s para sugerir cortes.");
        var length = Math.Max(1, Math.Min(25, Math.Floor(total / 6)));
        if (total < 9)
            return [new PreviewRange(Math.Floor(total * 0.30), length)];
        return new[] { 0.20, 0.45, 0.70 }
            .Select(fraction => new PreviewRange(Math.Floor(total * fraction), length)).ToArray();
    }

    public static bool TryParseTime(string value, out double seconds)
    {
        seconds = 0;
        var chunks = value.Trim().Split(':');
        if (chunks.Length is < 1 or > 3 || chunks.Any(x => x.Length == 0 || x.Any(c => c is < '0' or > '9')))
            return false;
        foreach (var chunk in chunks)
        {
            if (!int.TryParse(chunk, CultureInfo.InvariantCulture, out var part))
                return false;
            seconds = seconds * 60 + part;
        }
        return seconds <= 86_400 && (chunks.Length == 1 ||
            chunks.Skip(1).All(x => x.Length == 2 && int.Parse(x, CultureInfo.InvariantCulture) < 60));
    }

    public static string FormatTime(double seconds) =>
        TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);

    public static async Task<double> DurationAsync(string ffmpeg, string path, CancellationToken ct = default)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "",
            OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        if (!File.Exists(ffprobe))
            throw new InvalidOperationException("O ffprobe precisa estar instalado junto do FFmpeg.");
        var info = await RunAsync(ffprobe, ct, "-v", "error", "-protocol_whitelist", "file",
            "-f", "mov", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1",
            Path.GetFullPath(path)).ConfigureAwait(false);
        if (!double.TryParse(info.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds <= 0)
            throw new ArgumentException("Não foi possível ler a duração do MP4.");
        return seconds;
    }

    public static async Task<string> RenderAsync(string ffmpeg, string source, string draftRoot,
        PreviewRange range, CancellationToken ct = default)
    {
        if (!Path.IsPathFullyQualified(ffmpeg) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("FFmpeg não encontrado.");
        await using var sourceLease = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var total = await DurationAsync(ffmpeg, source, ct).ConfigureAwait(false);
        range.Validate(total);
        draftRoot = Path.GetFullPath(draftRoot);
        Directory.CreateDirectory(draftRoot);
        QueueRules.ValidateFolder(draftRoot, "");
        var output = Path.Combine(draftRoot, $"corte-{Guid.NewGuid():N}.mp4");
        try
        {
            await RunAsync(ffmpeg, ct, "-hide_banner", "-loglevel", "error", "-xerror", "-nostdin", "-n",
                "-protocol_whitelist", "file", "-f", "mov",
                "-ss", range.Start.ToString("0.###", CultureInfo.InvariantCulture), "-i", Path.GetFullPath(source),
                "-t", range.Duration.ToString("0.###", CultureInfo.InvariantCulture),
                "-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "-1", "-map_chapters", "-1",
                "-vf", "scale=w='min(iw,1280)':h='min(ih,720)':force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-maxrate", "2500k",
                "-bufsize", "5000k", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k",
                "-movflags", "+faststart", "-fs", "55000000", output).ConfigureAwait(false);

            QueueRules.ValidateMedia(output, draftRoot, TelegramApiMode.Hosted);
            var actual = await DurationAsync(ffmpeg, output, ct).ConfigureAwait(false);
            if (Math.Abs(actual - range.Duration) > 0.65 || actual >= total)
                throw new InvalidOperationException("O corte não corresponde ao intervalo pedido. Nenhum vídeo foi importado.");
            return output;
        }
        catch
        {
            try { File.Delete(output); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static async Task<string> RunAsync(string executable, CancellationToken ct, params string[] args)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível iniciar o FFmpeg.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }

        await errors.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("O FFmpeg não conseguiu preparar este trecho. Confira o MP4 e tente outro intervalo.");
        return await output.ConfigureAwait(false);
    }
}
