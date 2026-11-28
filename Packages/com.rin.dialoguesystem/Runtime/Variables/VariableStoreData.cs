using System;
using System.Collections.Generic;

namespace DIALOGUE
{
    [Serializable]
    public class VariableStoreData
    {
        public List<VariableData> variables = new List<VariableData>();
    }

    [Serializable]
    public class VariableData
    {
        public string database;
        public string name;
        public string type;
        public string value;
    }
}
