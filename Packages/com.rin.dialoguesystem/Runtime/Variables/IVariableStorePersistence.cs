namespace DIALOGUE
{
    public interface IVariableStorePersistence
    {
        void Write(VariableStoreData data);
        bool TryRead(out VariableStoreData data);
    }
}
