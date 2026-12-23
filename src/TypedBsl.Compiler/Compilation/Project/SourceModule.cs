namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Модуль проекта, переданный компилятору текстом, а не файлом из
/// <c>typedbsl.json</c>. Нужен модулям, которых нет на диске: тестовый
/// фреймворк TypedBsl.Testing вшит в CLI и компилируется вместе с проектом —
/// иначе функциональные значения (действия кейсов) и раннер попали бы в разные
/// диспетчеры лямбд и не смогли бы вызывать друг друга.
/// </summary>
/// <param name="Name">Имя модуля (как поле <c>name</c> манифеста) — по нему к модулю обращаются.</param>
/// <param name="Kind">Вид модуля.</param>
/// <param name="SourceText">Исходный текст на TypedBSL.</param>
/// <param name="Lint">Проверять ли модуль правилами <c>--lint</c>. По умолчанию
/// нет: модуль не принадлежит проекту, и его замечания линтера (bsldoc и т.п.)
/// пользователю не адресованы.</param>
public sealed record SourceModule(string Name, ModuleKind Kind, string SourceText, bool Lint = false);
