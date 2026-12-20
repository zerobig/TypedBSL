using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Загружает метаданные (реквизиты, значения перечислений) из выгрузки Designer:
/// walk-up от каталога выгрузки до Configuration.xml, потом Catalogs/*.xml,
/// Documents/*.xml, Enums/*.xml.
///
/// Каталог выгрузки — поле <c>metadata</c> манифеста
/// (<see cref="ProjectContext.MetadataDirectory"/>), а если оно не задано —
/// walk-up от <see cref="ProjectContext.ManifestDirectory"/>.
///
/// Не ошибка, если Configuration.xml нет (single-file / тестовый проект):
/// Metadata = null, обогащение wildcard-PlatformType не выполняется.
/// </summary>
public sealed class LoadMetadataPass : IProjectPass
{
    public string Name => "Load Metadata";

    public ProjectPassResult Run(ProjectContext context)
    {
        var startDirectory = context.MetadataDirectory ?? context.ManifestDirectory;
        var index = MetadataLoader.LoadFromProject(startDirectory);
        if (index is not null)
            context.SetMetadata(index);
        return new ProjectPassResult(Array.Empty<Diagnostic>());
    }
}
