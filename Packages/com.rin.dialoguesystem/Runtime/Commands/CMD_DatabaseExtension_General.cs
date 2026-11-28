using DIALOGUE;
using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace COMMANDS
{
    public class CMD_DatabaseExtension_General : CMD_DatabaseExtension
    {
        private static string[] PARAM_FILEPATH = new string[] { "-f", "-file", "-filepath" };
        private static string[] PARAM_ENQUEUE = new string[] { "-e", "-enqueue" };

        new public static void Extend(CommandDatabase dataBase)
        {
            dataBase.AddCommand("wait", new Func<string, IEnumerator>(Wait));
            dataBase.AddCommand("changescene", new Func<string, IEnumerator>(ChangeScene));
            dataBase.AddCommand("load", new Action<string[]>(LoadNewDialogueFile));
            dataBase.AddCommand("preloadfile", new Action<string[]>(PreloadFiles));
        }

        private static IEnumerator ChangeScene(string data)
        {
            if (float.TryParse(data, NumberStyles.Float, CultureInfo.InvariantCulture, out float index))
            {
                yield return new WaitForSeconds(0.5f);
                SceneManager.LoadScene((int)index);
            }
        }

        private static void LoadNewDialogueFile(string[] data)
        {
            string fileName = string.Empty;
            bool enqueue = false;

            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(PARAM_FILEPATH, out fileName);
            parameters.TryGetValue(PARAM_ENQUEUE, out enqueue, defaultValue: false);

            string filePath = FilePaths.GetPathToResources(FilePaths.resources_dialogueFile, fileName);
            TextAsset file = Resources.Load<TextAsset>(filePath);

            if (file == null)
            {
                Debug.LogWarning($"File '{filePath}' could not be loaded from dialogue files. Please ensure it exists within the '{FilePaths.resources_dialogueFile} resources folder.'");
                return;
            }

            if (enqueue)
                DialogueSystem.instance.Enqueue(file);
            else
                DialogueSystem.instance.Say(file);
        }

        private static void PreloadFiles(string[] data)
        {
            foreach (string fileName in data)
            {
                if (!DialoguePreloader.PreloadDialogueFile(fileName))
                    Debug.LogWarning($"PreloadFile: '{fileName}' could not be found in Resources/{FilePaths.resources_dialogueFile} or failed to parse.");
            }
        }

        private static IEnumerator Wait(string data)
        {
            if (float.TryParse(data, NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
            {
                yield return new WaitForSeconds(time);
            }
        }
    }
}
