using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Platform;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P2-16c: <c>КоллекцияОбъектовМетаданных&lt;Вид&gt;</c> — коллекция объектов
/// метаданных одного вида (<c>Метаданные.Справочники</c>, <c>Метаданные.Документы</c>, ...).
///
/// В справке 1С все коллекции корня <c>Метаданные</c> — один тип
/// <c>КоллекцияОбъектовМетаданных</c>, элементы которого — объекты всех видов сразу
/// (<c>ОбъектМетаданных.Справочник | ОбъектМетаданных.Документ | …</c>). Из-за этого
/// <c>Метаданные.Справочники.Номенклатура</c> не типизировалось: непонятно,
/// справочник это или документ. Вид известен по имени корня-коллекции
/// (<see cref="MetadataKind.Root"/>), поэтому коллекция специализируется видом, а
/// элемент — <c>ОбъектМетаданных.Справочник</c>.
///
/// В рантайме это та же платформенная <c>КоллекцияОбъектовМетаданных</c>, поэтому
/// тип совместим с неспециализированным <see cref="NamedType"/> этого имени в обе
/// стороны — gradual, как <c>ТаблицаЗначений&lt;Record&gt;</c> ↔ <c>ТаблицаЗначений</c>
/// (см. <see cref="TypeCompat"/>).
/// </summary>
public sealed record MetadataCollectionType(MetadataKind Kind) : Type
{
    /// <summary>Имя типа в реестре платформы — одно для коллекций всех видов.</summary>
    public const string RegistryName = "КоллекцияОбъектовМетаданных";

    /// <summary>Тип элемента коллекции — вид объекта метаданных (<c>ОбъектМетаданных.Справочник</c>).</summary>
    public NamedType ElementType => new($"{MetadataObjectTypes.KindPrefix}{Kind.Prefix}");

    public override string ToString() => $"{RegistryName}<{ElementType.QualifiedName}>";
}