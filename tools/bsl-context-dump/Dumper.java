import com.github._1c_syntax.bsl.context.PlatformContextGrabber;
import com.github._1c_syntax.bsl.context.api.*;
import com.github._1c_syntax.bsl.context.platform.PlatformGlobalContext;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.*;

/**
 * Генератор артефактов платформы 1С для TypedBSL из модели
 * <a href="https://github.com/1c-syntax/bsl-context">1c-syntax/bsl-context</a>.
 *
 * <p>Читает справку платформы (hbk) через bsl-context и пишет два файла схемы v3:
 * <ul>
 *   <li>{@code platform-types.json} — контексты типов (классы, коллекции, перечисления);</li>
 *   <li>{@code platform-functions.json} — глобальные функции, свойства и события.</li>
 * </ul>
 *
 * <p>Запуск (из корня репозитория, JDK ≥ 21):
 * <pre>
 * java -Dfile.encoding=UTF-8 -cp "tools\bsl-context-dump\lib\*;tools\bsl-context-dump" Dumper ^
 *   "C:\Program Files\1cv8\8.5.1.1302\bin" "src\TypedBsl.Compiler\Semantics\Platform"
 * </pre>
 *
 * <p>Схема и обоснования — {@code docs/experiments/platform-data-bsl-context.md} (§6).
 * Ручные правки поверх артефакта — только в {@code platform-overrides.json}
 * (слой политики TypedBSL, §11.8). Сгенерированные файлы править нельзя:
 * перегенерация их перезапишет.
 */
public class Dumper {

    /** Источник данных — пишется в JSON полем {@code source}. */
    private static final String SOURCE = "bsl-context 0.11.0";

    /** Маркер «дублирующегося» имени в справке 1С: {@code Имя#&^@^%&*^#1}. */
    private static final String DUP_MARK = "#&^@^%&*^#";

    /** Префикс видов объектов метаданных: «{@code ОбъектМетаданных: Справочник}». */
    private static final String METADATA_OBJECT = "ОбъектМетаданных";

    // ───────────── состояние прохода ─────────────

    private static final Map<String, TypeAcc> types = new LinkedHashMap<>();
    private static final Set<String> genericBases = new TreeSet<>();
    private static final Set<String> plainNames = new TreeSet<>();
    private static int primitives, keywords, skippedDuplicates, skippedEmpty, merged;

    public static void main(String[] args) throws Exception {
        if (args.length < 2) {
            System.err.println("usage: Dumper <1cv8 bin dir> <output dir>");
            System.exit(2);
        }
        var bin = Path.of(args[0]);
        var out = Path.of(args[1]);
        Files.createDirectories(out);

        long t0 = System.currentTimeMillis();
        var grabber = PlatformContextGrabber.fromPlatformBin(bin);
        grabber.parse();
        long t1 = System.currentTimeMillis();

        var provider = grabber.getProvider();
        var platform = platformVersion(bin);

        Files.writeString(out.resolve("platform-types.json"),
            typesJson(provider.getContexts(), platform), StandardCharsets.UTF_8);
        Files.writeString(out.resolve("platform-functions.json"),
            functionsJson(provider.getGlobalContext(), platform), StandardCharsets.UTF_8);

        System.out.println(stats(t1 - t0, platform));
        var clash = new TreeSet<>(genericBases);
        clash.retainAll(plainNames);
        if (!clash.isEmpty())
            System.out.println("WARNING: generic/plain name clash: " + String.join(", ", clash));
    }

    /** Версия платформы — по каталогу установки ({@code ...\1cv8\8.5.1.1302\bin}). */
    private static String platformVersion(Path bin) {
        var p = bin.toAbsolutePath().normalize();
        if ("bin".equalsIgnoreCase(String.valueOf(p.getFileName())) && p.getParent() != null)
            p = p.getParent();
        return String.valueOf(p.getFileName());
    }

    /**
     * Накопитель контекста: bsl-context отдаёт несколько контекстов с одинаковыми
     * именами («ЭлементыФормы» — коллекция и класс, «ИспользованиеТекущейСтроки» —
     * два перечисления, пустышка + полный «Расширение элементов управления…»),
     * поэтому одноимённые контексты склеиваются, а не перезаписывают друг друга.
     */
    private static final class TypeAcc {
        String name;
        String alias = "";
        String kind;
        String since = "";
        String deprecated = "";
        String valueType = "";
        final Map<String, String> methods = new LinkedHashMap<>();
        final Map<String, String> properties = new LinkedHashMap<>();
        final Map<String, String> events = new LinkedHashMap<>();
        final Map<String, String> ctors = new LinkedHashMap<>();
        final Map<String, String> formParams = new LinkedHashMap<>();
        final Map<String, String> values = new LinkedHashMap<>();
        final List<String> collectionElements = new ArrayList<>();
        boolean forEach, indexAccess;

        boolean isEnum() { return "enum".equals(kind); }
    }

    // ───────────── platform-types.json ─────────────

    private static String typesJson(List<Context> contexts, String platform) {
        for (var c : contexts) collect(c);

        var entries = new ArrayList<String>();
        for (var acc : types.values())
            entries.add(acc.isEnum() ? enumJson(acc) : typeJson(acc));

        var sb = new StringBuilder();
        sb.append("{\n");
        sb.append("\"version\": 3,\n");
        sb.append("\"platform\": ").append(json(platform)).append(",\n");
        sb.append("\"source\": ").append(json(SOURCE)).append(",\n");
        sb.append("\"types\": [\n");
        sb.append(String.join(",\n", entries));
        sb.append("\n]\n}\n");
        return sb.toString();
    }

    private static void collect(Context c) {
        if (c.kind() == ContextKind.PRIMITIVE_TYPE) { primitives++; return; }
        if (c.kind() == ContextKind.LANGUAGE_KEYWORD) { keywords++; return; }

        var name = norm(c.name().getName());
        if (name.isEmpty()) { skippedEmpty++; return; }
        var lt = name.indexOf('<');
        if (lt >= 0) genericBases.add(name.substring(0, lt).trim().replaceAll("\\.$", ""));
        else plainNames.add(name);

        var kind = kindOf(c);
        var acc = types.get(name);
        if (acc == null) {
            acc = new TypeAcc();
            acc.name = name;
            acc.kind = kind;
            types.put(name, acc);
        } else {
            merged++;
            if ("collection".equals(acc.kind) && "class".equals(kind)) acc.kind = "class";
        }

        if (acc.alias.isEmpty()) acc.alias = norm(c.name().getAlias());
        if (acc.since.isEmpty() && c.sinceVersion() != null) acc.since = c.sinceVersion();
        if (acc.deprecated.isEmpty() && c.deprecatedSinceVersion() != null)
            acc.deprecated = c.deprecatedSinceVersion();

        if (c instanceof ContextEnum ce) {
            collectEnum(acc, ce);
        } else if (c instanceof ContextType ct) {
            if (c instanceof ContextCollection cc) collectCollection(acc, cc);
            collectType(acc, ct);
        }
    }

    private static void collectEnum(TypeAcc acc, ContextEnum ce) {
        if (acc.valueType.isEmpty())
            ce.valueType().ifPresent(vt -> acc.valueType = normType(vt.getName()));
        for (var v : ce.values()) {
            var vn = norm(v.name().getName());
            if (vn.isEmpty()) { skippedEmpty++; continue; }
            acc.values.putIfAbsent(vn, vn);
        }
    }

    private static void collectCollection(TypeAcc acc, ContextCollection cc) {
        for (var e : cc.collectionElementTypes()) {
            var t = normType(e.name().getName());
            if (!t.isEmpty() && !acc.collectionElements.contains(t))
                acc.collectionElements.add(t);
        }
        if (cc.supportsForEach()) acc.forEach = true;
        if (cc.supportsIndexAccess()) acc.indexAccess = true;
    }

    private static void collectType(TypeAcc acc, ContextType ct) {
        for (var m : ct.methods()) {
            var name = norm(m.name().getName());
            if (name.isEmpty()) { skippedEmpty++; continue; }
            if (acc.methods.containsKey(name)) { skippedDuplicates++; continue; }
            acc.methods.put(name, methodJson(m, name));
        }
        for (var p : ct.properties()) {
            var name = norm(p.name().getName());
            if (name.isEmpty()) { skippedEmpty++; continue; }
            var t = normType(typeNames(p.types()));
            acc.properties.putIfAbsent(name, t.isEmpty() ? "Любое" : t);
        }
        for (var e : ct.events()) {
            var name = norm(e.name().getName());
            if (!name.isEmpty()) acc.events.putIfAbsent(name, name);
        }
        for (var ctor : ct.constructors()) {
            // В справке у конструктора нет своего имени — оно равно имени типа.
            var name = norm(ctor.name().getName());
            if (name.isEmpty()) name = acc.name;
            var prms = paramsJson(ctor.parameters());
            acc.ctors.putIfAbsent(name + prms,
                "{\"name\": " + json(name) + ", \"params\": " + prms + "}");
        }
        for (var fp : ct.formParameters()) {
            var name = norm(fp.name().getName());
            if (name.isEmpty()) continue;
            var t = normType(typeNames(fp.types()));
            acc.formParams.putIfAbsent(name, "{\"name\": " + json(name)
                + ", \"type\": " + json(t.isEmpty() ? "Любое" : t)
                + ", \"key\": " + fp.isKey() + "}");
        }
    }

    private static String typeJson(TypeAcc acc) {
        var fields = new ArrayList<String>();
        fields.add("\"name\": " + json(acc.name));
        addAlias(fields, acc.alias);
        fields.add("\"kind\": " + json(acc.kind));
        addLifecycle(fields, acc.since, acc.deprecated);
        if (!acc.collectionElements.isEmpty())
            fields.add("\"collectionElements\": " + jsonArr(acc.collectionElements));
        if (acc.forEach) fields.add("\"forEach\": true");
        if (acc.indexAccess) fields.add("\"indexAccess\": true");
        fields.add("\"methods\": " + block("[", "]", new ArrayList<>(acc.methods.values())));
        fields.add("\"properties\": " + objectBlock(acc.properties));
        fields.add("\"events\": " + jsonArr(new ArrayList<>(acc.events.keySet())));
        if (!acc.ctors.isEmpty())
            fields.add("\"constructors\": " + block("[", "]", new ArrayList<>(acc.ctors.values())));
        if (!acc.formParams.isEmpty())
            fields.add("\"formParameters\": "
                + block("[", "]", new ArrayList<>(acc.formParams.values())));
        return "{\n" + String.join(",\n", fields) + "\n}";
    }

    private static String enumJson(TypeAcc acc) {
        var fields = new ArrayList<String>();
        fields.add("\"name\": " + json(acc.name));
        addAlias(fields, acc.alias);
        fields.add("\"kind\": \"enum\"");
        addLifecycle(fields, acc.since, acc.deprecated);
        if (!acc.valueType.isEmpty()) fields.add("\"valueType\": " + json(acc.valueType));
        fields.add("\"values\": " + jsonArr(new ArrayList<>(acc.values.keySet())));
        return "{\n" + String.join(",\n", fields) + "\n}";
    }

    private static String kindOf(Context c) {
        return switch (c.kind()) {
            case PRIMITIVE_TYPE -> "primitive";
            case TYPE -> "class";
            case COLLECTION -> "collection";
            case ENUM -> "enum";
            default -> c.kind().name();
        };
    }

    // ───────────── методы и параметры ─────────────

    /** Строка типа из списка контекстов: {@code "Строка | Неопределено"}. */
    private static String typeNames(List<Context> list) {
        var sb = new StringBuilder();
        for (var t : list) {
            var n = t.name() == null ? null : t.name().getName();
            if (n == null || n.isEmpty()) continue;
            if (sb.length() > 0) sb.append(" | ");
            sb.append(n);
        }
        return sb.toString();
    }

    private static String methodJson(ContextMethod m, String name) {
        var f = new ArrayList<String>();
        f.add("\"name\": " + json(name));
        addAlias(f, m.name().getAlias());
        if (m.sinceVersion() != null && !m.sinceVersion().isEmpty())
            f.add("\"since\": " + json(m.sinceVersion()));
        if (m.isAsync()) f.add("\"async\": true");

        var sig = m.signatures().isEmpty() ? null : m.signatures().get(0);
        f.add("\"params\": " + (sig == null ? "[]" : paramsJson(sig.parameters())));
        var ret = normType(typeNames(m.returnValues()));
        f.add("\"return\": " + json(ret.isEmpty() ? "Неопределено" : ret));

        if (m.signatures().size() > 1) {
            var sigs = new ArrayList<String>();
            for (var s : m.signatures())
                sigs.add("{\"name\": " + json(norm(s.name().getName()))
                    + ", \"params\": " + paramsJson(s.parameters()) + "}");
            f.add("\"signatures\": [" + String.join(", ", sigs) + "]");
        }
        return "{" + String.join(", ", f) + "}";
    }

    private static String paramsJson(List<ContextSignatureParameter> ps) {
        var parts = new ArrayList<String>();
        for (var p : ps) {
            var f = new ArrayList<String>();
            f.add("\"name\": " + json(norm(p.name().getName())));
            addAlias(f, p.name().getAlias());
            var t = normType(typeNames(p.types()));
            f.add("\"type\": " + json(t.isEmpty() ? "Любое" : t));
            if (!p.isRequired()) f.add("\"optional\": true");
            if (!p.defaultValue().isEmpty()) f.add("\"default\": " + json(p.defaultValue()));
            if (p.isVariadic()) f.add("\"variadic\": true");
            parts.add("{" + String.join(", ", f) + "}");
        }
        return "[" + String.join(", ", parts) + "]";
    }

    // ───────────── platform-functions.json ─────────────

    private static String functionsJson(PlatformGlobalContext global, String platform) {
        var functions = new ArrayList<String>();
        var props = new ArrayList<String>();
        var gEvents = new ArrayList<String>();
        var seenProps = new HashSet<String>();
        var seenEvents = new HashSet<String>();

        if (global != null) {
            var seenFn = new HashSet<String>();
            for (var m : global.methods()) {
                var name = norm(m.name().getName());
                if (name.isEmpty() || !seenFn.add(name)) { skippedDuplicates++; continue; }
                functions.add(methodJson(m, name));
            }
            for (var p : global.properties()) {
                var name = norm(p.name().getName());
                if (name.isEmpty() || !seenProps.add(name)) continue;
                var f = new ArrayList<String>();
                f.add("\"name\": " + json(name));
                addAlias(f, p.name().getAlias());
                var t = normType(typeNames(p.types()));
                f.add("\"type\": " + json(t.isEmpty() ? "Любое" : t));
                props.add("{" + String.join(", ", f) + "}");
            }
            collectGlobalEvents(global.applicationEvents(), gEvents, seenEvents);
            collectGlobalEvents(global.ordinaryApplicationEvents(), gEvents, seenEvents);
            collectGlobalEvents(global.sessionModuleEvents(), gEvents, seenEvents);
            collectGlobalEvents(global.externalConnectionModuleEvents(), gEvents, seenEvents);
        }

        var sb = new StringBuilder();
        sb.append("{\n");
        sb.append("\"version\": 3,\n");
        sb.append("\"platform\": ").append(json(platform)).append(",\n");
        sb.append("\"source\": ").append(json(SOURCE)).append(",\n");
        sb.append("\"functions\": ").append(block("[", "]", functions)).append(",\n");
        sb.append("\"globalProperties\": ").append(block("[", "]", props)).append(",\n");
        sb.append("\"globalEvents\": ").append(block("[", "]", gEvents)).append("\n");
        sb.append("}\n");
        return sb.toString();
    }

    private static void collectGlobalEvents(
            List<ContextEvent> list, List<String> parts, Set<String> seen) {
        for (var e : list) {
            var name = norm(e.name().getName());
            if (name.isEmpty() || !seen.add(name)) continue;
            var f = new ArrayList<String>();
            f.add("\"name\": " + json(name));
            addAlias(f, e.name().getAlias());
            var sig = e.signatures().isEmpty() ? null : e.signatures().get(0);
            f.add("\"params\": " + (sig == null ? "[]" : paramsJson(sig.parameters())));
            parts.add("{" + String.join(", ", f) + "}");
        }
    }

    // ───────────── отчёт ─────────────

    private static String stats(long millis, String platform) {
        int classes = 0, collections = 0, enums = 0, enumValues = 0;
        int methods = 0, properties = 0, events = 0, ctors = 0, formParameters = 0;
        for (var acc : types.values()) {
            if (acc.isEnum()) { enums++; enumValues += acc.values.size(); continue; }
            if ("collection".equals(acc.kind)) collections++; else classes++;
            methods += acc.methods.size();
            properties += acc.properties.size();
            events += acc.events.size();
            ctors += acc.ctors.size();
            formParameters += acc.formParams.size();
        }
        var sb = new StringBuilder();
        sb.append("platform: ").append(platform).append(" (").append(SOURCE).append(")\n");
        sb.append("parse time (ms): ").append(millis).append('\n');
        sb.append("types: class=").append(classes).append(" collection=").append(collections)
          .append(" enum=").append(enums).append(" (values=").append(enumValues).append(")\n");
        sb.append("skipped: primitive=").append(primitives).append(" keyword=").append(keywords)
          .append(" duplicates=").append(skippedDuplicates).append(" empty=").append(skippedEmpty)
          .append(" merged contexts=").append(merged).append('\n');
        sb.append("members: methods=").append(methods).append(" properties=").append(properties)
          .append(" events=").append(events).append(" constructors=").append(ctors)
          .append(" formParameters=").append(formParameters).append('\n');
        sb.append("generic contexts: ").append(genericBases.size()).append('\n');
        return sb.toString();
    }

    // ───────────── нормализация имён ─────────────

    /** Имя члена/значения: без маркера дубля ({@code #&^@^%&*^#1}) и HTML-энтитей. */
    private static String norm(String s) {
        if (s == null) return "";
        s = unescapeHtml(s);
        var dup = s.indexOf(DUP_MARK);
        if (dup > 0) s = s.substring(0, dup);
        s = s.trim();
        // Двоеточие в имени («ОбъектМетаданных: Справочник») грамматикой TypedBSL
        // не допускается — вид объекта метаданных пишется через точку.
        var prefix = METADATA_OBJECT + ":";
        if (s.startsWith(prefix))
            s = METADATA_OBJECT + "." + s.substring(prefix.length()).trim();
        return s;
    }

    /** Строка типа: union через {@code " | "}, каждый сегмент нормализован. */
    private static String normType(String s) {
        if (s == null) return "";
        var parts = new ArrayList<String>();
        for (var raw : s.split("\\|")) {
            var t = norm(raw);
            // «Произвольный» в данных платформы — то же «любой тип», но в языке
            // TypedBSL он называется «Любое» (иначе имя всплывало бы в подсказках
            // и диагностиках типом, которого нет в грамматике).
            if (t.equals("Произвольный")) t = "Любое";
            if (!t.isEmpty()) parts.add(t);
        }
        return String.join(" | ", parts);
    }

    private static String unescapeHtml(String s) {
        if (s.indexOf('&') < 0) return s;
        return s.replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"")
                .replace("&#39;", "'").replace("&nbsp;", " ").replace("&amp;", "&");
    }

    private static void addAlias(List<String> fields, String alias) {
        var a = norm(alias);
        if (!a.isEmpty()) fields.add("\"name_en\": " + json(a));
    }

    private static void addLifecycle(List<String> fields, String since, String deprecated) {
        if (since != null && !since.isEmpty()) fields.add("\"since\": " + json(since));
        if (deprecated != null && !deprecated.isEmpty())
            fields.add("\"deprecated\": " + json(deprecated));
    }

    // ───────────── JSON ─────────────

    /** Многострочный массив: по элементу на строку; пустой — {@code []}. */
    private static String block(String open, String close, List<String> parts) {
        if (parts.isEmpty()) return open + close;
        return open + "\n" + String.join(",\n", parts) + "\n" + close;
    }

    /** Объект «имя → строка типа»: по свойству на строку; пустой — {@code {}}. */
    private static String objectBlock(Map<String, String> entries) {
        if (entries.isEmpty()) return "{}";
        var parts = new ArrayList<String>();
        for (var e : entries.entrySet()) parts.add(json(e.getKey()) + ": " + json(e.getValue()));
        return "{\n" + String.join(",\n", parts) + "\n}";
    }

    private static String jsonArr(List<String> xs) {
        return "[" + xs.stream().map(Dumper::json).collect(java.util.stream.Collectors.joining(", ")) + "]";
    }

    private static String json(String s) {
        if (s == null) return "null";
        var sb = new StringBuilder("\"");
        for (int i = 0; i < s.length(); i++) {
            char ch = s.charAt(i);
            switch (ch) {
                case '"' -> sb.append("\\\"");
                case '\\' -> sb.append("\\\\");
                case '\n' -> sb.append("\\n");
                case '\r' -> sb.append("\\r");
                case '\t' -> sb.append("\\t");
                default -> {
                    if (ch < 0x20) sb.append(String.format("\\u%04x", (int) ch));
                    else sb.append(ch);
                }
            }
        }
        return sb.append('"').toString();
    }
}
