namespace TypedBsl.Packages;

/// <summary>
/// Ошибка менеджера пакетов: сеть недоступна, пакета нет в каталоге, не
/// сошёлся <c>contentHash</c>, каталог не соответствует <c>typedbsl.lock.json</c>
/// (<c>--locked</c>) и т.п. Сообщение — готовый для человека текст: CLI печатает
/// его как есть и выходит с кодом 1 (docs/design/packages.md, §4).
/// </summary>
public sealed class PackageException : Exception
{
    public PackageException(string message) : base(message) { }

    public PackageException(string message, Exception innerException)
        : base(message, innerException) { }
}
