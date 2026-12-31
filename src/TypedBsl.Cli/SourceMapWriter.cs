using TypedBsl.Compiler.Codegen;

namespace TypedBsl.Cli;

/// <summary>
/// P5-2: запись файла карты строк рядом с <c>.bsl</c> (<c>Модуль.bsl.map</c>).
/// Формат и модель — <see cref="SourceMapFile"/> (компилятор); CLI отвечает
/// только за место на диске. Карта нужна отладке (P5-3) и обратному переходу
/// «BSL → исходник»; отключается флагом <c>--no-sourcemap</c>.
///
/// Каталога карт нет намеренно: карта лежит рядом с артефактом (<c>--out-dir</c> —
/// это то, что уезжает в выгрузку/в базу), поэтому найти её — значит знать путь
/// к отлаживаемому <c>.bsl</c>. Так же устроены <c>.js.map</c> в TypeScript.
/// </summary>
public static class SourceMapWriter
{
    /// <summary>Путь файла карты для сгенерированного <c>.bsl</c>.</summary>
    public static string PathFor(string bslPath) => SourceMapFile.FileNameFor(bslPath);

    /// <summary>
    /// P5-2: путь для подсказки <c>source</c>/<c>generated</c> в карте — относительно
    /// каталога, где лежит сама карта (он же каталог вывода), со слэшами вперёд.
    /// Так карта не тащит абсолютный путь машины и переносится между ОС; в
    /// проектном режиме сюда и так приходят пути из манифеста
    /// (<c>common/Модели.tbsl</c>), в однофайловом — считаем от каталога <c>--out</c>.
    /// </summary>
    public static string HintPath(string hintDirectory, string path)
        => Path.GetRelativePath(hintDirectory, path).Replace('\\', '/');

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
