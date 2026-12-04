# З чого почати

Коротка інструкція, як узяти задачу й довести її до кінця. Якщо щось незрозуміло — питай у чаті команди.

## 1. Знайди свою задачу

Відкрий [список своїх задач](https://github.com/greenyarik0505-jpg/windows-tools/issues/assigned/@me).

- Почни з мітки **`легко`** — так зрозумієш, як усе влаштовано.
- Бери **одну** задачу за раз. Нову — лише тоді, коли попередню змерджили.
- У кожній задачі є розділи: «Простими словами», «Що має побачити користувач», «Задача готова, коли» і «Як робити, крок за кроком».

## 2. Підготуй комп'ютер (один раз)

- Visual Studio 2022 з навантаженням **WinUI application development** або .NET 10 SDK.
- Git, а також увійти в GitHub CLI: `gh auth login`.
- Тримай проєкт **не** в теці OneDrive, наприклад у `C:\dev\windows-tools`. OneDrive псує файли `.git` і блокує збірку.

```powershell
git clone https://github.com/greenyarik0505-jpg/windows-tools.git C:\dev\windows-tools
cd C:\dev\windows-tools
dotnet build -c Debug -p:Platform=x64
```

## 3. Зроби задачу

1. Нова гілка від свіжого `main` (назва є в тексті задачі):
   ```powershell
   git switch main
   git pull
   git switch -c feat/audio-issue-49
   ```
2. Подивись [MODULE_GUIDE.md](MODULE_GUIDE.md): там на прикладі keep-awake показано, як влаштований модуль.
3. Зроби найпростішу версію, яка працює. Запусти програму (F5 у Visual Studio) і **натисни все руками**.
4. Допиши тест на логіку.
5. Перевір:
   ```powershell
   dotnet build -c Release -p:Platform=x64
   dotnet test -c Release -p:Platform=x64
   dotnet format --verify-no-changes
   ```

## 4. Відкрий PR

```powershell
git add -A
git commit -m "feat(audio): show per-app volume in the tray"
git push -u origin HEAD
gh pr create --fill
```

- Назва — англійською, у форматі `feat(модуль): що зроблено`.
- В описі: `Closes #49` (номер своєї задачі), що ти перевірив руками і скріншот.
- Один PR — одна задача. Маленький PR перевіряють швидко, великий — довго й болісно.

## 5. Золоті правила

- ❌ **Не закривай задачу руками.** Вона закриється сама, коли змерджать твій PR.
- ❌ **Не пиши `Closes #N`, якщо функцією не можна скористатися в програмі.** Заготовка — це `Refs #N`.
- ❌ **Не мерджи свій PR сам** — чекай рев'ю від іншої людини.
- ✅ **Код від AI-агента читай рядок за рядком.** Ти відповідаєш за кожен рядок у своєму PR.
- ✅ **Застряг більше ніж на годину — питай.** Це нормально і швидше, ніж мовчки сидіти.
