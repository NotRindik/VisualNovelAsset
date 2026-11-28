using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DIALOGUE
{
    public class TagManager
    {
        private static readonly Dictionary<string, Func<string>> tags = new Dictionary<string, Func<string>>();

        static TagManager()
        {
            AddDefaultTags();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            tags.Clear();
            AddDefaultTags();
        }

        private static void AddDefaultTags()
        {
            tags["<time>"] = () => DateTime.Now.ToString("hh:mm tt");
        }
        private static readonly Regex tagRegex = new Regex("<\\w+>");

        public static void RegisterTag(string tag, Func<string> value)
        {
            if (string.IsNullOrEmpty(tag) || value == null)
                return;

            tags[NormalizeTag(tag)] = value;
        }

        public static void UnregisterTag(string tag)
        {
            if (!string.IsNullOrEmpty(tag))
                tags.Remove(NormalizeTag(tag));
        }

        private static string NormalizeTag(string tag)
        {
            if (!tag.StartsWith("<"))
                tag = "<" + tag;
            if (!tag.EndsWith(">"))
                tag += ">";
            return tag;
        }

        public static string Inject(string text, bool injectTags = true, bool injectVariables = false)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            if (injectTags)
                text = InjectTags(text);

            if (injectVariables)
                text = InjectVariables(text);

            return text;
        }

        private static string InjectTags(string value)
        {
            if (tagRegex.IsMatch(value))
            {
                foreach (Match match in tagRegex.Matches(value))
                {
                    if (tags.TryGetValue(match.Value, out var tagValueRequest))
                    {
                        value = value.Replace(match.Value, tagValueRequest());
                    }
                }
            }
            return value;
        }

        private static string InjectVariables(string value)
        {
            var matches = Regex.Matches(value, VariableStore.REGEX_VARIABLE_IDS);
            var matchesList = matches.Cast<Match>().ToList();

            for (int i = matchesList.Count - 1; i >= 0; i--)
            {
                var match = matchesList[i];
                string variableName = match.Value.TrimStart(VariableStore.VARIABLE_ID);

                if (!VariableStore.TryGetValue(variableName, out object variableValue))
                {
                    UnityEngine.Debug.LogError($"Variable {variableName} not found in string assigment");
                    continue;
                }

                int lengthToBeRemoved = match.Index + match.Length > value.Length ? value.Length - match.Index : match.Length;

                value = value.Remove(match.Index, lengthToBeRemoved);
                value = value.Insert(match.Index, variableValue.ToString());
            }

            return value;
        }
    }
}
