using TypedBsl.Compiler.Codegen;

namespace TypedBsl.Cli;

/// <summary>
/// P5-2: запись файла карты строк рядом с <c>.bsl</c> (<c>Модуль.bsl.map</c>).
/// Формат и модель — <see cref="SourceMapFile"/> (компилятор); CLI отвечает
/// только за место на диске. Карта нужна отладке (P5-3) и «открыть исходник из
/// BSL» (P5-52); отключается флагом <c>--no-sourcemap</c>.
/// </summary>
public static class SourceMapWriter
{
    /// <summary>Путь файла карты для сгенерированного <c>.bsl</c>.</summary>
    public static string PathFor(string bslPath) => SourceMapFile.FileNameFor(bslPath);

    /// <summary>
    /// Пишет карту рядом с <paramref name="bslPath"/>. Пустая карта (сопоставлять
    /// нечего: runtime-модуль, только сгенерированный код) файла не создаёт.
    /// Возвращает путь файла карты либо <c>null</c>.
    /// </summary>
    public static string? Write(
        string bslPath, SourceMap? map, string? source = null, string? generated = null)
    {
        if (map is null || map.IsEmpty) return null;

        var path = PathFor(bslPath);
        File.WriteAllText(path, SourceMapFile.ToJson(map, source, generated));
        return path;
    }
}
