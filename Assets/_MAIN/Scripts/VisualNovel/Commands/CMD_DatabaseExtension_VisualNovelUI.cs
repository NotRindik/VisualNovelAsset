using DIALOGUE;
using System;
using System.Collections;

namespace COMMANDS
{
    public class CMD_DatabaseExtension_VisualNovelUI : CMD_DatabaseExtension
    {
        private static string[] PARAM_SPEED = new string[] { "-spd", "-speed" };
        private static string[] PARAM_IMMEDIATE = new string[] { "-i", "-immediate" };

        new public static void Extend(CommandDatabase dataBase)
        {
            dataBase.AddCommand("showui", new Func<string[], IEnumerator>(ShowDialogueSystem));
            dataBase.AddCommand("hideui", new Func<string[], IEnumerator>(HideDialogueSystem));

            dataBase.AddCommand("showdb", new Func<string[], IEnumerator>(ShowDialogueBox));
            dataBase.AddCommand("hidedb", new Func<string[], IEnumerator>(HideDialogueBox));
        }

        private static void ReadFadeParameters(string[] data, out float speed, out bool immediate)
        {
            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(PARAM_SPEED, out speed, defaultValue: 1f);
            parameters.TryGetValue(PARAM_IMMEDIATE, out immediate, defaultValue: false);
        }

        private static IEnumerator ShowDialogueBox(string[] data)
        {
            if (VNDialogueView.instance == null)
                yield break;

            ReadFadeParameters(data, out float speed, out bool immediate);
            yield return VNDialogueView.instance.dialogueContainer.Show(speed, immediate);
        }

        private static IEnumerator HideDialogueBox(string[] data)
        {
            if (VNDialogueView.instance == null)
                yield break;

            ReadFadeParameters(data, out float speed, out bool immediate);
            yield return VNDialogueView.instance.dialogueContainer.Hide(speed, immediate);
        }

        private static IEnumerator ShowDialogueSystem(string[] data)
        {
            if (VNDialogueView.instance == null)
                yield break;

            ReadFadeParameters(data, out float speed, out bool immediate);
            yield return VNDialogueView.instance.Show(speed, immediate);
        }

        private static IEnumerator HideDialogueSystem(string[] data)
        {
            if (VNDialogueView.instance == null)
                yield break;

            ReadFadeParameters(data, out float speed, out bool immediate);
            yield return VNDialogueView.instance.Hide(speed, immediate);
        }
    }
}
