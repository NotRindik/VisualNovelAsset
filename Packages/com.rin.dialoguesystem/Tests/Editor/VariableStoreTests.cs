using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace DIALOGUE.Tests
{
    public class VariableStoreTests
    {
        [SetUp]
        public void SetUp() => VariableStore.RemoveAllVariables();

        [TearDown]
        public void TearDown() => VariableStore.RemoveAllVariables();

        [Test]
        public void CaptureSkipsLinkedVariables()
        {
            int hp = 10;
            VariableStore.CreateVariable("hp", 0, () => hp, v => hp = v);
            VariableStore.CreateVariable("gold", 5);

            VariableStoreData data = VariableStore.CaptureState();

            Assert.AreEqual(1, data.variables.Count);
            Assert.AreEqual("gold", data.variables[0].name);
            Assert.AreEqual("int", data.variables[0].type);
        }

        [Test]
        public void RestoreBringsValuesBackAndClearsUnsaved()
        {
            VariableStore.CreateVariable("gold", 5);
            VariableStore.CreateVariable("name", (object)"Rin");
            VariableStore.CreateVariable("quest.stage", (object)2.0);
            VariableStoreData data = VariableStore.CaptureState();

            VariableStore.TrySetValue("gold", 99);
            VariableStore.CreateVariable("temp", (object)1.0);
            VariableStore.RestoreState(data);

            VariableStore.TryGetValue("gold", out object gold);
            VariableStore.TryGetValue("name", out object name);
            VariableStore.TryGetValue("quest.stage", out object stage);
            Assert.AreEqual(5, gold);
            Assert.AreEqual("Rin", name);
            Assert.AreEqual(2.0, stage);
            Assert.IsFalse(VariableStore.HasVariable("temp"));
        }

        [Test]
        public void DataSurvivesJsonUtility()
        {
            VariableStore.CreateVariable("gold", 5);
            VariableStore.CreateVariable("flag", (object)true);

            string json = JsonUtility.ToJson(VariableStore.CaptureState());
            VariableStoreData restored = JsonUtility.FromJson<VariableStoreData>(json);

            Assert.AreEqual(2, restored.variables.Count);
            Assert.IsTrue(restored.variables.Any(v => v.name == "flag" && v.value == "true"));
        }

        [Test]
        public void SettingDoubleIntoIntVariableConverts()
        {
            VariableStore.CreateVariable("lvl", 1);
            VariableStore.TrySetValue("lvl", 3.0);
            VariableStore.TryGetValue("lvl", out object value);
            Assert.AreEqual(3, value);
        }
    }
}
