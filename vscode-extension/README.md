# TypedBSL for VS Code

Language support для `.tbsl` файлов: hover, completion, diagnostics.

## Требования

Language Server публикуется **self-contained** (`.NET Runtime` не требуется).
Бинарники лежат в `bin/<target>/`, где `<target>` — платформа VS Code
(`win32-x64`, `linux-x64`, `darwin-x64`, `darwin-arm64`).

## Сборка расширения

Один `.vsix` на платформу (через `--target` + кастомный `.vscodeignore`,
исключающий чужие `bin/<target>/`):

```bash
# self-contained сервер под все платформы (папки — vsce-таргеты)
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r win-x64   --self-contained true -p:PublishSingleFile=true -o bin/win32-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o bin/linux-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r osx-x64   --self-contained true -p:PublishSingleFile=true -o bin/darwin-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o bin/darwin-arm64

npm ci
npm run compile

# упаковка per-platform
targets="win32-x64 linux-x64 darwin-x64 darwin-arm64"
for target in $targets; do
  {
    cat .vscodeignore
    echo ".vscodeignore.*"
    for other in $targets; do
      [ "$other" = "$target" ] || echo "bin/$other/**"
    done
  } > ".vscodeignore.$target"
  npx @vscode/vsce package --target "$target" --ignoreFile ".vscodeignore.$target" \
    --out "typedbsl-$target.vsix"
done
```

## Возможности

- Hover: тип выражения под cursor
- Completion: после `.` — члены типа; в expression — locals/params/functions
- Diagnostics: ошибки компиляции (type mismatch, exhaustive, etc.)