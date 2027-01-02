using System.Collections.Concurrent;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Память об именах объектов метаданных по <c>uuid</c> (PKG-7h).
///
/// <c>uuid</c> объекта не меняется при переименовании — ни в выгрузке Designer,
/// ни в EDT. Значит, по нему видно, что объект именно переименован, а не удалён
/// и создан заново. Это нужно быстрой правке «Обновить ссылки»: ссылки в XML
/// записаны по имени (<c>cfg:CatalogRef.Номенклатура</c>), и после
/// переименования объекта они битые — а новое имя для замены взять неоткуда.
///
/// Память — на время работы сервера: переименование, сделанное до его запуска,
/// не увидеть (для таких ссылок остаётся диагностика без правки).
/// </summary>
public sealed class MetadataRenames
{
    private sealed class Snapshot
    {
        /// <summary><c>uuid</c> → (вид, имя) на прошлом чтении метаданных проекта.</summary>
        public Dictionary<string, (string Kind, string Name)> ByUuid { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>«Вид|СтароеИмя» → НовоеИмя.</summary>
        public Dictionary<string, string> Renames { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly ConcurrentDictionary<string, Snapshot> _snapshots =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Запомнить имена объектов проекта (по <c>uuid</c>): объект с тем же
    /// <c>uuid</c>, но другим именем — переименован. Вызывается на каждом чтении
    /// метаданных проекта (<see cref="ProjectLoader"/>).
    /// </summary>
    /// <param name="projectKey">Ключ проекта — путь манифеста.</param>
    public void Observe(string projectKey, MetadataIndex? index)
    {
        if (index is null || string.IsNullOrEmpty(projectKey)) return;

        var snapshot = _snapshots.GetOrAdd(projectKey, _ => new Snapshot());
        lock (snapshot)
        {
            foreach (var entity in index.Entities.Values)
            {
                if (string.IsNullOrEmpty(entity.Uuid)) continue;

                if (!snapshot.ByUuid.TryGetValue(entity.Uuid!, out var previous))
                {
                    snapshot.ByUuid[entity.Uuid!] = (entity.Kind, entity.Name);
                    continue;
                }

                // Вид тот же (uuid в чужом виде — не переименование, а совпадение
                // или переделка объекта): в замену ссылок такой случай не берём.
                if (previous.Kind == entity.Kind && previous.Name != entity.Name)
                    snapshot.Renames[Key(entity.Kind, previous.Name)] = entity.Name;

                snapshot.ByUuid[entity.Uuid!] = (entity.Kind, entity.Name);
            }
        }
    }

    /// <summary>
    /// Новое имя объекта, если <paramref name="oldName"/> переименовано
    /// (<c>uuid</c> совпал, имя другое). Цепочка A → B → C разрешается до
    /// последнего имени. <c>null</c> — переименования не видели.
    /// </summary>
    public string? RenamedTo(string projectKey, string kind, string oldName)
    {
        if (!_snapshots.TryGetValue(projectKey, out var snapshot)) return null;

        lock (snapshot)
        {
            var current = oldName;
            for (var hops = 0; hops < 8; hops++)
            {
                if (!snapshot.Renames.TryGetValue(Key(kind, current), out var next)) break;
                current = next;
            }
            return current == oldName ? null : current;
        }
    }

    private static string Key(string kind, string name) => $"{kind}|{name}";

    /// <summary>
    /// Ключ проекта для памяти имён: путь манифеста, а без манифеста
    /// (single-file) — каталог выгрузки (<c>config:&lt;каталог&gt;</c>, как ключ
    /// кэша в <see cref="ProjectLoader"/>).
    /// </summary>
    public static string ProjectKey(ProjectContext project)
    {
        var manifest = Path.Combine(project.ManifestDirectory, "typedbsl.json");
        return File.Exists(manifest) ? manifest : "config:" + project.ManifestDirectory;
    }
}
