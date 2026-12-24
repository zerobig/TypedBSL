using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// Контекст исполнения процедуры/функции в модуле 1С.
/// <see cref="Unknown"/> — директива не была указана явно; разрешается
/// <c>ResolveModuleContextPass</c>'ом в <c>ModuleDefaultContext</c>.
/// </summary>
public enum MethodContext
{
    Unknown,
    Server,
    Client,
    ServerNoContext,
    ClientOnServerNoContext,
}

public static class MethodContextExtensions
{
    /// <summary>
    /// Имя диспетчера лямбд этого контекста для вызова с
    /// <paramref name="argCount"/> аргументами (<c>__typedbsl_invoke_1</c>,
    /// <c>__typedbsl_invoke_1_client</c>, …). Server (и Unknown) — без суффикса;
    /// остальные — с суффиксом, чтобы клиентские и серверные лямбды не
    /// смешивались в одном диспетчере.
    /// </summary>
    public static string DispatcherName(this MethodContext ctx, int argCount)
        => GeneratedNames.WithContextSuffix(GeneratedNames.InvokeName(argCount), ctx.Suffix());

    /// <summary>
    /// Текст директивы для эмита. <c>null</c> для Server — в модуле формы это
    /// эквивалентно «без директивы», в общем серверном модуле директив нет.
    /// </summary>
    public static string? Directive(this MethodContext ctx) => ctx switch
    {
        MethodContext.Client => "&НаКлиенте",
        MethodContext.Server => "&НаСервере",
        MethodContext.ServerNoContext => "&НаСервереБезКонтекста",
        MethodContext.ClientOnServerNoContext => "&НаКлиентеНаСервереБезКонтекста",
        _ => null,
    };

    /// <summary>Короткий суффикс для имён helper-функций (для Server — пустая строка).</summary>
    public static string Suffix(this MethodContext ctx) => ctx switch
    {
        MethodContext.Client => "_client",
        MethodContext.ServerNoContext => "_server_nocontext",
        MethodContext.ClientOnServerNoContext => "_client_on_server_nocontext",
        _ => "",
    };

    /// <summary>
    /// Парсит текст директивы (то, что возвращает <c>GetText()</c> на узле
    /// <c>compilerDirective</c>): <c>"&amp;НаКлиенте"</c> → <see cref="MethodContext.Client"/>.
    /// Возвращает <see cref="MethodContext.Unknown"/>, если директива не про контекст
    /// (&amp;Перед, &amp;После, &amp;Вместо и т.п.).
    /// </summary>
    public static MethodContext Parse(string directiveText)
    {
        var t = directiveText.Replace("&", "").Trim().ToLowerInvariant();
        return t switch
        {
            "наклиенте" or "atclient" => MethodContext.Client,
            "насервере" or "atserver" => MethodContext.Server,
            "насерверебезконтекста" or "atservernocontext" => MethodContext.ServerNoContext,
            "наклиентенасерверебезконтекста" or "atclientatservernocontext"
                => MethodContext.ClientOnServerNoContext,
            _ => MethodContext.Unknown,
        };
    }
}
