using System.Security.Cryptography;
using System.Text;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Хеш содержимого пакета (<c>contentHash</c> в <c>typedbsl.lock.json</c> и в
/// каталоге): sha256 <b>канонического дерева</b> каталога — отсортированные
/// относительные пути (POSIX-разделители, ordinal) + sha256 содержимого
/// каждого файла.
///
/// Почему не хеш zip-архива GitHub: codeload-архивы не байт-стабильны
/// (сжатие, порядок, таймстампы), а хеш должен совпасть у автора пакета, у CI
/// каталога и у потребителя. По той же причине переводы строк текстовых
/// файлов нормализуются (CRLF → LF): на Windows рабочая копия чекаутится с
/// CRLF, а архив отдаёт LF.
/// </summary>
public static class ContentHash
{
    public const string Prefix = "sha256:";

    /// <summary>
    /// Хеш всех файлов каталога (или только тех, что пропустит
    /// <paramref name="include"/> — по относительному POSIX-пути).
    /// </summary>
    /// <param name="directory">Каталог пакета.</param>
    /// <param name="include">
    /// Фильтр файлов: автор пакета хеширует только закоммиченное
    /// (<c>git ls-files</c>), иначе в хеш попал бы рабочий мусор
    /// (<c>.typedbsl/</c>, <c>bin/</c>) и он разошёлся бы с хешем распакованного
    /// архива. <c>null</c> — все файлы каталога.
    /// </param>
    public static string Compute(string directory, Func<string, bool>? include = null)
    {
        var root = Path.GetFullPath(directory);

        var files = new List<(string Relative, string Full)>();
        foreach (var full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = ToRelativePath(root, full);
            if (include is not null && !include(relative)) continue;
            files.Add((relative, full));
        }

        // Порядок обхода файловой системы не определён (NTFS и ext4 отдают
        // по-разному) — сортируем сами, иначе один и тот же пакет давал бы
        // разные хеши на разных машинах.
        files.Sort((left, right) => string.CompareOrdinal(left.Relative, right.Relative));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var newLine = new byte[] { (byte)'\n' };
        foreach (var (relative, full) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(relative));
            hash.AppendData(newLine);
            hash.AppendData(Encoding.UTF8.GetBytes(HashFile(full)));
            hash.AppendData(newLine);
        }

        return Prefix + Hex(hash.GetHashAndReset());
    }

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(NormalizeLineEndings(File.ReadAllBytes(path))));
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    /// <summary>
    /// CRLF → LF у текстовых файлов. Хешируется содержимое пакета, а не способ
    /// его чекаута: одна и та же версия из архива и из рабочей копии Windows
    /// должна давать один хеш.
    /// </summary>
    private static byte[] NormalizeLineEndings(byte[] content)
    {
        if (!LooksLikeText(content)) return content;
        if (Array.IndexOf(content, (byte)'\r') < 0) return content;

        var result = new List<byte>(content.Length);
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] == (byte)'\r' && i + 1 < content.Length && content[i + 1] == (byte)'\n')
                continue;   // выкидываем CR из CRLF
            result.Add(content[i]);
        }
        return result.ToArray();
    }

    /// <summary>Текст или бинарник — по наличию нулевого байта в начале файла.</summary>
    private static bool LooksLikeText(byte[] content)
    {
        var limit = Math.Min(content.Length, 8000);
        for (var i = 0; i < limit; i++)
        {
            if (content[i] == 0) return false;
        }
        return true;
    }

    private static string ToRelativePath(string root, string full)
        => Path.GetRelativePath(root, full).Replace('\\', '/');
}
