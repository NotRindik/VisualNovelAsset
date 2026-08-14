using COMMANDS;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DIALOGUE.Lang;

namespace DIALOGUE
{
    public class ConversationManager
    {
        private DialogueSystem dialogueSystem => DialogueSystem.instance;

        private Coroutine process = null;
        public bool isRunning => process != null;

        public TextArchitect architect = null;
        private bool userPromt = false;
        
        private readonly Interpreter interpreter;
        

        Queue<List<Stmt>> dialogueQueue;
        
        public void Enqueue(List<Stmt> program)
        {
            dialogueQueue.Enqueue(program);

            if (!isRunning)
                StartNextDialogue();
        }
        
        private void StartNextDialogue()
        {
            if (dialogueQueue.Count == 0)
                return;

            List<Stmt> program = dialogueQueue.Dequeue();

            process = dialogueSystem.StartCoroutine(RunningProgram(program));
        }

        public ConversationManager(TextArchitect architect)
        {
            this.architect = architect;
            dialogueSystem.onUserPromt_Next += OnUserPromt_Next;

            dialogueQueue = new Queue<List<Stmt>>();

            interpreter = new Interpreter();
            interpreter.OnDialogue = ExecuteDialogueStmt;
            interpreter.OnChoice = ExecuteChoiceStmt;
            interpreter.ImportResolver = path => string.Join("\n", FileManager.ReadDialogHeaderAsset(path));
        }

        private void OnUserPromt_Next()
        {
            userPromt = true;
            interpreter.NotifyUserPromt();
        }

        // New path: run a parsed script (from Parser.ParseSource(...)) instead of raw lines.
        // Does not touch conversationQueue/RunningConversation at all - that whole path
        // stays intact for any old-format files you still have during the migration.
        public Coroutine StartConversation(List<Stmt> program)
        {
            StopConversation();

            process = dialogueSystem.StartCoroutine(RunningProgram(program));

            return process;
        }

        private IEnumerator RunningProgram(List<Stmt> program)
        {
            interpreter.RegisterFunctions(program);

            yield return interpreter.Execute(program);

            process = null;

            StartNextDialogue();
        }

        IEnumerator ExecuteDialogueStmt(DialogueStmt stmt)
        {
            // NOTE: our grammar only carries a plain speaker name right now - the extra
            // DL_SPEAKER_DATA features from HandleSpeakerLogic (makeCharacterEnter, cast
            // position, cast expressions) aren't representable in "Speaker: "..."" yet.
            // This covers just the display-name part; extend the grammar first if you
            // need @Character.Show()/@Character.MoveTo() to happen implicitly here too.
            if (!string.IsNullOrEmpty(stmt.Speaker))
            {
                dialogueSystem.ShowSpeakerName(TagManager.Inject(stmt.Speaker));
                dialogueSystem.ApplySpeakerDataToDialogueContainer(stmt.Speaker);
            }
            else
            {
                dialogueSystem.HideSpeakerName();
            }

            if (!dialogueSystem.dialogueContainer.isVisible)
                dialogueSystem.dialogueContainer.Show();

            foreach (Interpreter.DialogueSegment segment in interpreter.SplitIntoSegments(stmt.Text))
            {
                yield return WaitForSegmentSignal(segment);
                yield return BuildDialogue(segment.Text, segment.Append);
            }

            foreach (CallExpr inline in stmt.InlineCommands)
                yield return interpreter.RunCall(inline);

            yield return WaitForUserInput();
            CommandManager.instance.StopAllProcesses();
        }

        IEnumerator WaitForSegmentSignal(Interpreter.DialogueSegment segment)
        {
            switch (segment.Signal)
            {
                case "C":
                case "A":
                    yield return WaitForUserInput();
                    break;
                case "WC":
                case "WA":
                    isWaitingOnAutoTimer = true;
                    yield return new WaitForSeconds((float)segment.Delay);
                    isWaitingOnAutoTimer = false;
                    break;
                default:
                    break; // "" - the first segment, shows immediately
            }
        }

        // Placeholder wiring for choice UI - swap Debug.Log + auto-pick-first for your
        // real ChoicePanel once you're ready; I haven't seen that class's API yet.
        IEnumerator ExecuteChoiceStmt(ChoiceStmt stmt)
        {
            string title = Interpreter.Stringify(interpreter.Evaluate(stmt.Title));
            string[] options = stmt.Options.Select(o => Interpreter.Stringify(interpreter.Evaluate(o.Title))).ToArray();
            
            ChoicePanel.instance.Show(title, options);
            
            yield return new WaitUntil(() => !ChoicePanel.instance.isWaitingOnUserChoice);
            
            var lastDecision = ChoicePanel.instance.lastDecision;

            yield return interpreter.Execute(stmt.Options[lastDecision.answerIndex].Block);
        }

        public void StopConversation()
        {
            if (!isRunning)
            {
                return;
            }

            dialogueSystem.StopCoroutine(process);
            process = null;
        }
        

        public bool isWaitingOnAutoTimer { get; private set; } = false;
        

        IEnumerator BuildDialogue(string dialogue,bool append = false)
        {
            dialogue = TagManager.Inject(dialogue);

            if (!append)
                architect.Build(dialogue);
            else
                architect.Append(dialogue);


            while (architect.isBuilding)
            {
                if (userPromt)
                {
                    if (!architect.hurryUp)
                    {
                        architect.hurryUp = true;
                    }
                    else
                    {
                        architect.ForceComplete();
                    }

                    userPromt = false;
                }
                yield return null;
            }
        }

        IEnumerator WaitForUserInput()
        {
            dialogueSystem.prompt.Show();

            while (!userPromt)        
                yield return null;

            dialogueSystem.prompt.Hide();

            userPromt = false;
        }
    }
}