namespace TypedBsl.LanguageServer;

/// <summary>
/// P3-19: единая точка диагностических записей LSP-сервера. Файл —
/// <c>%TEMP%/typedbsl-lsp.log</c> (LSP-процесс не имеет консоли: stdout занят
/// JSON-RPC, поэтому «почему долго» пишем в файл, а не в stderr).
///
/// <see cref="Stage"/> пишет замер этапа только если он занял не меньше
/// <see cref="DefaultThresholdMs"/>: иначе на каждый keystroke в лог летела бы
/// строка про разбор маленького файла, и полезные записи утонули бы.
/// </summary>
internal static class LspLog
{
    /// <summary>Порог, ниже которого замеры этапов не пишутся (мс).</summary>
    public const long DefaultThresholdMs = 100;

    private static readonly object Sync = new();

    public static string Path => System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "typedbsl-lsp.log");

    public static void Write(string component, string message)
    {
        try
        {
            lock (Sync)
                File.AppendAllText(Path, $"{DateTime.Now:HH:mm:ss.fff} {component}: {message}\n");
        }
        catch
        {
            // Лог — не критичный путь: ошибка записи не должна ронять сервер.
        }
    }

    /// <summary>Записать замер этапа, если он занял не меньше порога.</summary>
    public static void Stage(
        string component, string stage, long milliseconds,
        string? detail = null, long thresholdMs = DefaultThresholdMs)
    {
        if (milliseconds < thresholdMs) return;
        Write(component, detail is null
            ? $"{stage}: {milliseconds} мс"
            : $"{stage}: {milliseconds} мс ({detail})");
    }
}
