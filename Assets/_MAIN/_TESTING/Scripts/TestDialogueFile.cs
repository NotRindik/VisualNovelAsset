using DIALOGUE;
using System.Collections;
using System.Collections.Generic;
using DIALOGUE.Lang;
using UnityEngine;

public class TestDialogueFile : MonoBehaviour
{
    [SerializeField] private TextAsset fileToRead = null;
    void Start()
    {
        StartConversation();
    }

    void StartConversation()
    {
        List<string> lines = FileManager.ReadTextAsset(fileToRead, true);

        List<Stmt> dialog = Parser.ParseSource(lines);

        DialogueSystem.instance.Say(dialog);
    }
}