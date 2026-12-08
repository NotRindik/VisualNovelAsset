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

        private readonly List<ConversationManager> _conversations = new List<ConversationManager>();
        private readonly Dictionary<string, Func<object[], object>> _valueFunctions = new Dictionary<string, Func<object[], object>>();

        public IDialogueView dialogueView => Resolve(ref _dialogueView, dialogueViewBehaviour);
        public IChoiceView choiceView => Resolve(ref _choiceView, choiceViewBehaviour);

        private void Awake()
        {
            InitializeUpdate();
        }

        private void OnDestroy()
        {
            foreach (ConversationManager conversation in _conversations.ToArray())
                ReleaseConversation(conversation);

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

            conversationManager = new ConversationManager(this, () => dialogueView, () => choiceView);
            foreach (KeyValuePair<string, Func<object[], object>> function in _valueFunctions)
                conversationManager.RegisterValueFunction(function.Key, function.Value);
            conversationManager.onStarted += () => onConversationStarted?.Invoke();
            conversationManager.onEnded += () => onConversationEnded?.Invoke();
            onUserPrompt_Next += conversationManager.NotifyUserPrompt;
        }

        public ConversationManager CreateConversation(IDialogueView view, IChoiceView choiceView = null)
        {
            Initialize();

            ConversationManager conversation = new ConversationManager(this, () => view, () => choiceView);
            foreach (KeyValuePair<string, Func<object[], object>> function in _valueFunctions)
                conversation.RegisterValueFunction(function.Key, function.Value);

            _conversations.Add(conversation);
            return conversation;
        }

        public void ReleaseConversation(ConversationManager conversation)
        {
            if (conversation == null || !_conversations.Remove(conversation))
                return;

            conversation.StopConversation();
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

        public Func<LineTags, string> LineTranslator { get; set; }
        public Func<TextAsset, TextAsset> FileResolver { get; set; }

        public TextAsset Resolve(TextAsset file)
        {
            if (file == null || FileResolver == null)
                return file;
            TextAsset resolved = FileResolver(file);
            return resolved != null ? resolved : file;
        }

        public void RegisterValueFunction(string name, Func<object[], object> function)
        {
            _valueFunctions[name] = function;
            conversationManager?.RegisterValueFunction(name, function);
            foreach (ConversationManager conversation in _conversations)
                conversation.RegisterValueFunction(name, function);
        }

        public static List<Stmt> Parse(string source, string sourceName = "<source>")
        {
            try
            {
                return Parser.ParseSource(source, sourceName);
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
        public Coroutine Say(TextAsset file) => Say(Parse(Resolve(file)));
        public Coroutine Say(string source, string sourceName = "<source>") => Say(Parse(source, sourceName));

        public void Enqueue(List<Stmt> program) => conversationManager.Enqueue(program);
        public void Enqueue(TextAsset file) => Enqueue(Parse(Resolve(file)));

        public void StopConversation() => conversationManager.StopConversation();
    }
}
