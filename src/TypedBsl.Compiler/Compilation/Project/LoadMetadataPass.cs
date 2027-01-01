using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Загружает метаданные (реквизиты, значения перечислений) из выгрузки конфигурации:
/// Designer (<c>Configuration.xml</c> + <c>Catalogs/*.xml</c>, <c>Documents/*.xml</c>, …)
/// или EDT (<c>src/&lt;Вид&gt;/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>, P5-21) — формат определяет
/// <see cref="MetadataLoader.LoadFromProject"/>.
///
/// Каталог выгрузки — поле <c>metadata</c> манифеста
/// (<see cref="ProjectContext.MetadataDirectory"/>), а если оно не задано —
/// walk-up от <see cref="ProjectContext.ManifestDirectory"/>.
///
/// PKG-7b: к выгрузке примешиваются вклады метаданных
/// (<see cref="ProjectContext.MetadataContributions"/>) — объекты, которые
/// приносят сам проект и его пакеты (<c>provides.metadata</c>). Слияние и
/// диагностики — в <see cref="MetadataLoader.LoadMerged"/>.
///
/// Не ошибка, если метаданных нет вовсе (single-file / тестовый проект):
/// Metadata = null, обогащение wildcard-PlatformType не выполняется.
/// </summary>
public sealed class LoadMetadataPass : IProjectPass
{
    public string Name => "Load Metadata";

    public ProjectPassResult Run(ProjectContext context)
    {
        var startDirectory = context.MetadataDirectory ?? context.ManifestDirectory;
        var result = MetadataLoader.LoadMerged(startDirectory, context.MetadataContributions);
        if (result.Index is not null)
            context.SetMetadata(result.Index);
        return new ProjectPassResult(result.Diagnostics);
    }
}
