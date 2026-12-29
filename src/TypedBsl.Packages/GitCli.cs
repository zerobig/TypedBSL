using System.Diagnostics;
using System.Text;

namespace TypedBsl.Packages;

/// <summary>
/// Запуск <c>git</c> для <c>package publish</c>: корень репозитория, коммит,
/// список закоммиченных файлов. Внешний процесс — потому что публикация
/// прибита к коммиту, а разбирать <c>.git</c> самим незачем.
/// </summary>
internal static class GitCli
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Выполнить команду и вернуть stdout. Ненулевой код возврата или
    /// отсутствие <c>git</c> — <see cref="PackageException"/> с текстом ошибки.
    /// </summary>
    public static string Run(string workingDirectory, params string[] args)
    {
        if (!TryRun(workingDirectory, args, out var output, out var error, out var exitCode))
            throw new PackageException(
                $"Не удалось запустить git ({error}). Публикация прибита к коммиту — " +
                "без git она невозможна.");

        if (exitCode != 0)
            throw new PackageException(
                $"git {string.Join(' ', args)}: {(string.IsNullOrWhiteSpace(error) ? output : error).Trim()}");

        return output;
    }

    /// <summary>То же, но код возврата — наружу: <c>git describe</c> ищет тег «как получится».</summary>
    public static bool TryRun(
        string workingDirectory, string[] args,
        out string output, out string error, out int exitCode)
    {
        output = "";
        error = "";
        exitCode = -1;

        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // Пути и имена модулей — кириллица: читаем UTF-8, а не кодировку консоли.
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return false;

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();

            output = stdout.GetAwaiter().GetResult();
            error = stderr.GetAwaiter().GetResult();
            exitCode = process.ExitCode;
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }
}
