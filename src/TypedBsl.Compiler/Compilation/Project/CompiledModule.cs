using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Готовый BSL-код одного модуля.
///
/// <see cref="RelativePath"/> — путь для записи в <c>--out-dir</c>.
/// Для user-модулей — относительный путь исходника с заменой <c>.tbsl</c> → <c>.bsl</c>
/// (например, <c>common/Коллекции.bsl</c>). Для runtime-модулей — <c>Name + ".bsl"</c>
/// (плоско в корне вывода: <c>__typedbsl_runtime_server_&lt;суффикс проекта&gt;.bsl</c>).
///
/// <see cref="Map"/> — P5-2: карта строк «BSL → исходник» (пишется рядом с
/// <c>.bsl</c> файлом <c>&lt;имя&gt;.bsl.map</c>). <c>null</c>/пустая — у
/// runtime-модулей: их содержимое целиком сгенерировано, строк исходника у него
/// нет. <see cref="SourcePath"/> — относительный путь исходника (для подсказки
/// «source» в файле карты); <c>null</c> у runtime-модулей.
/// </summary>
public sealed record CompiledModule(
    string Name,
    ModuleKind Kind,
    string Code,
    string RelativePath,
    SourceMap? Map = null,
    string? SourcePath = null);
