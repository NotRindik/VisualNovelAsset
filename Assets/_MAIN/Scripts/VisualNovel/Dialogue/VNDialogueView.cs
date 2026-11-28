using CHARACTERS;
using UnityEngine;

namespace DIALOGUE
{
    public class VNDialogueView : MonoBehaviour, IDialogueView
    {
        [SerializeField] private DialogueSystemConfigurationSO _config;
        public DialogueSystemConfigurationSO config => _config;

        public DialogueContainer dialogueContainer = new DialogueContainer();
        [SerializeField] private CanvasGroup mainCanvas;
        public DialogueContinuePrompt prompt;
        public float wordSpeed = 1f;

        public static VNDialogueView instance { get; private set; }

        public TextArchitect architect { get; private set; }
        private CanvasGroupController cgController;
        private AutoReader autoReader;

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(this);
                return;
            }

            instance = this;

            architect = new TextArchitect(dialogueContainer.dialogueText);
            architect.speed = wordSpeed;

            cgController = new CanvasGroupController(this, mainCanvas);
            dialogueContainer.Initialize(this);

            if (TryGetComponent(out autoReader))
                autoReader.Initialize(this);
        }

        private void OnDestroy()
        {
            if (instance == this)
                instance = null;
        }

        public bool isBuilding => architect.isBuilding;

        public void OnConversationStarted() { }

        public void OnConversationEnded() { }

        public void BeginLine(string speaker, bool isNarrator)
        {
            if (!string.IsNullOrEmpty(speaker))
                ApplySpeakerDataToDialogueContainer(speaker);

            if (isNarrator)
                HideSpeakerName();
            else
                ShowSpeakerName(speaker);

            if (!dialogueContainer.isVisible)
                dialogueContainer.Show();
        }

        public void BuildText(string text, bool append)
        {
            if (append)
                architect.Append(text);
            else
                architect.Build(text);
        }

        public void HurryUp() => architect.hurryUp = true;

        public void ForceComplete() => architect.ForceComplete();

        public void ShowContinuePrompt() => prompt.Show();

        public void HideContinuePrompt() => prompt.Hide();

        public void OnUserPrompt_Next() => DialogueSystem.instance.OnUserPrompt_Next();

        public void ApplySpeakerDataToDialogueContainer(string speakerName)
        {
            if (CharacterManager.instance == null)
                return;

            Character character = CharacterManager.instance.GetCharacter(speakerName);
            CharacterConfigData config = character != null ? character.config : CharacterManager.instance.GetCharacterConfig(speakerName);

            if (config == null)
                return;

            architect.characterVoice = config.voice;
            ApplySpeakerDataToDialogueContainer(config);
        }

        public void ApplySpeakerDataToDialogueContainer(CharacterConfigData config)
        {
            dialogueContainer.SetDialogueColor(config.dialogueColor);
            dialogueContainer.SetDialogueFont(config.dialogueFont);
            float fontSize = this.config.defaultDialogueFontSize * this.config.dialogueFontScale * config.dialogueFontScale;
            dialogueContainer.SetDialogueFontSize(fontSize);
            dialogueContainer.nameContainer.SetNameColor(config.nameColor);
            dialogueContainer.nameContainer.SetNameFont(config.nameFont);
            fontSize = this.config.defaultNameFontSize * config.nameFontScale;
            dialogueContainer.nameContainer.SetNameFontSize(fontSize);
        }

        public void ShowSpeakerName(string speakerName = "") => dialogueContainer.nameContainer.Show(speakerName);

        public void HideSpeakerName() => dialogueContainer.nameContainer.Hide();

        public bool isVisible => cgController.isVisible;
        public Coroutine Show(float speed = 1f, bool immediate = false) => cgController.Show(speed, immediate);
        public Coroutine Hide(float speed = 1f, bool immediate = false) => cgController.Hide(speed, immediate);
    }
}
