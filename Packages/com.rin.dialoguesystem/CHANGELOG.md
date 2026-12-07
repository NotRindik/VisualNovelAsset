# Changelog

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
