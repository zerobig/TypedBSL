using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

public sealed class PassContext
{
    private readonly Dictionary<System.Type, object?> _slots = new();

    public bool IsStrict { get; }

    /// <summary>Module kind; может быть переопределён control comment'ом.</summary>
    public ModuleKind ModuleKind { get; private set; }

    public MethodContext ModuleDefaultContext => ModuleKind.DefaultContext();
    public bool EmitDirectives => ModuleKind.EmitsDirectives();

    /// <summary>Сырой текст источника; используется control-comment-парсером.</summary>
    public string? SourceText { get; }

    /// <summary>Контекст проекта. Не null — project-режим.</summary>
    public ProjectContext? Project { get; }

    /// <summary>
    /// Имя модуля-диспетчера. Не null — runtime-режим для текущего модуля:
    /// лямбды материализуются с префиксом имени модуля и Экспортом, диспетчер
    /// не генерируется локально, а живёт в указанном модуле.
    /// Формат: "__typedbsl_runtime_server[&lt;суффикс проекта&gt;]" /
    /// "__typedbsl_runtime_client[&lt;суффикс проекта&gt;]" (см.
    /// <see cref="GeneratedNames.ServerRuntimeModule"/>).
    /// null — single-file или модуль формы, лямбды и диспетчер локальные.
    /// </summary>
    public string? DispatcherModuleName { get; }

    /// <summary>
    /// Модуль — только объявления (<c>.d.tbsl</c>, <c>external: true</c>):
    /// тел у методов нет по определению. Влияет на lint: правила про тела
    /// (нет <c>Возврат</c>, недостижимый код, code smells) не применяются,
    /// правила уровня сигнатур и bsldoc — применяются.
    /// </summary>
    public bool DeclarationsOnly { get; }

    public PassContext(
        bool isStrict = false,
        ModuleKind moduleKind = ModuleKind.Server,
        string? sourceText = null,
        ProjectContext? project = null,
        string? dispatcherModuleName = null,
        bool declarationsOnly = false)
    {
        IsStrict = isStrict;
        ModuleKind = moduleKind;
        SourceText = sourceText;
        Project = project;
        DispatcherModuleName = dispatcherModuleName;
        DeclarationsOnly = declarationsOnly;
    }

    public void OverrideModuleKind(ModuleKind kind) => ModuleKind = kind;

    public void Set<T>(T value) where T : class => _slots[typeof(T)] = value;

    public T? Get<T>() where T : class
        => _slots.TryGetValue(typeof(T), out var v) ? v as T : null;

    public bool TryGet<T>(out T value) where T : class
    {
        if (_slots.TryGetValue(typeof(T), out var v) && v is T t)
        {
            value = t;
            return true;
        }
        value = null!;
        return false;
    }
}
