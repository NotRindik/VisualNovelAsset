# Rin Dialogue System

Диалоговая система со своим языком сценариев (`.dlg` / `.dlgh`). Ядро не зависит от UI: игра подключает свой интерфейс через два интерфейса.

## Установка

Нужен установленный [Git](https://git-scm.com/downloads): Unity скачивает пакет через него. После установки Git перезапусти Unity Hub и редактор, иначе Unity его не увидит.

### Через Package Manager

1. **Window → Package Manager**.
2. **+** в левом верхнем углу → **Install package from git URL...**
3. Вставить адрес и нажать **Install**:

```
https://github.com/NotRindik/VisualNovelAsset.git?path=Packages/com.rin.dialoguesystem#v1.2.0
```

### Через manifest.json

В `Packages/manifest.json` проекта, в блок `dependencies`:

```json
"com.rin.dialoguesystem": "https://github.com/NotRindik/VisualNovelAsset.git?path=Packages/com.rin.dialoguesystem#v1.2.0"
```

Unity скачает пакет при следующем фокусе редактора.

### Версии и обновление

- `#v1.2.0` в конце адреса — тег версии. Список версий и изменений — в `CHANGELOG.md`.
- Без тега берётся последняя версия ветки по умолчанию, и она может поменяться в любой момент. Для игры лучше всегда указывать тег.
- Обновиться — поменять тег в `manifest.json` (или переустановить по новому адресу). Unity записывает конкретный коммит в `Packages/packages-lock.json`, поэтому без смены тега пакет не обновится сам.
- Скачанный пакет лежит в `Library/PackageCache` и только для чтения. Чтобы править код пакета, склонируй репозиторий и подключи пакет локально: **+ → Install package from disk...** → `Packages/com.rin.dialoguesystem/package.json`.

### Тесты пакета

Чтобы тесты появились в **Window → General → Test Runner**, добавь пакет в `testables` в `manifest.json`:

```json
"testables": [ "com.rin.dialoguesystem" ]
```

## Сборки

| Сборка | Что внутри |
|---|---|
| `Rin.DialogueSystem` | Lexer, Parser, Interpreter, `DialogueSystem`, `ConversationManager`, команды, `VariableStore`, `DialoguePreloader` |
| `Rin.DialogueSystem.Editor` | Импортер `.dlg`/`.dlgh`, окно **Window → Dialogue System → Dialogue Editor** |
| `Rin.DialogueSystem.Tests` | EditMode-тесты (видны, если пакет добавлен в `testables`, см. выше) |

## Подключение к игре

1. Добавить на сцену объект с компонентом `DialogueSystem`. `CommandManager` добавится сам, если его нет.
2. Реализовать UI:

```csharp
public class MyDialogueUI : MonoBehaviour, IDialogueView
{
    public bool isBuilding { get; }
    public void OnConversationStarted() { }
    public void OnConversationEnded() { }
    public void BeginLine(string speaker, bool isNarrator) { }
    public void BuildText(string text, bool append) { }
    public void HurryUp() { }
    public void ForceComplete() { }
    public void ShowContinuePrompt() { }
    public void HideContinuePrompt() { }
}

public class MyChoiceUI : MonoBehaviour, IChoiceView
{
    public void ShowChoice(string title, IReadOnlyList<string> options, Action<int> onSelected) { }
}
```

View указывается в инспекторе `DialogueSystem`, через `SetDialogueView` / `SetChoiceView`, либо находится на сцене автоматически.

3. Передавать ввод игрока: `DialogueSystem.instance.OnUserPrompt_Next()`.
4. Запуск:

```csharp
DialogueSystem.instance.Say(textAsset);
DialogueSystem.instance.Enqueue(textAsset);
DialogueSystem.instance.StopConversation();
```

События: `onConversationStarted`, `onConversationEnded`, `onUserPrompt_Next`, `onPlayerPrompt_Next`.

### Параллельные разговоры

Главный разговор (`Say`, `OnUserPrompt_Next`, события выше) один. Для фоновой болтовни, которая идёт одновременно с ним, создаются отдельные разговоры:

```csharp
ConversationManager bark = DialogueSystem.instance.CreateConversation(myBarkView);
bark.autoAdvance = text => 1f + text.Length * 0.05f;   // без autoAdvance ждёт NotifyUserPrompt()
bark.onEnded += () => DialogueSystem.instance.ReleaseConversation(bark);
bark.Say(textAsset);
```

У каждого разговора свой интерпретатор и свой view. Переменные `VariableStore` общие. Команды останавливаются только у того разговора, который их запустил. `OnUserPrompt_Next()` листает только главный разговор, остальные — через `NotifyUserPrompt()`.

Функции, которые скрипт может вызывать как значения (`{Gold()}`, `$x = Gold()`):

```csharp
DialogueSystem.instance.RegisterValueFunction("Gold", args => inventory.gold);
```

Теги для имён и текста (`<player>`): `TagManager.RegisterTag("player", () => playerName);`

## Язык

Скрипты — текстовые файлы `.dlg` (разговор) и `.dlgh` (заголовок с общими функциями). Переносы строк и отступы не важны, блоки — в `{ }`. Комментарий — `#` до конца строки.

### Файлы и import

```
import "std.dlgh"
```

- Импортируются только `.dlgh` из `Resources/Dialogue Files/Headers/`, и только на верхнем уровне файла.
- В `.dlgh` на верхнем уровне разрешены только `func`, `import` и `default`. Реплики и логика — внутри `func`.
- Один и тот же заголовок подключается один раз, повторный `import` игнорируется. Две `func` с одним именем — ошибка.

### Реплики

```
Raelin: "Привет."                    # спикер: текст
narrator: "Описание без спикера."
"Строка без спикера - тоже narrator."
```

- Имя спикера — любое слово. `narrator` (регистр не важен) и строка без спикера идут во view с `isNarrator = true`.
- В тексте работают теги `TagManager`: `"Привет, <player>."`. Имя спикера тоже прогоняется через теги, но в скрипте это должно быть одно слово (буквы, цифры, `_`).

**Склейка.** Длинный текст можно разбить на несколько строк через `+`, это всё равно одна реплика. Куски склеиваются как есть, поэтому пробел на стыке ставится внутри кавычек. После `+` — только строка в кавычках.

```
Raelin: "Я долго думала, "
    + "что тебе сказать."
```

**Подстановки.** `{...}` внутри строки вычисляется и вставляется в текст:

```
Raelin: "У тебя {$gold} монет, это {$gold * 2} пирожков."
Raelin: "Тебя зовут {PlayerName()}."
```

**Темп печати.** Теги управляют тем, как view печатает текст:

| Тег | Что делает |
|---|---|
| `{c}` | ждёт нажатия, очищает текст, печатает дальше |
| `{a}` | ждёт нажатия, дописывает к уже напечатанному |
| `{wc 1}` | ждёт N секунд, очищает |
| `{wa 0.5}` | ждёт N секунд, дописывает |

**Экранирование:** `\"` кавычка, `\\` обратный слэш, `\{` и `\}` фигурные скобки, `\|` вертикальная черта, `\n` перенос строки, `\t` табуляция.

**Альтернативы.** Короткий выбор куска текста прямо в строке, варианты через `|`:

```
Scrapper: "{~Ну|Чего|Опять ты}? Говори."   # ~ случайно
Scrapper: "{&Эй|Слышь|Алло}!"              # & все по разу в случайном порядке, потом заново
Scrapper: "{>Ты кто?|А, это ты.|Ну?}"      # > по порядку, на последнем остаётся
Scrapper: "{~Ладно.|}"                     # пустой вариант - иногда ничего
```

Внутри вариантов работают подстановки и теги темпа. Прогресс `&` и `>` хранится в состоянии скрипта (см. ниже). Ключ — имя файла + текст вариантов, поэтому прогресс сбросится, только если поменять сам текст.

**Inline-команды** после реплики выполняются, когда реплика напечатана:

```
Raelin: "Подожди..." [wait(0.5)] [PlaySound("door")]
```

### Значения и выражения

- Числа (`10`, `0.5`), строки (`"текст"`), `true` / `false`. Тип не объявляется, переменная хранит что угодно.
- `+` складывает числа, а если хоть одна сторона строка — склеивает.
- `? :` вычисляет только выбранную ветку.

Операторы, от слабого к сильному:

| Операторы | |
|---|---|
| `a ? b : c` | условие |
| `\|\|` | или |
| `&&` | и |
| `==` `!=` | равно, не равно |
| `<` `>` `<=` `>=` | сравнение чисел |
| `+` `-` | |
| `*` `/` | |
| `!` `-` | не, минус перед значением |

```
$title = $gold > 100 ? "богачка" : "нищенка"
Raelin: "{$met ? "Опять ты." : "Ты кто?"}"
```

### Переменные

```
$gold = 10
$gold += 5                           # += -= *= /=; для строк += склеивает
default $metScrapper = false
```

- Переменные глобальные и общие для всех разговоров (`VariableStore`). Их же видит и меняет C#.
- Прочитать переменную, которой ещё нет, — ошибка. Для флагов используй `default`: он создаёт переменную, только если её ещё нет, и не затирает значение из сейва или из игры.
- `default` верхнего уровня срабатывают до начала скрипта, поэтому их можно писать в любом месте файла. Удобно собрать все флаги в общий `.dlgh`: там `default` применяются при импорте.
- `+=` и остальные составные операторы требуют, чтобы переменная уже существовала.

### Условия и циклы

```
if $gold > 10 && !$isBroke {
    Raelin: "..."
} else if $gold == 0 {
    Raelin: "..."
} else {
    Raelin: "..."
}

while $i < 3 {
    $i += 1
    if $i == 2 { break }             # выйти из ближайшего while / choice loop
}
```

`while` останавливается с ошибкой после 100 000 итераций — защита от бесконечного цикла. `break` вне цикла или через границу `func` — ошибка парсера.

### Choice

```
choice "Пойдёшь?" {
    => "Да" { Raelin: "Тогда идём." }
    => "Нет" { Raelin: "Как хочешь." }
}
```

- Заголовок — любое выражение. `choice ""` — без заголовка, view решает, как это показать.
- После выбранной ветки скрипт идёт дальше, за блоком `choice`.

**Условие варианта** пишется слева от `=>`: вариант виден, только если условие истинно. Если скрыты все варианты, choice пропускается (warning в консоль).

```
choice "" {
    HasItem("key") => "Отдать ключ" { ... }
    $gold >= 10    => "Купить" { ... }
                   => "Уйти" { ... }
}
```

**Меню, которое возвращается.** `loop` после ветки показывает choice снова. `once` — вариант пропадает после выбора, в том числе в следующих разговорах. `break` выходит из меню.

```
choice "" loop {
    once => "Про отца"   { ... }
    once => "Про свалку" { ... }
    once $metKira => "Про Киру" { ... }   # once ставится перед условием
         => "Уйти"       { break }
}
```

- `loop` заканчивается на `break`, на `return` или когда не осталось видимых вариантов.
- `once` запоминается в состоянии скрипта. Ключ — имя файла + текст варианта, или позиция, если текст не простая строка. Два `once`-варианта с одинаковым текстом в одном файле делят одну отметку.
- Не делай `once` у варианта выхода, иначе в следующем разговоре из меню будет не выйти.
- `break` во вложенном обычном choice выходит из внешнего `loop`.

### Случайные и сменяющиеся ветки

```
random {
    30% $isNight => { Scrapper: "Темно, как в баке." }   # шанс и условие, оба необязательны
    20%          => { Scrapper: "Чего уставилась?" }
}                                                         # в остальных 50% ничего не происходит

shuffle {                            # каждый вариант по разу в случайном порядке, потом новый круг
    => { Scrapper: "Ну?" }
    => { Scrapper: "Опять ты." }
}

sequence greet {                     # по порядку, на последнем остаётся
    => { Scrapper: "Ты кто такая?" }
    => { Scrapper: "А, это ты." }
}
```

Шансы в `random`:

- `N%` — шанс варианта. Варианты без процента поровну делят то, что осталось до 100%: `60% => A`, `=> B`, `=> C` дают B и C по 20%.
- Если у всех вариантов есть процент и сумма меньше 100, в остаток ничего не происходит.
- Сумма больше 100% — ошибка в Dialogue Editor. В игре проценты пропорционально ужимаются до 100 (60/60/30/100 → 24/24/12/40) и пишется warning.
- Вариант с ложным условием отдаёт свой шанс поровну остальным подходящим. Шанс тишины от этого не растёт.
- `random` честно следует процентам и может выбрать один вариант два раза подряд. Без повторов — это `shuffle`.

В `shuffle` и `sequence` процентов нет, только условия: вариант с ложным условием пропускается. Прогресс хранится в состоянии скрипта. Ключ — имя файла + позиция блока. Если дать блоку имя (`sequence greet { }`), ключ — имя файла + имя, и прогресс не сбросится, когда выше в файле добавится текст.

### Функции

```
func Ask($question) {                # параметры с $, типы не указываются
    choice $question {
        => "Да" { return true }
        => "Нет" { return false }
    }
}

$answer = Ask("Чай?")
if Ask("Идём?") { ... }
```

- `return` возвращает любое значение или ничего. Вне `func` — ошибка.
- Параметры локальные. Новая переменная, присвоенная внутри `func`, — глобальная.
- Функции с репликами и choice можно вызывать в присваивании, условиях, аргументах и `return`: скрипт подождёт игрока. Внутри текста реплики (`"{F()}"`) функция выполняется мгновенно и не может показывать реплики или ждать.
- Глубина вызовов ограничена 256 — защита от бесконечной рекурсии.

**Запасные функции.** Если игра зарегистрировала функцию с тем же именем (`RegisterValueFunction`) или команду (`CommandManager`), вызывается игровая, а `func` из скрипта служит запасным вариантом. Так диалог работает и без игры: в тестах и при прогоне.

```
# std.dlgh
func HasItem($id) { return true }
```

### Вызовы и команды

```
wait(1)                              # команда из CommandManager
wait(1)!                             # ! - дождаться, пока команда закончится
CreateCharacter("Raelin"), Raelin.Show()   # несколько вызовов через запятую
Raelin.MoveTo(1, 2)                  # команда подбазы через точку
```

- Имя без `func` в скрипте ищется среди функций игры, потом среди команд `CommandManager`.
- Команды не возвращают значение, поэтому их нельзя использовать внутри выражений, только отдельной строкой или в `[ ]` после реплики.
- Нажатие игрока во время `cmd()!` останавливает команду.

### Состояние скрипта и сейвы

Прогресс `shuffle`, `sequence`, `{&…}`, `{>…}` и отметки `once` хранятся в `VariableStore`, в базе `dlgstate`. Они попадают в `CaptureState` вместе с остальными переменными, поэтому при сохранении через `VariableStore` они переживают перезапуск игры.

### Ключевые слова

`if`, `else`, `while`, `choice`, `func`, `return`, `import`, `true`, `false`, `random`, `shuffle`, `sequence` зарезервированы, так называть функции и спикеров нельзя.

`default`, `loop`, `once`, `break` особые только на своём месте и остаются обычными именами: `once()` или спикер `break:` работают.

## Команды

Встроенные: `wait(seconds)`, `load("file")` (`-e true` — в очередь), `changescene(index)`, `PreloadFile("file")`.

Свои команды:

```csharp
public class CMD_MyCommands : CMD_DatabaseExtension
{
    new public static void Extend(CommandDatabase database)
    {
        database.AddCommand("heal", new Action<string>(amount => player.Heal(int.Parse(amount))));
        database.AddCommand("fadeout", new Func<string[], IEnumerator>(FadeOut));
    }
}
```

Расширения находятся автоматически во всех сборках.

## Переменные и сохранения

```csharp
VariableStore.CreateVariable("hp", 0, () => player.hp, v => player.hp = v);   // linked: не сохраняется
VariableStoreData data = VariableStore.CaptureState();                        // [Serializable], подходит для JsonUtility
VariableStore.RestoreState(data);
```

Из C# к переменной другой базы обращаются через точку: `VariableStore.TryGetValue("quest.stage", out var v)`.

Или реализовать `IVariableStorePersistence` и вызывать `VariableStore.Save(impl)` / `VariableStore.Load(impl)`. Игровые переменные регистрировать до загрузки.

## Предзагрузка

При `Say`/`Enqueue` ядро обходит дерево скрипта и передаёт константные аргументы вызовов подписчикам:

```csharp
DialoguePreloader.Register("createcharacter", args => LoadCharacterAsync(args[0]));
```

Файлы из `load("next")` предзагружаются автоматически, вручную — `PreloadFile("next")`.

## Структура Resources

```
Resources/Dialogue Files/            # .dlg для load(...) и PreloadFile(...)
Resources/Dialogue Files/Headers/    # .dlgh для import
```

## Совместимость

Unity 6000.0+. Работает с отключённым Domain Reload: статика сбрасывается при входе в Play mode.
