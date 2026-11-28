using System;
using System.Collections.Generic;

namespace DIALOGUE
{
    public interface IChoiceView
    {
        void ShowChoice(string title, IReadOnlyList<string> options, Action<int> onSelected);
    }
}
