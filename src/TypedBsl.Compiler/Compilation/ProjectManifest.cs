using System.Text.Json;
using System.Text.Json.Serialization;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

/// <summary>
/// Модель манифеста проекта: <c>typedbsl.json</c> в корне.
/// Читается <see cref="Project.LoadProjectPass"/>; создаётся и дополняется
/// <c>typedbsl --init</c> (<see cref="Project.ProjectInitializer"/>).
/// </summary>
public sealed class ProjectManifest
{
    /// <summary>Максимальная версия формата манифеста, которую понимает компилятор.</summary>
    public const int CurrentVersion = 3;

    /// <summary>
    /// Версия формата, в которой появилось поле <c>provides</c> (вклад
    /// метаданных, PKG-7a). Манифест с этим полем под версией меньше — ошибка
    /// загрузки: иначе вклад потерялся бы молча у старого typedbsl.
    /// </summary>
    public const int ProvidesVersion = 3;

    /// <summary>
    /// Версия формата, в которой появилось поле <c>dependencies</c> (PKG-1).
    /// <c>typedbsl add</c> поднимает манифест до неё, а не до
    /// <see cref="CurrentVersion"/>: поле <c>provides</c> в манифесте всё равно
    /// не появилось, незачем требовать от потребителя свежий typedbsl.
    /// </summary>
    public const int DependenciesVersion = 2;

    /// <summary>
    /// Минимальная версия формата; она же — версия манифеста без поля
    /// <c>version</c>. Версия 2 добавлена полем <c>dependencies</c>: старый
    /// typedbsl на таком манифесте падает с «Обновите typedbsl», а не читает
    /// его молча и не оставляет потребителя с «Переменная 'Zod' не определена».
    /// Версия 3 — полем <c>provides</c> (вклад метаданных, PKG-7a): по той же
    /// причине — старый typedbsl молча проигнорировал бы объекты, которые пакет
    /// приносит в конфигурацию, и потребитель получил бы «Обработки.Zod_Схема не
    /// найдена» вместо честного «Обновите typedbsl».
    /// </summary>
    public const int MinVersion = 1;

    /// <summary>
    /// Версия формата манифеста (не версия проекта). Манифест с версией новее
    /// <see cref="CurrentVersion"/> — ошибка загрузки (<see cref="Project.LoadProjectPass"/>),
    /// отсутствие поля трактуется как <see cref="MinVersion"/>.
    /// </summary>
    [JsonPropertyName("version")]
    public int Version { get; set; } = MinVersion;

    /// <summary>
    /// Необязательный путь к выгрузке конфигурации 1С (каталог с
    /// <c>Configuration.xml</c> — Designer, либо корень проекта/папка <c>src</c> с
    /// <c>Configuration/Configuration.mdo</c> — EDT) относительно каталога манифеста.
    /// Если не задан — поиск walk-up от каталога манифеста
    /// (<see cref="Project.LoadMetadataPass"/>).
    /// </summary>
    [JsonPropertyName("metadata")]
    public string? Metadata { get; set; }

    /// <summary>
    /// Необязательное имя проекта (например, имя библиотеки — <c>zod-1c</c>).
    /// Из него собирается суффикс имён генерируемых runtime-модулей
    /// (<c>__typedbsl_runtime_server_&lt;суффикс&gt;</c>, см.
    /// <see cref="GeneratedNames.ServerRuntimeModule"/>): у каждого проекта свой
    /// модуль-диспетчер, поэтому отдельно скомпилированные библиотека и её
    /// потребитель не перезаписывают диспетчеры друг друга в одной конфигурации
    /// 1С. Если поле не задано, суффиксом становится имя каталога манифеста.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Зависимости-пакеты: имя пакета → спецификация (диапазон версий каталога
    /// или локальный <c>path</c>). Выбранные версии и коммиты фиксируются в
    /// <c>typedbsl.lock.json</c>, исходники пакетов лежат в
    /// <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;/</c>; модули пакета
    /// компилируются вместе с модулями проекта (см.
    /// <see cref="Project.LoadProjectPass"/>). <c>null</c> — поля нет (в JSON не
    /// пишется); <c>package add</c> поднимает <c>version</c> манифеста до 2.
    /// </summary>
    [JsonPropertyName("dependencies")]
    public Dictionary<string, PackageDependency>? Dependencies { get; set; }

    /// <summary>
    /// Что проект (или пакет) **приносит** в конфигурацию потребителя (PKG-7a):
    /// вклад метаданных. Не путать с <see cref="Metadata"/> — это окружение, по
    /// которому типизируется сам проект. <c>null</c> — поля нет (в JSON не
    /// пишется).
    /// </summary>
    [JsonPropertyName("provides")]
    public ProvidesSpec? Provides { get; set; }

    [JsonPropertyName("modules")]
    public List<ModuleEntry> Modules { get; set; } = new();

    /// <summary>
    /// Необязательные сценарии тестов — скрипты OneScript (<c>.os</c>), пути
    /// относительно каталога манифеста. Их прогоняет <c>typedbsl test</c>:
    /// компилирует проект, раскладывает модули как библиотеку OneScript
    /// (<c>lib/&lt;Модуль&gt;.os</c>) и запускает каждый сценарий; код выхода
    /// сценария — вердикт (0 — прошёл). В компиляции (<c>--project</c>) поле не
    /// участвует. <c>null</c> — поле не задано (в JSON не пишется).
    /// </summary>
    [JsonPropertyName("tests")]
    public List<string>? Tests { get; set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        // Манифест правит человек, а не только `--init`: комментарии (`//`,
        // `/* … */`) и висячая запятая после последнего элемента списка —
        // обычная правка (как в `tsconfig.json`). По умолчанию
        // JsonSerializer падает на них, и весь проект «не загружается»
        // (LoadProjectPass → «Не удалось загрузить typedbsl.json»).
        // Пишется манифест при этом как строгий JSON — комментарии не
        // переносятся (Serialize их не порождает).
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Кириллица в путях/именах модулей — как есть, а не \uXXXX: манифест
        // пишется для людей (его создаёт `--init` и правит разработчик).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Необязательные поля (`external: false`, `kind: null`, `target: null`)
        // не пишем: иначе Save() засоряет манифест дефолтами у обычных модулей.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public static ProjectManifest Parse(string json)
        => JsonSerializer.Deserialize<ProjectManifest>(json, Options)
           ?? throw new InvalidOperationException("Манифест пуст.");

    public static ProjectManifest Load(string path)
        => Parse(File.ReadAllText(path));

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <summary>Записывает манифест обратно в файл (переформатирует JSON целиком).</summary>
    public void Save(string path) => File.WriteAllText(path, Serialize());

    /// <summary>
    /// Идемпотентно регистрирует внешнюю декларацию (<c>.d.tbsl</c>) в манифесте:
    /// запись с тем же <c>file</c> помечается <c>external: true</c> (недостающие
    /// поля дополняются), а если записи нет — добавляется новая. Повторный вызов
    /// с теми же данными ничего не меняет (E7: генератор не плодит дубликаты).
    /// </summary>
    /// <param name="file">Путь к декларации относительно <c>typedbsl.json</c>.</param>
    /// <param name="name">Имя общего модуля в 1С — им же идёт обращение
    /// <c>&lt;name&gt;.Метод(...)</c>.</param>
    /// <returns><c>true</c> — манифест изменён и его нужно сохранить.</returns>
    /// <exception cref="InvalidOperationException">
    /// Имя модуля уже занято другой записью: дубликат имён ломает загрузку проекта.
    /// </exception>
    public bool RegisterExternalDeclaration(
        string file, string name, string? kind = null, string? target = null)
    {
        var normalized = NormalizeFile(file);
        var existing = FindByFile(file);

        if (existing is not null)
        {
            var changed = false;
            if (!existing.External) { existing.External = true; changed = true; }
            if (string.IsNullOrEmpty(existing.Name)) { existing.Name = name; changed = true; }
            if (existing.Kind is null && kind is not null) { existing.Kind = kind; changed = true; }
            if (existing.Target is null && target is not null) { existing.Target = target; changed = true; }
            return changed;
        }

        var conflict = Modules.FirstOrDefault(
            m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (conflict is not null)
            throw new InvalidOperationException(
                $"Имя модуля '{name}' уже объявлено в typedbsl.json " +
                $"(файл: '{conflict.File}'). Имя внешней декларации должно совпадать " +
                "с именем общего модуля в 1С (`<name>.Метод(...)`).");

        Modules.Add(new ModuleEntry
        {
            File = normalized,
            Name = name,
            External = true,
            Kind = kind,
            Target = target,
        });
        return true;
    }

    /// <summary>Есть ли в манифесте запись для файла (пути сравниваются без учёта
    /// разделителей и регистра).</summary>
    public bool ContainsFile(string file) => FindByFile(file) is not null;

    private ModuleEntry? FindByFile(string file)
    {
        var normalized = NormalizeFile(file);
        return Modules.FirstOrDefault(
            m => NormalizeFile(m.File).Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Пути в манифесте — в POSIX-виде (<c>extern/_JSON.d.tbsl</c>),
    /// с точностью до регистра и разделителей.</summary>
    private static string NormalizeFile(string file)
    {
        var normalized = file.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized;
    }
}

public sealed class ModuleEntry
{
    /// <summary>Путь к .tbsl относительно manifest-файла.</summary>
    [JsonPropertyName("file")]
    public string File { get; set; } = "";

    /// <summary>
    /// server | client | server-common | client-common | object-module |
    /// manager-module | form.
    /// Если пусто — берётся из control comment или CLI.
    /// </summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    /// <summary>
    /// Имя модуля в 1С (config object name).
    /// Если пусто — берётся из control comment или из имени файла.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Config path для форм: <c>Документ.Заказ.Форма</c>.
    /// Используется только при kind=form для будущей генерации.
    /// </summary>
    [JsonPropertyName("config-path")]
    public string? ConfigPath { get; set; }

    /// <summary>
    /// Внешний модуль-декларация (<c>.d.tbsl</c>): только для анализа, не для
    /// кодогенерации и не для инъекции в конфигурацию (1С их не грузит).
    /// </summary>
    [JsonPropertyName("external")]
    public bool External { get; set; }

    /// <summary>Объект конфигурации, которому соответствует декларация (MVP: <c>CommonModule.&lt;Name&gt;</c>).</summary>
    [JsonPropertyName("target")]
    public string? Target { get; set; }

    /// <summary>
    /// Поставляется ли модуль потребителям пакета. <c>false</c> — служебный
    /// модуль библиотеки (пример, отладка): в проект потребителя не попадает.
    /// <c>null</c>/поля нет — поставляется (<c>true</c>); в самом проекте
    /// модуль обычный.
    /// </summary>
    [JsonPropertyName("publish")]
    public bool? Publish { get; set; }
}

/// <summary>
/// Поле <c>provides</c> манифеста (PKG-7a): что проект приносит в конфигурацию
/// потребителя. Пока один вид вклада — метаданные (<see cref="Metadata"/>);
/// сам объект, а не строка, чтобы следующие виды вкладов (формы, права)
/// добавлялись полями и не ломали уже написанные манифесты.
/// </summary>
public sealed class ProvidesSpec
{
    /// <summary>
    /// Путь к папке вклада метаданных относительно каталога манифеста: объекты
    /// конфигурации в раскладке выгрузки Designer (<c>Catalogs/*.xml</c>,
    /// <c>Documents/*.xml</c>, … — папки видов из <c>MetadataKind.All</c>), без
    /// <c>Configuration.xml</c>. Путь только **внутри** пакета: <c>..</c> и
    /// абсолютные пути — ошибка (в отличие от <see cref="ProjectManifest.Metadata"/>,
    /// где <c>../</c> — норма). <c>null</c> — вклада нет.
    /// </summary>
    [JsonPropertyName("metadata")]
    public string? Metadata { get; set; }
}
