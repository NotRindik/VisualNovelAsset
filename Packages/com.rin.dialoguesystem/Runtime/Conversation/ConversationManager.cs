using COMMANDS;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DIALOGUE.Lang;

namespace DIALOGUE
{
    public class ConversationManager
    {
        public const string NARRATOR_NAME = "narrator";

        private class ProgramRun
        {
            public bool finished;
        }

        private readonly DialogueSystem dialogueSystem;
        private readonly Func<IDialogueView> viewProvider;
        private readonly Func<IChoiceView> choiceViewProvider;
        private readonly Interpreter interpreter;
        private readonly Queue<List<Stmt>> dialogueQueue = new Queue<List<Stmt>>();

        private Coroutine process = null;
        private ProgramRun currentRun = null;
        private bool userPrompt = false;
        private bool conversationActive = false;
        private bool missingViewReported = false;
        private string lastBuiltText = string.Empty;
        private string lastSpeaker = null;

        public event Action onStarted;
        public event Action onEnded;

        public Func<string, float> autoAdvance;

        public bool isRunning => currentRun != null;
        public bool isConversationActive => conversationActive;
        public bool isWaitingOnAutoTimer { get; private set; } = false;
        public bool isWaitingOnUserInput { get; private set; } = false;
        public bool isWaitingOnChoice { get; private set; } = false;
        public DialogueStmt CurrentLine { get; private set; }
        public ChoiceStmt CurrentChoice { get; private set; }

        private IDialogueView view => viewProvider?.Invoke();
        private IChoiceView choiceView => choiceViewProvider?.Invoke();

        public ConversationManager(DialogueSystem dialogueSystem, Func<IDialogueView> viewProvider, Func<IChoiceView> choiceViewProvider)
        {
            this.dialogueSystem = dialogueSystem;
            this.viewProvider = viewProvider;
            this.choiceViewProvider = choiceViewProvider;

            interpreter = new Interpreter();
            interpreter.OnDialogue = ExecuteDialogueStmt;
            interpreter.OnChoice = ExecuteChoiceStmt;
            interpreter.ImportResolver = ResolveImport;
        }

        public void RegisterValueFunction(string name, Func<object[], object> function) => interpreter.RegisterValueFunction(name, function);

        private static string ResolveImport(string path)
        {
            List<string> lines = FileManager.ReadDialogHeaderAsset(path);
            if (lines == null)
                throw new InvalidOperationException(
                    $"Can't import '{path}' - header not found in Resources/{FilePaths.resources_dialogueHeadersFile}");

            return string.Join("\n", lines);
        }

        public void NotifyUserPrompt()
        {
            userPrompt = true;
            interpreter.NotifyUserPrompt();
        }

        public void Enqueue(List<Stmt> program)
        {
            if (program == null)
                return;

            DialoguePreloader.Preload(program);
            dialogueQueue.Enqueue(program);

            if (!isRunning)
                StartNextDialogue();
        }

        public Coroutine Say(TextAsset file) => StartConversation(DialogueSystem.Parse(dialogueSystem != null ? dialogueSystem.Resolve(file) : file));
        public Coroutine Say(string source, string sourceName = "<source>") => StartConversation(DialogueSystem.Parse(source, sourceName));

        public Coroutine StartConversation(List<Stmt> program)
        {
            if (program == null)
                return null;

            DialoguePreloader.Preload(program);
            StopProcess();

            return BeginProgram(program);
        }

        public void StopConversation()
        {
            if (!isRunning && !conversationActive)
                return;

            dialogueQueue.Clear();
            StopProcess();
            EndConversation();
        }

        private void StartNextDialogue()
        {
            if (dialogueQueue.Count == 0)
            {
                EndConversation();
                return;
            }

            BeginProgram(dialogueQueue.Dequeue());
        }

        private Coroutine BeginProgram(List<Stmt> program)
        {
            if (!conversationActive)
            {
                conversationActive = true;
                view?.OnConversationStarted();
                onStarted?.Invoke();
            }

            ProgramRun run = new ProgramRun();
            currentRun = run;

            Coroutine co = dialogueSystem.StartCoroutine(RunningProgram(program, run));

            if (!run.finished && currentRun == run)
                process = co;

            return co;
        }

        private void StopProcess()
        {
            if (process != null)
                dialogueSystem.StopCoroutine(process);

            process = null;
            currentRun = null;
            interpreter.Reset();
            userPrompt = false;
            isWaitingOnAutoTimer = false;
            isWaitingOnUserInput = false;
            isWaitingOnChoice = false;

            if (CommandManager.instance != null)
                CommandManager.instance.StopAllProcesses(interpreter);

            view?.HideContinuePrompt();
        }

        private void EndConversation()
        {
            if (!conversationActive)
                return;

            conversationActive = false;
            view?.OnConversationEnded();
            onEnded?.Invoke();
        }

        private IEnumerator RunningProgram(List<Stmt> program, ProgramRun run)
        {
            interpreter.Reset();
            userPrompt = false;
            lastSpeaker = null;

            Stack<IEnumerator> stack = new Stack<IEnumerator>();
            stack.Push(ExecuteProgram(program));
            bool failed = false;

            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                bool moved;

                try
                {
                    moved = top.MoveNext();
                }
                catch (Exception ex)
                {
                    Debug.LogError($"Dialogue script error: {ex.Message}\n{ex}");
                    failed = true;
                    break;
                }

                if (currentRun != run)
                    yield break;

                if (!moved)
                {
                    stack.Pop();
                    continue;
                }

                if (top.Current is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }

                yield return top.Current;
            }

            run.finished = true;

            if (currentRun != run)
                yield break;

            process = null;
            currentRun = null;

            if (failed)
            {
                dialogueQueue.Clear();
                StopProcess();
                EndConversation();
                yield break;
            }

            StartNextDialogue();
        }

        private IEnumerator ExecuteProgram(List<Stmt> program)
        {
            interpreter.RegisterFunctions(program);
            yield return interpreter.Execute(program);
        }

        private static string ResolveSpeaker(string speaker, out bool isNarrator)
        {
            if (string.IsNullOrEmpty(speaker))
            {
                isNarrator = true;
                return null;
            }

            speaker = TagManager.Inject(speaker);
            isNarrator = string.Equals(speaker, NARRATOR_NAME, StringComparison.OrdinalIgnoreCase);
            return speaker;
        }

        private IEnumerator ExecuteDialogueStmt(DialogueStmt stmt)
        {
            IDialogueView currentView = view;
            CurrentLine = stmt;
            if (!string.IsNullOrEmpty(stmt.Speaker))
                lastSpeaker = stmt.Speaker;
            string speaker = ResolveSpeaker(lastSpeaker, out bool isNarrator);

            if (currentView == null)
            {
                if (!missingViewReported)
                {
                    Debug.LogWarning("DialogueSystem has no IDialogueView - lines are only printed to the console.");
                    missingViewReported = true;
                }

                string text = TagManager.Inject(interpreter.EvaluateToString(Localize(stmt.Text, stmt.Tags)));
                Debug.Log(isNarrator ? text : $"{speaker}: {text}");

                foreach (CallExpr inline in stmt.InlineCommands)
                    yield return interpreter.RunCall(inline);

                yield break;
            }

            userPrompt = false;
            if (currentView is ILineTagsView tagged)
                tagged.SetLineTags(stmt.Tags);
            currentView.BeginLine(speaker, isNarrator);

            foreach (Interpreter.DialogueSegment segment in interpreter.SplitIntoSegments(Localize(stmt.Text, stmt.Tags)))
            {
                yield return WaitForSegmentSignal(currentView, segment);
                yield return BuildDialogue(currentView, segment.Text, segment.Append);
            }

            foreach (CallExpr inline in stmt.InlineCommands)
                yield return interpreter.RunCall(inline);

            yield return WaitForUserInput(currentView);

            if (CommandManager.instance != null)
                CommandManager.instance.StopAllProcesses(interpreter);
        }

        private readonly Dictionary<string, (string raw, InterpolatedStringExpr text)> translations = new Dictionary<string, (string raw, InterpolatedStringExpr text)>();

        private Expr Localize(Expr source, LineTags tags)
        {
            InterpolatedStringExpr text = source as InterpolatedStringExpr;
            return text != null ? Localize(text, tags) : source;
        }

        private InterpolatedStringExpr Localize(InterpolatedStringExpr source, LineTags tags)
        {
            Func<LineTags, string> translator = dialogueSystem != null ? dialogueSystem.LineTranslator : null;
            if (translator == null || tags == null || tags.Id == null)
                return source;

            string raw = translator(tags);
            if (raw == null)
                return source;

            if (translations.TryGetValue(tags.Id, out var cached) && cached.raw == raw)
                return cached.text;

            try
            {
                InterpolatedStringExpr parsed = Parser.ParseText(raw, tags.Id);
                translations[tags.Id] = (raw, parsed);
                return parsed;
            }
            catch (Exception e) when (e is ParseError || e is LexError)
            {
                Debug.LogWarning($"Translation of line '@{tags.Id}' has an error and the original text is shown: {e.Message}");
                translations.Remove(tags.Id);
                return source;
            }
        }

        private IEnumerator WaitForSegmentSignal(IDialogueView currentView, Interpreter.DialogueSegment segment)
        {
            switch (segment.Signal)
            {
                case "C":
                case "A":
                    yield return WaitForUserInput(currentView);
                    break;
                case "WC":
                case "WA":
                    isWaitingOnAutoTimer = true;
                    yield return new WaitForSeconds((float)segment.Delay);
                    isWaitingOnAutoTimer = false;
                    break;
            }
        }

        private IEnumerator ExecuteChoiceStmt(ChoiceStmt stmt)
        {
            string title = Interpreter.Stringify(interpreter.Evaluate(Localize(stmt.Title, stmt.TitleTags)));
            string[] options = stmt.Options.Select(o => Interpreter.Stringify(interpreter.Evaluate(Localize(o.Title, o.Tags)))).ToArray();

            IChoiceView currentChoiceView = choiceView;
            int selected;

            if (currentChoiceView == null)
            {
                Debug.LogWarning($"DialogueSystem has no IChoiceView - auto-picking the first option for '{title}'.");
                selected = 0;
            }
            else
            {
                int result = -1;
                isWaitingOnChoice = true;
                CurrentChoice = stmt;
                currentChoiceView.ShowChoice(title, options, index => result = index);

                while (result < 0)
                    yield return null;

                isWaitingOnChoice = false;
                selected = result;
            }

            if (selected >= stmt.Options.Count)
                throw new InvalidOperationException($"Choice view returned option {selected}, but '{title}' only has {stmt.Options.Count} options.");

            userPrompt = false;
            yield return interpreter.Execute(stmt.Options[selected].Block);
        }

        private IEnumerator BuildDialogue(IDialogueView currentView, string dialogue, bool append)
        {
            string text = TagManager.Inject(dialogue);
            lastBuiltText = append ? lastBuiltText + text : text;
            currentView.BuildText(text, append);

            bool hurried = false;
            while (currentView.isBuilding)
            {
                if (userPrompt)
                {
                    if (!hurried)
                    {
                        currentView.HurryUp();
                        hurried = true;
                    }
                    else
                    {
                        currentView.ForceComplete();
                    }

                    userPrompt = false;
                }
                yield return null;
            }
        }

        private IEnumerator WaitForUserInput(IDialogueView currentView)
        {
            isWaitingOnUserInput = true;

            if (autoAdvance != null)
            {
                float remaining = autoAdvance(lastBuiltText);
                while (!userPrompt && remaining > 0f)
                {
                    remaining -= Time.deltaTime;
                    yield return null;
                }
            }
            else
            {
                currentView.ShowContinuePrompt();

                while (!userPrompt)
                    yield return null;
            }

            currentView.HideContinuePrompt();
            isWaitingOnUserInput = false;

            userPrompt = false;
        }
    }
}
