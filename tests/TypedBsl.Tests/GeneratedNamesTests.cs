using TypedBsl.Compiler;
using Xunit;

/// <summary>
/// Имена генерируемых helper'ов: единственный источник — <see cref="GeneratedNames"/>.
/// Правило (AGENTS.md §5.2: «имена генерируемого кода — только через GeneratedNames,
/// не хардкодить строки в кодогенераторе/lowering'е») проверяется тестом, а не
/// дисциплиной: литерал <c>__typedbsl_*</c> вне <c>GeneratedNames.cs</c> — красный
/// тест, как и ручная сборка «константа + суффикс контекста».
/// </summary>
public class GeneratedNamesTests
{
    // ───────────── Record-хелперы ─────────────

    [Fact]
    public void Record_Helper_Names_Compose_From_Prefix()
    {
        Assert.Equal("__typedbsl_record_Точка", GeneratedNames.RecordHelperName("Точка", ""));
        Assert.Equal("__typedbsl_record_Точка_client", GeneratedNames.RecordHelperName("Точка", "_client"));

        Assert.Equal("__typedbsl_record_Точка_Сдвиг",
            GeneratedNames.RecordMethodHelperName("Точка", "Сдвиг"));
        Assert.Equal("__typedbsl_record_Точка_Сдвиг_client",
            GeneratedNames.RecordMethodHelperName("Точка", "Сдвиг", "_client"));
        Assert.Equal("__typedbsl_record_Точка_Сдвиг_server_nocontext",
            GeneratedNames.RecordMethodHelperName("Точка", "Сдвиг", "_server_nocontext"));
    }

    [Fact]
    public void Context_Suffix_Appends_To_Helper_Name()
    {
        Assert.Equal("__typedbsl_eto_tip_znch", GeneratedNames.EtoTipZnchName(""));
        Assert.Equal("__typedbsl_eto_tip_znch_client", GeneratedNames.EtoTipZnchName("_client"));
        Assert.Equal("__typedbsl_imya_tipa", GeneratedNames.ImyaTipaName(""));
        Assert.Equal("__typedbsl_imya_tipa_client", GeneratedNames.ImyaTipaName("_client"));

        Assert.Equal("__typedbsl_append_client",
            GeneratedNames.WithContextSuffix(GeneratedNames.Append, "_client"));
        // Пустой суффикс (серверный вариант) имя не меняет.
        Assert.Equal(GeneratedNames.StructSet,
            GeneratedNames.WithContextSuffix(GeneratedNames.StructSet, ""));
    }

    [Fact]
    public void Lambda_Names_Carry_Module_Tag_Only_In_Runtime_Mode()
    {
        Assert.Equal("__typedbsl_lambda_7", GeneratedNames.LambdaName(7));
        Assert.Equal("__typedbsl_make_lambda_7", GeneratedNames.MakeLambdaName(7));

        var tag = GeneratedNames.LambdaModuleTag("Модели");
        Assert.Equal("Модели__", tag);
        Assert.Equal("__typedbsl_lambda_Модели__7", GeneratedNames.LambdaName(7, tag));
        Assert.Equal("__typedbsl_make_lambda_Модели__7", GeneratedNames.MakeLambdaName(7, tag));
        // Префикс runtime-модуля собирается из той же метки.
        Assert.Equal("__typedbsl_lambda_Модели__", GeneratedNames.LambdaModulePrefix("Модели"));
    }

    // ───────────── Сторож: литералы только в GeneratedNames.cs ─────────────

    [Fact]
    public void No_Generated_Name_Literals_Outside_GeneratedNames()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        var literal = "\"" + GeneratedNames.Prefix;

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            if (Path.GetFileName(file).Equals("GeneratedNames.cs", StringComparison.OrdinalIgnoreCase)) continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("//", StringComparison.Ordinal)) continue;      // комментарий
                if (!line.Contains(literal, StringComparison.Ordinal)) continue;
                offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {line}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Литералы «__typedbsl_*» вне GeneratedNames.cs (используйте фабрики GeneratedNames):\n"
            + string.Join("\n", offenders));
    }

    // ───────────── инфраструктура ─────────────

    private static bool IsBuildOutput(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
           || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "examples", "tests", "typedbsl.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Корень репозитория не найден (искали examples/tests/typedbsl.json) от '{AppContext.BaseDirectory}'.");
    }
}
