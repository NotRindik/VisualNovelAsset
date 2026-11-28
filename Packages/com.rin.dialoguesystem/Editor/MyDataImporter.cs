using System;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DIALOGUE.EditorTools
{
    [ScriptedImporter(1, new[] {"dlg","dlgh"})]
    public sealed class MyDataImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var text = System.IO.File.ReadAllText(ctx.assetPath);

            var asset = new TextAsset(text);

            ctx.AddObjectToAsset("text", asset);
            ctx.SetMainObject(asset);
        }
    }

    public static class DialogCreator
    {
        [MenuItem("Assets/Create/Dialog")]
        public static void CreateDialog()
        {
            string folder = "Assets";

            if (Selection.activeObject != null)
            {
                string selectedPath = AssetDatabase.GetAssetPath(Selection.activeObject);

                if (AssetDatabase.IsValidFolder(selectedPath))
                    folder = selectedPath;
                else if (!string.IsNullOrEmpty(selectedPath))
                    folder = Path.GetDirectoryName(selectedPath);
            }

            string path = AssetDatabase.GenerateUniqueAssetPath(
                Path.Combine(folder, "New Dialog.dlg")
            );

            File.WriteAllText(path, "");

            AssetDatabase.ImportAsset(path);

            Object asset = AssetDatabase.LoadAssetAtPath<Object>(path);

            Selection.activeObject = asset;
            ProjectWindowUtil.ShowCreatedAsset(asset);
        }
    }

    public static class DialogHeaderCreator
    {
        [MenuItem("Assets/Create/Dialog Header")]
        public static void CreateDialog()
        {
            string folder = "Assets";

            if (Selection.activeObject != null)
            {
                string selectedPath = AssetDatabase.GetAssetPath(Selection.activeObject);

                if (AssetDatabase.IsValidFolder(selectedPath))
                    folder = selectedPath;
                else if (!string.IsNullOrEmpty(selectedPath))
                    folder = Path.GetDirectoryName(selectedPath);
            }

            string path = AssetDatabase.GenerateUniqueAssetPath(
                Path.Combine(folder, "New Dialog.dlgh")
            );

            File.WriteAllText(path, "");

            AssetDatabase.ImportAsset(path);

            Object asset = AssetDatabase.LoadAssetAtPath<Object>(path);

            Selection.activeObject = asset;
            ProjectWindowUtil.ShowCreatedAsset(asset);
        }
    }
}
