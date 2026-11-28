namespace DIALOGUE
{
    public interface IDialogueView
    {
        bool isBuilding { get; }

        void OnConversationStarted();
        void OnConversationEnded();

        void BeginLine(string speaker, bool isNarrator);
        void BuildText(string text, bool append);
        void HurryUp();
        void ForceComplete();

        void ShowContinuePrompt();
        void HideContinuePrompt();
    }
}
