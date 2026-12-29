using TypedBsl.Compiler.Packages;
using Xunit;

/// <summary>
/// <c>contentHash</c> пакета: детерминизм (порядок обхода, переводы строк),
/// зависимость от путей, вложенные каталоги и кириллица в именах файлов.
/// </summary>
public class ContentHashTests
{
    private sealed class TempDir : IDisposable
    {
        public string Root { get; }

        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-hash-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public void Write(string relative, string content)
        {
            var full = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void WriteBytes(string relative, byte[] content)
        {
            var full = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Hash_Has_Sha256_Prefix()
    {
        using var dir = new TempDir();
        dir.Write("typedbsl.json", """{ "version": 2, "modules": [] }""");

        var hash = ContentHash.Compute(dir.Root);

        Assert.StartsWith("sha256:", hash);
        Assert.Equal(64 + "sha256:".Length, hash.Length);
    }

    [Fact]
    public void Empty_Directory_Hash_Is_Sha256_Of_Nothing()
    {
        using var dir = new TempDir();

        Assert.Equal(
            "sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            ContentHash.Compute(dir.Root));
    }

    [Fact]
    public void Same_Content_Same_Hash_Regardless_Of_Creation_Order()
    {
        using var first = new TempDir();
        first.Write("typedbsl.json", """{ "version": 2, "modules": [] }""");
        first.Write("src/Zod.tbsl", "Функция Схема(): Строка Экспорт Возврат \"x\"; КонецФункции");

        using var second = new TempDir();
        // Файлы создаются в обратном порядке: обход файловой системы не
        // гарантирует порядок, поэтому хеш не должен от него зависеть.
        second.Write("src/Zod.tbsl", "Функция Схема(): Строка Экспорт Возврат \"x\"; КонецФункции");
        second.Write("typedbsl.json", """{ "version": 2, "modules": [] }""");

        Assert.Equal(ContentHash.Compute(first.Root), ContentHash.Compute(second.Root));
    }

    [Fact]
    public void Different_Content_Different_Hash()
    {
        using var first = new TempDir();
        first.Write("Zod.tbsl", "Функция A() КонецФункции");

        using var second = new TempDir();
        second.Write("Zod.tbsl", "Функция B() КонецФункции");

        Assert.NotEqual(ContentHash.Compute(first.Root), ContentHash.Compute(second.Root));
    }

    [Fact]
    public void Path_Is_Part_Of_Hash()
    {
        using var first = new TempDir();
        first.Write("Zod.tbsl", "Функция A() КонецФункции");

        using var second = new TempDir();
        second.Write("Ядро.tbsl", "Функция A() КонецФункции");

        // Содержимое то же, путь другой — хеши обязаны различаться, иначе
        // подмену файла в пакете никто не заметит.
        Assert.NotEqual(ContentHash.Compute(first.Root), ContentHash.Compute(second.Root));
    }

    [Fact]
    public void Nested_Directories_And_Cyrillic_Paths_Are_Hashed()
    {
        using var withNested = new TempDir();
        withNested.Write("общее/Ядро/Типы.tbsl", "Функция A() КонецФункции");

        using var flat = new TempDir();
        flat.Write("общее/ЯдроТипы.tbsl", "Функция A() КонецФункции");

        Assert.NotEqual(ContentHash.Compute(withNested.Root), ContentHash.Compute(flat.Root));
    }

    [Fact]
    public void Line_Endings_Are_Normalized()
    {
        using var lf = new TempDir();
        lf.Write("Zod.tbsl", "Функция A(): Число Экспорт\n    Возврат 1;\nКонецФункции\n");

        using var crlf = new TempDir();
        crlf.Write("Zod.tbsl", "Функция A(): Число Экспорт\r\n    Возврат 1;\r\nКонецФункции\r\n");

        // Архив GitHub отдаёт LF, а рабочая копия Windows — CRLF: хеш один.
        Assert.Equal(ContentHash.Compute(lf.Root), ContentHash.Compute(crlf.Root));
    }

    [Fact]
    public void Binary_Files_Are_Hashed_As_Is()
    {
        using var first = new TempDir();
        first.WriteBytes("data.bin", new byte[] { 0x00, 0x61, (byte)'\r', (byte)'\n' });

        using var second = new TempDir();
        second.WriteBytes("data.bin", new byte[] { 0x00, 0x61, (byte)'\n' });

        // Нормализация переводов строк — только для текста; бинарник с нулевым
        // байтом в начале сравнивается побайтно.
        Assert.NotEqual(ContentHash.Compute(first.Root), ContentHash.Compute(second.Root));
    }

    [Fact]
    public void Include_Filter_Skips_Files()
    {
        using var first = new TempDir();
        first.Write("typedbsl.json", """{ "version": 2, "modules": [] }""");
        first.Write(".typedbsl/packages/прочее/1.0.0/typedbsl.json", """{ "modules": [] }""");

        using var second = new TempDir();
        second.Write("typedbsl.json", """{ "version": 2, "modules": [] }""");

        // Автор пакета хеширует только закоммиченное: рабочий мусор не должен
        // менять contentHash.
        var include = new Func<string, bool>(rel => !rel.StartsWith(".typedbsl/", StringComparison.Ordinal));

        Assert.Equal(
            ContentHash.Compute(second.Root, include),
            ContentHash.Compute(first.Root, include));
        Assert.NotEqual(
            ContentHash.Compute(second.Root),
            ContentHash.Compute(first.Root));
    }
}
