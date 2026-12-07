# Rin Dialogue System

Диалоговая система со своим языком сценариев (`.dlg` / `.dlgh`). Ядро не зависит от UI: игра подключает свой интерфейс через два интерфейса.

## Установка

`Packages/manifest.json` проекта:

```json
"com.rin.dialoguesystem": "https://github.com/NotRindik/VisualNovelAsset.git?path=Packages/com.rin.dialoguesystem#v1.0.0"
```

`#v1.0.0` — тег версии. Без тега берётся последняя версия ветки по умолчанию.

## Сборки

| Сборка | Что внутри |
|---|---|
| `Rin.DialogueSystem` | Lexer, Parser, Interpreter, `DialogueSystem`, `ConversationManager`, команды, `VariableStore`, `DialoguePreloader` |
| `Rin.DialogueSystem.Editor` | Импортер `.dlg`/`.dlgh`, окно **Window → Dialogue System → Dialogue Editor** |
| `Rin.DialogueSystem.Tests` | EditMode-тесты (видны, если пакет добавлен в `testables`) |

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

```
import "std.dlgh"                    # только .dlgh из Resources/Dialogue Files/Headers/

narrator: "Реплика без плашки имени."
Raelin: "Привет, {$name}! У тебя {$gold * 2} монет."
"Строка без спикера - тоже narration."

narrator: "Ждёт клика{c} и очищает.{a} Ждёт клика и дописывает."
narrator: "Через секунду{wc 1} заменяется,{wa 0.5} дописывается."
narrator: "Экранирование: \"кавычки\", \{скобки}, \n перенос."

$gold = 10
$gold += 5                           # += -= *= /=, для строк += склеивает

if $gold > 10 && !$isBroke {
    narrator: "..."
} else if $gold == 0 {
    narrator: "..."
} else {
    narrator: "..."
}

while $i < 3 {
    $i += 1
}

choice "Пойдёшь?" {
    => "Да" { narrator: "..." }
    => "Нет" { narrator: "..." }
}

func Ask($question) {                # типы не указываются
    choice $question {
        => "Да" { return true }
        => "Нет" { return false }
    }
}
$answer = Ask("Чай?")

wait(1)!                             # ! - дождаться окончания команды
CreateCharacter("Raelin"), Raelin.Show()   # несколько вызовов через запятую
narrator: "..." [wait(0.5)]          # inline-команды после реплики
```

Функции с репликами и выбором можно вызывать в `$x = F()`, условиях, аргументах и `return`. Внутри текста реплики (`"{F()}"`) функция выполняется мгновенно и не может ждать игрока.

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
