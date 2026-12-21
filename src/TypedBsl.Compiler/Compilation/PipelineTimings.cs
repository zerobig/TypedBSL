using System.Diagnostics;
using System.Text;

namespace TypedBsl.Compiler.Compilation;

/// <summary>
/// P3-19: замеры времени по этапам компиляции. Нужны, чтобы на вопрос «почему
/// долго?» был ответ «вот этап, вот миллисекунды», а не догадки: конвейер
/// большой (17 проходов + разбор + кодогенерация), и на файле в тысячи строк
/// тормозит всегда что-то одно.
///
/// Объект опциональный: <c>null</c> — замеры не собираются (обычный путь без
/// накладных расходов, кроме одного null-check на этап). Этапы с одинаковым
/// именем суммируются (в проекте проход идёт по каждому модулю — в таблице
/// одна строка с пометкой «xN»). Потокобезопасно: LSP меряет из разных потоков.
/// </summary>
public sealed class PipelineTimings
{
    /// <summary>Один этап: имя, суммарное время и число замеров.</summary>
    public sealed record Stage(string Name, long Milliseconds, int Count);

    private readonly List<Stage> _stages = new();
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public IReadOnlyList<Stage> Stages
    {
        get
        {
            lock (_lock) return _stages.ToList();
        }
    }

    /// <summary>Сумма всех этапов. Для этапов «верхнего уровня» (фазы проекта,
    /// разбор+проходы одного файла) это и есть общее время работы.</summary>
    public long TotalMs
    {
        get
        {
            lock (_lock) return _stages.Sum(s => s.Milliseconds);
        }
    }

    /// <summary>Добавить замер. Одинаковые имена складываются.</summary>
    public void Add(string name, long milliseconds)
    {
        lock (_lock)
        {
            if (_index.TryGetValue(name, out var i))
            {
                var prev = _stages[i];
                _stages[i] = prev with { Milliseconds = prev.Milliseconds + milliseconds, Count = prev.Count + 1 };
            }
            else
            {
                _index[name] = _stages.Count;
                _stages.Add(new Stage(name, milliseconds, 1));
            }
        }
    }

    /// <summary>Измерить действие и записать этап.</summary>
    public T Measure<T>(string name, Func<T> action)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            return action();
        }
        finally
        {
            sw.Stop();
            Add(name, sw.ElapsedMilliseconds);
        }
    }

    /// <summary>Измерить действие и записать этап.</summary>
    public void Measure(string name, Action action)
        => Measure<object?>(name, () => { action(); return null; });

    /// <summary>Текстовая таблица этапов (для CLI <c>--timings</c> и логов LSP).</summary>
    public string Format(string? title = null)
    {
        var rows = Stages;
        var sb = new StringBuilder();
        if (title is not null) sb.Append(title).Append('\n');

        // Разделители — ASCII: консоль Windows бывает в cp866, где `─` и `×`
        // не представимы (получилось бы `?`).
        var width = Math.Max(rows.Count == 0 ? 0 : rows.Max(r => r.Name.Length), "Итого".Length);
        foreach (var r in rows)
        {
            var count = r.Count > 1 ? $"  x{r.Count}" : "";
            sb.Append("  ").Append(r.Name.PadRight(width))
              .Append("  ").Append($"{r.Milliseconds,7}").Append(" мс")
              .Append(count).Append('\n');
        }
        sb.Append("  ").Append(new string('-', width))
          .Append("  ").Append(new string('-', 7)).Append('\n');
        sb.Append("  ").Append("Итого".PadRight(width))
          .Append("  ").Append($"{TotalMs,7}").Append(" мс").Append('\n');
        return sb.ToString();
    }
}
