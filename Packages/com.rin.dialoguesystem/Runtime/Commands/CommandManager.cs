using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Reflection;
using System.Linq;
using System;
using UnityEngine.Events;
using DIALOGUE;

namespace COMMANDS
{
    public class CommandManager : MonoBehaviour
    {
        private const char SUB_COMMAND_IDENTIFIER = '.';

        public delegate bool SubCommandResolver(string databaseName, string commandName, ref string[] args, out Delegate command);

        public static CommandManager instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => instance = null;

        private CommandDatabase dataBase;
        private Dictionary<string, CommandDatabase> subDatabases = new Dictionary<string, CommandDatabase>();
        private readonly List<SubCommandResolver> subCommandResolvers = new List<SubCommandResolver>();

        private List<CommandProcess> activeProcesses = new List<CommandProcess>();
        private CommandProcess topProcess => activeProcesses.LastOrDefault();

        private void Awake()
        {
            if (instance == null)
            {
                instance = this;

                dataBase = new CommandDatabase();

                foreach (Type extension in FindExtensionTypes())
                {
                    MethodInfo extendMethod = extension.GetMethod("Extend", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    if (extendMethod == null)
                    {
                        Debug.LogWarning($"Command extension '{extension.FullName}' has no 'new public static void Extend(CommandDatabase)' method and was skipped.");
                        continue;
                    }

                    extendMethod.Invoke(null, new object[] { dataBase });
                }
            }
            else
            {
                DestroyImmediate(gameObject);
            }
        }

        private void OnDestroy()
        {
            if (instance == this)
                instance = null;
        }

        private static IEnumerable<Type> FindExtensionTypes()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                    continue;

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                {
                    if (type.IsClass && type.IsSubclassOf(typeof(CMD_DatabaseExtension)))
                        yield return type;
                }
            }
        }

        public CoroutineWrapper Execute(string commandName, params string[] args) => ExecuteFor(null, commandName, args);

        public bool HasCommand(string commandName) =>
            dataBase != null && commandName.IndexOf(SUB_COMMAND_IDENTIFIER) < 0 && dataBase.HasCommand(commandName);

        public CoroutineWrapper ExecuteFor(object owner, string commandName, params string[] args)
        {
            if (commandName.Contains(SUB_COMMAND_IDENTIFIER))
                return ExecuteSubCommand(owner, commandName, args);

            Delegate command = dataBase.GetCommand(commandName);

            if (command == null)
                return null;

            return StartProcess(owner, commandName, command, args);
        }

        private CoroutineWrapper ExecuteSubCommand(object owner, string commandName, string[] args)
        {
            string[] parts = commandName.Split(SUB_COMMAND_IDENTIFIER);
            string databaseName = string.Join(SUB_COMMAND_IDENTIFIER, parts.Take(parts.Length - 1));
            string subCommandName = parts.Last();

            if (subDatabases.TryGetValue(databaseName.ToLower(), out CommandDatabase subDatabase))
            {
                Delegate command = subDatabase.GetCommand(subCommandName);
                if (command != null)
                    return StartProcess(owner, commandName, command, args);

                Debug.LogError($"No command called '{subCommandName}' was found in sub database '{databaseName}'");
                return null;
            }

            foreach (SubCommandResolver resolver in subCommandResolvers)
            {
                string[] resolvedArgs = args;
                if (!resolver(databaseName, subCommandName, ref resolvedArgs, out Delegate command))
                    continue;

                if (command == null)
                    return null;

                return StartProcess(owner, commandName, command, resolvedArgs);
            }

            Debug.LogError($"No sub database called '{databaseName}' exist! Command '{subCommandName}' could not be run");
            return null;
        }

        public void AddSubCommandResolver(SubCommandResolver resolver)
        {
            if (resolver != null && !subCommandResolvers.Contains(resolver))
                subCommandResolvers.Add(resolver);
        }

        public void RemoveSubCommandResolver(SubCommandResolver resolver) => subCommandResolvers.Remove(resolver);

        private CoroutineWrapper StartProcess(object owner, string commandName, Delegate command, string[] args)
        {
            Guid processID = System.Guid.NewGuid();
            CommandProcess cmd = new CommandProcess(processID, commandName, command, null, args, null);
            cmd.owner = owner;
            activeProcesses.Add(cmd);

            Coroutine co = StartCoroutine(RunningProcess(cmd));

            cmd.runningProcess = new CoroutineWrapper(this, co);

            if (cmd.isCompleted)
                cmd.runningProcess.isDone = true;

            return cmd.runningProcess;
        }

        public void StopCurrentProcess()
        {
            CommandProcess process = topProcess;
            if (process != null)
                KillProcess(process);
        }

        public void StopProcess(CoroutineWrapper process)
        {
            if (process == null)
                return;

            CommandProcess cmd = activeProcesses.FirstOrDefault(p => p.runningProcess == process);
            if (cmd != null)
                KillProcess(cmd);
        }

        public void StopAllProcesses(object owner)
        {
            foreach (CommandProcess cmd in activeProcesses.Where(p => p.owner == owner).ToArray())
                KillProcess(cmd);
        }

        public void StopAllProcesses()
        {
            foreach (var c in activeProcesses.ToArray())
            {
                if (c.runningProcess != null && !c.runningProcess.isDone)
                    c.runningProcess.Stop();

                c.onTerminateAction?.Invoke();
            }

            activeProcesses.Clear();
        }

        private IEnumerator RunningProcess(CommandProcess process)
        {
            yield return WaitingForProcessToComplete(process.command, process.args);

            process.isCompleted = true;
            KillProcess(process);
        }

        public void KillProcess(CommandProcess cmd)
        {
            activeProcesses.Remove(cmd);

            if (cmd.runningProcess != null && !cmd.runningProcess.isDone)
                cmd.runningProcess.Stop();

            cmd.onTerminateAction?.Invoke();
        }

        private IEnumerator WaitingForProcessToComplete(Delegate command, string[] args)
        {
            if (command is Action)
            {
                command.DynamicInvoke();
            }
            else if (command is Action<string>)
            {
                command.DynamicInvoke(args.Length == 0 ? string.Empty : args[0]);
            }
            else if (command is Action<string[]>)
            {
                command.DynamicInvoke((object)args);
            }
            else if (command is Func<IEnumerator>)
            {
                yield return ((Func<IEnumerator>)command)();
            }
            else if (command is Func<string, IEnumerator>)
            {
                yield return ((Func<string, IEnumerator>)command)(args.Length == 0 ? string.Empty : args[0]);
            }
            else if (command is Func<string[], IEnumerator>)
            {
                yield return ((Func<string[], IEnumerator>)command)(args);
            }
        }

        public void AddTerminationActionToCurrentProcess(UnityAction action)
        {
            CommandProcess process = topProcess;

            if (process == null)
                return;

            process.onTerminateAction = new UnityEvent();
            process.onTerminateAction.AddListener(action);
        }

        public CommandDatabase CreateSubDatabase(string name)
        {
            name = name.ToLower();

            if (subDatabases.TryGetValue(name, out CommandDatabase db))
            {
                Debug.LogWarning($"A database by the name of '{name}' already exists!");
                return db;
            }

            CommandDatabase newDatabase = new CommandDatabase();
            subDatabases.Add(name, newDatabase);

            return newDatabase;
        }

        public CommandDatabase GetSubDatabase(string name)
        {
            subDatabases.TryGetValue(name.ToLower(), out CommandDatabase db);
            return db;
        }
    }
}
