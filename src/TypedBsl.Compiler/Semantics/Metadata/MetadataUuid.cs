using System.Security.Cryptography;
using System.Text;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Детерминированные <c>uuid</c> объектов вклада (PKG-7h): UUID версии 5
/// (RFC 4122, SHA-1) от имени пакета/каталога и пути объекта.
///
/// Зачем не случайный <see cref="Guid.NewGuid"/>: <c>uuid</c> — единственное, по
/// чему слияние вкладов (<see cref="MetadataLoader.LoadMerged"/>) отличает «тот же
/// объект» от «чужое имя». Случайный uuid у двух разработчиков одного пакета даст
/// два разных uuid для одного объекта, и merge веток превратится в
/// <c>metadata-contribution-conflict</c> у потребителя. Детерминированный —
/// одинаков у всех, не меняется между версиями пакета и воспроизводится на любой
/// машине (в т.ч. в CI), поэтому повторный <c>metadata add</c> ничего не ломает.
/// </summary>
public static class MetadataUuid
{
    /// <summary>
    /// Пространство имён TypedBSL для uuid вклада (фиксированное; менять нельзя —
    /// смена даст другие uuid у уже выпущенных пакетов и конфликт при обновлении).
    /// </summary>
    private static readonly Guid Namespace = new("6b3f8a52-0d1e-5b7c-9a41-2f7d9c0b1e63");

    /// <summary>
    /// uuid объекта: <c>uuid(«&lt;пакет&gt;/&lt;Kind&gt;.&lt;Имя&gt;»)</c>, например
    /// <c>zod-1c/Catalog.ЗдНастройки</c>. Имя пакета — поле <c>name</c> манифеста
    /// (или имя каталога манифеста), чтобы uuid не зависел от пути на диске.
    /// </summary>
    public static string Entity(string package, string kind, string name) => V5($"{package}/{kind}.{name}");

    /// <summary>
    /// uuid дочернего элемента (реквизит, значение перечисления):
    /// <c>uuid(«&lt;uuid объекта&gt;/&lt;имя&gt;»)</c> — тоже детерминированный, но
    /// уникальный в пределах объекта.
    /// </summary>
    public static string Child(string entityUuid, string name) => V5($"{entityUuid}/{name}");

    /// <summary>UUID версии 5 (SHA-1) от строки <paramref name="name"/>.</summary>
    private static string V5(string name)
    {
        var namespaceBytes = BigEndian(Namespace);
        var nameBytes = Encoding.UTF8.GetBytes(name);

        var input = new byte[namespaceBytes.Length + nameBytes.Length];
        namespaceBytes.CopyTo(input, 0);
        nameBytes.CopyTo(input, namespaceBytes.Length);

        var hash = SHA1.HashData(input);
        var bytes = hash.AsSpan(0, 16).ToArray();

        // Версия 5 и вариант RFC 4122 — как требует UUID v5.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        return new Guid(bytes, bigEndian: true).ToString();
    }

    /// <summary>
    /// Байты <see cref="Guid"/> в порядке RFC 4122 (в .NET первые три поля —
    /// little-endian, а hash считается по «сетевым» байтам).
    /// </summary>
    private static byte[] BigEndian(Guid value)
    {
        var bytes = value.ToByteArray();
        Array.Reverse(bytes, 0, 4);
        Array.Reverse(bytes, 4, 2);
        Array.Reverse(bytes, 6, 2);
        return bytes;
    }
}
