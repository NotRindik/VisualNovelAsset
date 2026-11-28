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
        private readonly Interpreter interpreter;
        private readonly Queue<List<Stmt>> dialogueQueue = new Queue<List<Stmt>>();

        private Coroutine process = null;
        private ProgramRun currentRun = null;
        private bool userPrompt = false;
        private bool conversationActive = false;
        private bool missingViewReported = false;

        public bool isRunning => currentRun != null;
        public bool isConversationActive => conversationActive;
        public bool isWaitingOnAutoTimer { get; private set; } = false;
        public bool isWaitingOnUserInput { get; private set; } = false;
        public bool isWaitingOnChoice { get; private set; } = false;

        private IDialogueView view => dialogueSystem.dialogueView;
        private IChoiceView choiceView => dialogueSystem.choiceView;

        public ConversationManager(DialogueSystem dialogueSystem)
        {
            this.dialogueSystem = dialogueSystem;
            dialogueSystem.onUserPrompt_Next += OnUserPrompt_Next;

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

        private void OnUserPrompt_Next()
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
                dialogueSystem.RaiseConversationStarted();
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
                CommandManager.instance.StopAllProcesses();

            view?.HideContinuePrompt();
        }

        private void EndConversation()
        {
            if (!conversationActive)
                return;

            conversationActive = false;
            view?.OnConversationEnded();
            dialogueSystem.RaiseConversationEnded();
        }

        private IEnumerator RunningProgram(List<Stmt> program, ProgramRun run)
        {
            interpreter.Reset();
            userPrompt = false;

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
            string speaker = ResolveSpeaker(stmt.Speaker, out bool isNarrator);

            if (currentView == null)
            {
                if (!missingViewReported)
                {
                    Debug.LogWarning("DialogueSystem has no IDialogueView - lines are only printed to the console.");
                    missingViewReported = true;
                }

                string text = TagManager.Inject(interpreter.EvaluateToString(stmt.Text));
                Debug.Log(isNarrator ? text : $"{speaker}: {text}");

                foreach (CallExpr inline in stmt.InlineCommands)
                    yield return interpreter.RunCall(inline);

                yield break;
            }

            userPrompt = false;
            currentView.BeginLine(speaker, isNarrator);

            foreach (Interpreter.DialogueSegment segment in interpreter.SplitIntoSegments(stmt.Text))
            {
                yield return WaitForSegmentSignal(currentView, segment);
                yield return BuildDialogue(currentView, segment.Text, segment.Append);
            }

            foreach (CallExpr inline in stmt.InlineCommands)
                yield return interpreter.RunCall(inline);

            yield return WaitForUserInput(currentView);

            if (CommandManager.instance != null)
                CommandManager.instance.StopAllProcesses();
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
            string title = Interpreter.Stringify(interpreter.Evaluate(stmt.Title));
            string[] options = stmt.Options.Select(o => Interpreter.Stringify(interpreter.Evaluate(o.Title))).ToArray();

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
            currentView.BuildText(TagManager.Inject(dialogue), append);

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
            currentView.ShowContinuePrompt();

            while (!userPrompt)
                yield return null;

            currentView.HideContinuePrompt();
            isWaitingOnUserInput = false;

            userPrompt = false;
        }
    }
}
