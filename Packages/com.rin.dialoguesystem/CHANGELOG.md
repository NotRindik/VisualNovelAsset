# Changelog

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
