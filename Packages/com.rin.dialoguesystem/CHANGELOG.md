# Changelog

## [Unreleased]

### Added
- Line tags `@name` after a dialogue line, a choice option or a choice title. Known flags (`Parser.KnownFlags`, now `plain`) go to `LineTags.Flags`, any other tag is the line id (`LineTags.Id`). Two ids on one line or a repeated id in a file are parse errors.
- `once` keys and `{&…}`/`{>…}` keys use the line id when there is one, so editing the text or renaming the file keeps the progress.
- `ConversationManager.CurrentLine` and `CurrentChoice` expose the running line and choice with their tags.
- `DialogueSystem.LineTranslator` replaces the text of a line, option or title by its id; `Parser.ParseText` parses translated text. A translation with an error falls back to the original text with a warning.
- `LineTags.TextSpans` keep where the text of a line sits in the source; editor API `DlgLineCatalog` lists every line with an id, its kind, speaker and raw text (for translation tables and tools).
- `ILineTagsView`: a dialogue view that implements it gets the line tags (`@plain`, id) right before `BeginLine`.
- Marks inside text: `{=text}` (always readable) and `{#ID text}` (explicit concept, for homonyms). They reach the view as `<plain>…</plain>` and `<word=ID>…</word>`; `DialogueMarkup` builds and strips them. Marks work in translations; a mark inside a mark, segment tags and a bare `|` inside are parse errors. The Dialogue Editor highlights them.
- `DialogueSystem.FileResolver` swaps a whole dialogue file before it is parsed (`Say`/`Enqueue` of a `TextAsset`, also the `load` command and `ConversationManager.Say`), for scenes whose structure differs per language. `LineTags.Source` holds the file name of the line.
- Dialogue Editor assigns project-unique ids to lines, options and non-empty titles on save, shows ids faded and flags as tags. **Tools → Dialogue → Assign Line IDs In All Files** does it for every `.dlg`/`.dlgh`.

### Changed

- A line without a speaker is said by the last speaker named in this dialogue, not by the narrator. The narrator speaks such a line only at the very start of a dialogue or after `narrator:`.

### Fixed
- Dialogue Editor: after a domain reload the window kept its old buffer even when the file had changed on disk, and the next save overwrote the change. Now an unchanged buffer reloads from disk, and saving over a file changed outside the editor asks first.
- The `StringEnd` token had the column of the string text instead of the closing quote.

## [1.2.0] - 2026-12-07

### Added
- Text of a dialogue or narration line can be split into several literals joined with `+`: `Beth: "Я была " + "живой"`. The parts form one line and may sit on separate rows.
- Choice options can have a condition: `HasItem("key") => "Give the key" { ... }`. Options with a false condition are hidden; a choice with every option hidden is skipped.
- `random`, `shuffle` and `sequence` blocks. `random` options take an optional chance (`30% => { ... }`); options without one share the rest, the remainder up to 100% is silence, and a false condition gives its chance to the other options. `shuffle` plays every option once per round, `sequence` goes in order and stays on the last one. Their progress is stored in `VariableStore` (database `dlgstate`); a block can be named (`sequence intro { }`) to keep it when the block moves.
- `Parser.ParseSource` / `ParseImportFile` take a source name; `DialogueSystem.Parse` passes the file name.
- `Interpreter.NextRandom` to replace the random source.
- Dialogue Editor: error when the chances of a `random` add up to more than 100%; highlighting and snippets for the new keywords.

- `default $var = value`: creates a variable only if it doesn't exist yet. Top-level defaults apply before the script runs; allowed in `.dlgh` headers.
- `choice ... loop { }` shows the choice again after each branch; `once` options disappear after they are picked and stay hidden in later conversations (stored in `dlgstate`); `break` leaves `while` and `choice ... loop`.
- Inline alternatives in text: `{~a|b}` random, `{&a|b}` shuffle, `{>a|b}` sequence. `\|` and `\}` escapes.
- Conditional expression `cond ? a : b`; only the chosen branch is evaluated.
- Fallback functions: a value function registered by the game, or a `CommandManager` command for statements, takes priority over a script `func` with the same name.
- `CommandManager.HasCommand(name)`.

### Changed
- `random`, `shuffle` and `sequence` are now keywords. `default`, `loop`, `once` and `break` are only special in their positions and stay usable as names.

## [1.1.0] - 2026-12-07

### Added
- Parallel conversations: `DialogueSystem.CreateConversation(view, choiceView)` / `ReleaseConversation`. Each conversation has its own interpreter, view and events and runs alongside the main one.
- `ConversationManager.autoAdvance` (`Func<string, float>`): wait N seconds instead of waiting for the player. For barks and ambient chatter.
- `ConversationManager.onStarted` / `onEnded`, `NotifyUserPrompt()`, `Say(TextAsset)` / `Say(string)`.
- `CommandManager.ExecuteFor(owner, ...)`, `StopProcess(CoroutineWrapper)`, `StopAllProcesses(owner)`.

### Changed
- A conversation stops only the command processes it started. Before, the end of any line stopped every running command.
- Value functions registered through `DialogueSystem.RegisterValueFunction` apply to all conversations.

## [1.0.0] - 2026-11-28

### Added
- Scripting language `.dlg` / `.dlgh`: lexer, parser, AST interpreter.
- `func` with dynamically typed `return`, `while`, `if / else if / else`, `choice` with `=>` options, `import` of headers.
- UI-independent API: `IDialogueView`, `IChoiceView`, conversation events.
- Commands with automatic discovery of `CMD_DatabaseExtension` across assemblies and sub-command resolvers.
- `VariableStore` save/load: `CaptureState`, `RestoreState`, `IVariableStorePersistence`.
- `DialoguePreloader`: AST-based preloading, automatic preloading of `load(...)` targets, `PreloadFile` command.
- Dialogue Editor window (UI Toolkit): highlighting, diagnostics, autocompletion, snippets, zoom, undo/redo.
- EditMode tests.
