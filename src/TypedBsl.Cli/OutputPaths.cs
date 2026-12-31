namespace TypedBsl.Cli;

/// <summary>
/// P4-29: путь записи модуля в <c>--out-dir</c>. Относительный путь модуля
/// приходит из проекта (<c>CompiledModule.RelativePath</c>): у исходника вне
/// каталога манифеста он уже развёрнут в имя файла, но CLI не должен доверять
/// этому на слово — <c>Path.Combine(вывод, "../…")</c> пишет мимо каталога
/// вывода. Поэтому кандидат нормализуется и проверяется: он обязан остаться
/// внутри каталога вывода, иначе модуль пишется плоско в его корень по имени
/// файла.
/// </summary>
public static class OutputPaths
{
    /// <summary>Полный путь файла модуля внутри каталога вывода.</summary>
    public static string Resolve(string outputDir, string relativePath)
    {
        var root = Path.GetFullPath(outputDir);
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return candidate;

        // Вне каталога вывода (путь с `..` или абсолютный) — плоско в корень.
        return Path.Combine(root, Path.GetFileName(relativePath));
    }
}
