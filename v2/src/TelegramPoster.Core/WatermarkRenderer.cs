using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TelegramPoster.Core;

public enum WatermarkPosition { BottomRight, BottomLeft, TopRight, TopLeft, Center }

public sealed record WatermarkSettings(string Text, WatermarkPosition Position)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Text) || Text.Length > 64 || Text.Any(char.IsControl))
            throw new ArgumentException("Escreva uma linha de até 64 caracteres para a marca-d’água.");
        if (!Enum.IsDefined(Position))
            throw new ArgumentException("Escolha uma posição para a marca-d’água.");
    }
}

public sealed record PreparedVideo(string Path, string Hash);

public static class WatermarkRenderer
{
    public static string? FindExecutable()
    {
        var pathEntries = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        if (OperatingSystem.IsWindows())
            pathEntries =
                [..pathEntries, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links")];
        foreach (var entry in pathEntries)
        {
            var dir = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir))
                continue;
            var candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public static async Task<PreparedVideo> RenderAsync(string ffmpeg, string font, string source,
        string approvedHash, string managedRoot, Guid jobId, WatermarkSettings options, TelegramApiMode mode,
        CancellationToken ct = default)
    {
        options.Validate();
        if (!Path.IsPathFullyQualified(ffmpeg) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("FFmpeg não encontrado. Confira a instalação no Windows.");
        if (!Path.IsPathFullyQualified(font) || !File.Exists(font))
            throw new InvalidOperationException("Não foi possível encontrar a fonte da marca-d’água.");

        // Hold the source open read-only so FFmpeg can read it while writers are excluded.
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        TelegramVideoTransport.ValidateSize(input.Length, mode);
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)) != approvedHash)
            throw new ArgumentException("O original mudou durante o preparo. Selecione e revise o vídeo novamente.");

        var root = Path.GetFullPath(managedRoot);
        Directory.CreateDirectory(root);
        QueueRules.ValidateFolder(root, "");
        var work = Path.Combine(root, jobId.ToString("N"));
        if (Directory.Exists(work) || File.Exists(work))
            throw new InvalidOperationException("Já existe uma pasta de preparo desse vídeo.");
        Directory.CreateDirectory(work);
        QueueRules.ValidateFolder(work, "");
        var output = Path.Combine(work, "marcado.mp4");
        var text = Path.Combine(work, "watermark.txt");
        var fontCopy = Path.Combine(work, "watermark.ttf");
        var success = false;
        try
        {
            await File.WriteAllTextAsync(text, options.Text.Trim(), new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Copy(font, fontCopy, overwrite: false);

            var start = new ProcessStartInfo(ffmpeg)
            {
                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-xerror",
                "-protocol_whitelist", "file", "-f", "mov", "-i", Path.GetFullPath(source),
                "-map", "0:v:0", "-map", "0:a?", "-map_metadata", "-1",
                "-map_chapters", "-1", "-vf", VideoFilter(options), "-c:v", "libx264", "-preset", "fast",
                "-crf", "21", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k",
                "-movflags", "+faststart", "-fs", (TelegramVideoTransport.MaxBytes(mode) + 16_777_216).ToString(CultureInfo.InvariantCulture),
                "marcado.mp4" })
                start.ArgumentList.Add(arg);

            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg não iniciou.");
            // Drain output without displaying logs or buffering them in the app.
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                await Task.WhenAll(stderr, stdout).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidOperationException("O FFmpeg não conseguiu gerar o MP4. Confira o vídeo e o suporte ao filtro drawtext.");

            // The render guard is above the upload limit, so an output cut off by -fs cannot be accepted.
            QueueRules.ValidateMedia(output, root, mode);
            await using var rendered = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(rendered, ct).ConfigureAwait(false));
            success = true;
            return new PreparedVideo(output, hash);
        }
        finally
        {
            TryDelete(text);
            TryDelete(fontCopy);
            if (!success)
                DeleteUnqueued(root, output);
        }
    }

    internal static string VideoFilter(WatermarkSettings options)
    {
        options.Validate();
        var (x, y) = options.Position switch
        {
            WatermarkPosition.BottomRight => ("w-tw-w*0.04", "h-th-h*0.05"),
            WatermarkPosition.BottomLeft => ("w*0.04", "h-th-h*0.05"),
            WatermarkPosition.TopRight => ("w-tw-w*0.04", "h*0.05"),
            WatermarkPosition.TopLeft => ("w*0.04", "h*0.05"),
            _ => ("(w-tw)/2", "(h-th)/2")
        };
        // Text and font are loaded from fixed relative files: no user string enters the filter graph.
        var divisor = Math.Max(8, options.Text.Trim().Length).ToString(CultureInfo.InvariantCulture);
        return "pad=ceil(iw/2)*2:ceil(ih/2)*2,drawtext=fontfile=watermark.ttf:textfile=watermark.txt:expansion=none:" +
            $"fontsize='max(8,min(h/27,w/({divisor}*0.75)))':fontcolor=white@0.85:box=1:" +
            $"boxcolor=black@0.35:boxborderw=5:fix_bounds=1:x={x}:y={y}";
    }

    public static void DeleteUnqueued(string managedRoot, string? output)
    {
        if (output is null || !QueueRules.IsBelow(managedRoot, output) ||
            !string.Equals(Path.GetFileName(output), "marcado.mp4", StringComparison.Ordinal))
            return;
        var dir = Path.GetDirectoryName(output);
        if (dir is null || !Guid.TryParseExact(Path.GetFileName(dir), "N", out _) ||
            !QueueRules.SamePath(Path.GetDirectoryName(dir) ?? "", managedRoot))
            return;
        try
        {
            QueueRules.ValidateFolder(dir, "");
            if (File.Exists(output) && (File.GetAttributes(output) & FileAttributes.ReparsePoint) == 0)
                File.Delete(output);
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
