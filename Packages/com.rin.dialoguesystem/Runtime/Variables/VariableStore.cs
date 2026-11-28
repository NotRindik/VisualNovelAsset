using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DIALOGUE
{
    public class VariableStore
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => RemoveAllVariables();

        private const string DEFAULT_DATABASE_NAME = "Default";
        public const string DATABASE_VARIABLE_RELATIONAL_ID = ".";
        public static readonly string REGEX_VARIABLE_IDS = @"[!]?\$[a-zA-Z0-9_.]+";
        public const char VARIABLE_ID = '$';
        public class Database
        {

            public Database(string name)
            {
                this.name = name;
                variables = new Dictionary<string, Variable>();
            }
            public string name;
            public Dictionary<string, Variable> variables = new Dictionary<string, Variable>();
        }

        public abstract class Variable
        {
            public bool isLinked { get; protected set; }
            public abstract object Get();
            public abstract void Set(object value);
        }

        public class Variable<T> : Variable
        {
            private T value;

            private Func<T> getter;
            private Action<T> setter;

            public Variable(T defaultValue = default, Func<T> getter = null,Action<T> setter = null)
            {
                value = defaultValue;
                isLinked = getter != null || setter != null;

                if (getter == null)
                    this.getter = () => value;
                else
                    this.getter = getter;

                if (setter == null)
                    this.setter = newValue => value = newValue;
                else
                    this.setter = setter;
            }

            public override object Get() => getter();

            public override void Set(object newValue)
            {
                if (newValue is T typed)
                {
                    setter(typed);
                    return;
                }

                if (newValue == null)
                {
                    setter(default);
                    return;
                }

                setter((T)Convert.ChangeType(newValue, typeof(T), System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        private static Dictionary<string, Database> databases = new Dictionary<string, Database>() { { DEFAULT_DATABASE_NAME, new Database(DEFAULT_DATABASE_NAME)} };
        private static Database defaultDatabase => databases[DEFAULT_DATABASE_NAME];

        public static bool CreateDatabase(string name)
        {
            if (!databases.ContainsKey(name))
            {
                databases[name] = new Database(name);
                return true;
            }

            return false;
        }

        public static Database GetDatabase(string name)
        {
            if (name == string.Empty)
                return defaultDatabase;

            if (!databases.ContainsKey(name))
                CreateDatabase(name);

            return databases[name];
        }

        public static bool CreateVariable<T>(string name,T defaultValue, Func<T> getter = null, Action<T> setter = null)
        {
            (string[] parts, Database db, string variableName) = ExtractInfo(name);

            if (db.variables.ContainsKey(variableName))
                return false;

            db.variables[variableName] = new Variable<T>(defaultValue, getter, setter);

            return true;
        }

        public static bool TryGetValue(string name, out object variable)
        {
            (string[] parts, Database db, string variableName) = ExtractInfo(name);

            if (!db.variables.ContainsKey(variableName))
            {
                variable = null;
                return false;
            }

            variable = db.variables[variableName].Get();
            return true;
        }

        public static bool TrySetValue<T>(string name, T value)
        {
            (string[] parts, Database db, string variableName) = ExtractInfo(name);

            if (!db.variables.ContainsKey(variableName))
                return false;

            db.variables[variableName].Set(value);
            return true;
        }

        private static (string[], Database, string) ExtractInfo(string name)
        {
            string[] parts = name.Split(DATABASE_VARIABLE_RELATIONAL_ID);
            Database db = parts.Length > 1 ? GetDatabase(parts[0]) : defaultDatabase;
            string variableName = parts.Length > 1 ? parts[1] : parts[0];

            return (parts, db, variableName);
        }

        public static void PrintAllDatabases()
        {
            foreach (KeyValuePair<string,Database> dbEntry in databases)
            {
                Debug.Log($"Database: '<color=#FFB145>{dbEntry.Key}</color>'");
            }
        }

        public static bool HasVariable(string name)
        {
            string[] parts = name.Split(DATABASE_VARIABLE_RELATIONAL_ID);
            Database db = parts.Length > 1 ? GetDatabase(parts[0]) : defaultDatabase;
            string variableName = parts.Length > 1 ? parts[1] : parts[0];
            return db.variables.ContainsKey(variableName);
        }

        public static void RemoveVariable(string name)
        {
            (string[] parts, Database db, string variableName) = ExtractInfo(name);

            if (db.variables.ContainsKey(variableName))
                db.variables.Remove(variableName);
        }

        public static void RemoveAllVariables()
        {
            databases.Clear();
            databases[DEFAULT_DATABASE_NAME] = new Database(DEFAULT_DATABASE_NAME);
        }

        public static void PrintAllVariables(Database database = null)
        {
            if (database != null)
            {
                PrintAllDatabaseVariables(database);
                return;
            }

            foreach (var dbEntry in databases)
            {
                PrintAllDatabaseVariables(dbEntry.Value);
            }
        }

        private static void PrintAllDatabaseVariables(Database database)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Database: <color=#F38544>{database.name}</color>");

            foreach (KeyValuePair<string,Variable> valuePair in database.variables)
            {
                string variableName = valuePair.Key;
                object variableValue = valuePair.Value.Get();
                sb.AppendLine($"\t<color=#FFB145>Variable [{variableName}]</color> = <color=#FFD22D>{variableValue}</color>");
            }
            Debug.Log(sb.ToString());
        }

        public static VariableStoreData CaptureState(bool includeLinked = false)
        {
            VariableStoreData data = new VariableStoreData();

            foreach (KeyValuePair<string, Database> dbEntry in databases)
            {
                foreach (KeyValuePair<string, Variable> variableEntry in dbEntry.Value.variables)
                {
                    if (variableEntry.Value.isLinked && !includeLinked)
                        continue;

                    object value = variableEntry.Value.Get();
                    if (!TryEncodeValue(value, out string type, out string encoded))
                    {
                        Debug.LogWarning($"Variable '{dbEntry.Key}{DATABASE_VARIABLE_RELATIONAL_ID}{variableEntry.Key}' has a value of type '{value.GetType().Name}' that can't be saved and was skipped.");
                        continue;
                    }

                    data.variables.Add(new VariableData
                    {
                        database = dbEntry.Key,
                        name = variableEntry.Key,
                        type = type,
                        value = encoded
                    });
                }
            }

            return data;
        }

        public static void RestoreState(VariableStoreData data, bool clearUnsaved = true)
        {
            if (data == null)
                return;

            if (clearUnsaved)
            {
                foreach (Database db in databases.Values)
                {
                    List<string> toRemove = new List<string>();
                    foreach (KeyValuePair<string, Variable> variableEntry in db.variables)
                    {
                        if (!variableEntry.Value.isLinked)
                            toRemove.Add(variableEntry.Key);
                    }

                    foreach (string variableName in toRemove)
                        db.variables.Remove(variableName);
                }
            }

            foreach (VariableData variable in data.variables)
            {
                if (variable == null || string.IsNullOrEmpty(variable.name))
                    continue;

                if (!TryDecodeValue(variable.type, variable.value, out object value))
                {
                    Debug.LogWarning($"Saved variable '{variable.database}{DATABASE_VARIABLE_RELATIONAL_ID}{variable.name}' has an unknown type '{variable.type}' and was skipped.");
                    continue;
                }

                string database = string.IsNullOrEmpty(variable.database) ? DEFAULT_DATABASE_NAME : variable.database;
                string fullName = $"{database}{DATABASE_VARIABLE_RELATIONAL_ID}{variable.name}";

                if (!TrySetValue(fullName, value))
                    CreateVariable<object>(fullName, value);
            }
        }

        public static void Save(IVariableStorePersistence persistence, bool includeLinked = false)
        {
            if (persistence == null)
                throw new ArgumentNullException(nameof(persistence));

            persistence.Write(CaptureState(includeLinked));
        }

        public static bool Load(IVariableStorePersistence persistence, bool clearUnsaved = true)
        {
            if (persistence == null)
                throw new ArgumentNullException(nameof(persistence));

            if (!persistence.TryRead(out VariableStoreData data) || data == null)
                return false;

            RestoreState(data, clearUnsaved);
            return true;
        }

        private static bool TryEncodeValue(object value, out string type, out string encoded)
        {
            System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;

            switch (value)
            {
                case null: type = "null"; encoded = string.Empty; return true;
                case string s: type = "string"; encoded = s; return true;
                case bool b: type = "bool"; encoded = b ? "true" : "false"; return true;
                case double d: type = "double"; encoded = d.ToString("R", invariant); return true;
                case float f: type = "float"; encoded = f.ToString("R", invariant); return true;
                case int i: type = "int"; encoded = i.ToString(invariant); return true;
                case long l: type = "long"; encoded = l.ToString(invariant); return true;
                default: type = null; encoded = null; return false;
            }
        }

        private static bool TryDecodeValue(string type, string encoded, out object value)
        {
            System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
            System.Globalization.NumberStyles number = System.Globalization.NumberStyles.Float;
            value = null;

            switch (type)
            {
                case "null": return true;
                case "string": value = encoded ?? string.Empty; return true;
                case "bool": value = encoded == "true"; return true;
                case "double" when double.TryParse(encoded, number, invariant, out double d): value = d; return true;
                case "float" when float.TryParse(encoded, number, invariant, out float f): value = f; return true;
                case "int" when int.TryParse(encoded, System.Globalization.NumberStyles.Integer, invariant, out int i): value = i; return true;
                case "long" when long.TryParse(encoded, System.Globalization.NumberStyles.Integer, invariant, out long l): value = l; return true;
                default: return false;
            }
        }
    }
}
