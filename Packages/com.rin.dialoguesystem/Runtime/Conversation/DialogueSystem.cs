using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DIALOGUE.Lang;
using COMMANDS;

namespace DIALOGUE
{
    [DefaultExecutionOrder(-100)]
    public class DialogueSystem : MonoBehaviour
    {
        [SerializeField] private MonoBehaviour dialogueViewBehaviour;
        [SerializeField] private MonoBehaviour choiceViewBehaviour;

        public static DialogueSystem instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => instance = null;

        public ConversationManager conversationManager { get; private set; }

        public delegate void DialogueSystemEvent();
        public event DialogueSystemEvent onUserPrompt_Next;
        public event DialogueSystemEvent onPlayerPrompt_Next;
        public event DialogueSystemEvent onConversationStarted;
        public event DialogueSystemEvent onConversationEnded;

        public bool isRunningConversation => conversationManager != null && conversationManager.isConversationActive;

        private IDialogueView _dialogueView;
        private IChoiceView _choiceView;

        public IDialogueView dialogueView => Resolve(ref _dialogueView, dialogueViewBehaviour);
        public IChoiceView choiceView => Resolve(ref _choiceView, choiceViewBehaviour);

        private void Awake()
        {
            InitializeUpdate();
        }

        private void OnDestroy()
        {
            if (instance == this)
                instance = null;
        }

        private void OnValidate()
        {
            if (dialogueViewBehaviour != null && !(dialogueViewBehaviour is IDialogueView))
            {
                Debug.LogWarning($"'{dialogueViewBehaviour.GetType().Name}' doesn't implement {nameof(IDialogueView)}.", this);
                dialogueViewBehaviour = null;
            }

            if (choiceViewBehaviour != null && !(choiceViewBehaviour is IChoiceView))
            {
                Debug.LogWarning($"'{choiceViewBehaviour.GetType().Name}' doesn't implement {nameof(IChoiceView)}.", this);
                choiceViewBehaviour = null;
            }
        }

        public void InitializeUpdate()
        {
            if (instance == null)
            {
                instance = this;
                Initialize();
            }
            else if (instance != this)
            {
                DestroyImmediate(gameObject);
            }
        }

        bool _initialized = false;
        public void Initialize()
        {
            if (_initialized)
                return;

            _initialized = true;

            if (CommandManager.instance == null && FindAnyObjectByType<CommandManager>(FindObjectsInactive.Include) == null)
                gameObject.AddComponent<CommandManager>();

            conversationManager = new ConversationManager(this);
        }

        public void SetDialogueView(IDialogueView view) => _dialogueView = view;
        public void SetChoiceView(IChoiceView view) => _choiceView = view;

        private T Resolve<T>(ref T cached, MonoBehaviour assigned) where T : class
        {
            if (IsAlive(cached))
                return cached;

            cached = assigned as T;
            if (IsAlive(cached))
                return cached;

            cached = GetComponent<T>();
            if (IsAlive(cached))
                return cached;

            cached = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None).OfType<T>().FirstOrDefault();
            return IsAlive(cached) ? cached : null;
        }

        private static bool IsAlive(object obj)
        {
            if (obj is UnityEngine.Object unityObject)
                return unityObject != null;
            return obj != null;
        }

        public void OnUserPrompt_Next()
        {
            onPlayerPrompt_Next?.Invoke();
            onUserPrompt_Next?.Invoke();
        }

        public void OnSystemPrompt_Next()
        {
            onUserPrompt_Next?.Invoke();
        }

        internal void RaiseConversationStarted() => onConversationStarted?.Invoke();
        internal void RaiseConversationEnded() => onConversationEnded?.Invoke();

        public void RegisterValueFunction(string name, Func<object[], object> function) => conversationManager.RegisterValueFunction(name, function);

        public static List<Stmt> Parse(string source, string sourceName = "<source>")
        {
            try
            {
                return Parser.ParseSource(source);
            }
            catch (LexError ex)
            {
                Debug.LogError($"[{sourceName}] {ex.Message}");
            }
            catch (ParseError ex)
            {
                Debug.LogError($"[{sourceName}] {ex.Message}");
            }

            return null;
        }

        public static List<Stmt> Parse(TextAsset file)
        {
            if (file == null)
            {
                Debug.LogError("Can't parse a null dialogue file.");
                return null;
            }

            return Parse(file.text, file.name);
        }

        public Coroutine Say(List<Stmt> program) => conversationManager.StartConversation(program);
        public Coroutine Say(TextAsset file) => Say(Parse(file));
        public Coroutine Say(string source, string sourceName = "<source>") => Say(Parse(source, sourceName));

        public void Enqueue(List<Stmt> program) => conversationManager.Enqueue(program);
        public void Enqueue(TextAsset file) => Enqueue(Parse(file));

        public void StopConversation() => conversationManager.StopConversation();
    }
}
