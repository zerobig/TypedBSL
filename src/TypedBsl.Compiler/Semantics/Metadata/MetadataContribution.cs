namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Вклад метаданных (PKG-7a): папка с объектами конфигурации в раскладке
/// выгрузки Designer (<c>Catalogs/*.xml</c>, <c>Documents/*.xml</c>, …), которую
/// проект или пакет приносит в конфигурацию потребителя. Объявляется в манифесте
/// полем <c>provides.metadata</c> (у проекта — своя, у пакета — из
/// <c>package.Directory</c>); читается <see cref="MetadataLoader.LoadMerged"/>
/// вместе с выгрузкой потребителя.
/// </summary>
/// <param name="Directory">Абсолютный путь к папке вклада.</param>
/// <param name="DeclaredPath">Путь, как он записан в манифесте (<c>provides.metadata</c>).</param>
/// <param name="Origin">
/// Источник вклада — им подписаны диагностики: «Вклад проекта», «Вклад пакета
/// zod-1c 0.5.0».
/// </param>
public sealed record MetadataContribution(string Directory, string DeclaredPath, string Origin);