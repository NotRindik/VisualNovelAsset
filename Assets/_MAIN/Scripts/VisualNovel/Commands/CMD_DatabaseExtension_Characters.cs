using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using CHARACTERS;
using System.Linq;

namespace COMMANDS
{
    public class CMD_DatabaseExtension_Characters : CMD_DatabaseExtension
    {
        private static string[] PARAM_ENABLED => new string[] { "-e", "-enable" };
        private static string[] PARAM_IMMEDIATE => new string[] { "-i", "-immediate" };
        private static string[] PARAM_SPEED => new string[] { "-spd", "-speed" };
        private static string[] PARAM_SMOOTH => new string[] { "-sm", "-smooth" };
        private static string PARAM_XPOS => "-x";
        private static string PARAM_YPOS => "-y";

        public const string DATABASE_CHARACTERS_BASE = "characters";
        public const string DATABASE_CHARACTERS_SPRITE = "characters_sprite";
        public const string DATABASE_CHARACTERS_LIVE2D = "characters_live2D";
        public const string DATABASE_CHARACTERS_MODEL3D = "characters_model3D";

        new public static void Extend(CommandDatabase database)
        {
            database.AddCommand("createcharacter", new Func<string[], IEnumerator>(CreateCharacter));
            database.AddCommand("preloadcharacter", new Action<string[]>(PreloadCharacters));
            database.AddCommand("movecharacter", new Func<string[], IEnumerator>(MoveCharacter));
            database.AddCommand("show", new Func<string[], IEnumerator>(ShowAll));
            database.AddCommand("hide", new Func<string[], IEnumerator>(HideAll));
            database.AddCommand("sort", new Action<string[]>(Sort));
            database.AddCommand("highlight", new Func<string[], IEnumerator>(HighlightAll));
            database.AddCommand("unhighlight", new Func<string[], IEnumerator>(UnHighlightAll));

            //Добавляем команды персонажам
            CommandDatabase baseCommands = CommandManager.instance.CreateSubDatabase(DATABASE_CHARACTERS_BASE);
            baseCommands.AddCommand("move", new Func<string[], IEnumerator>(MoveCharacter));
            baseCommands.AddCommand("show", new Func<string[], IEnumerator>(Show));
            baseCommands.AddCommand("hide", new Func<string[], IEnumerator>(Hide));
            baseCommands.AddCommand("setpriority", new Action<string[]>(SetPriority));
            baseCommands.AddCommand("setposition", new Action<string[]>(SetPosition));
            baseCommands.AddCommand("setcolor", new Func<string[], IEnumerator>(SetColor));
            baseCommands.AddCommand("highlight", new Func<string[], IEnumerator>(Highlight));
            baseCommands.AddCommand("unhighlight", new Func<string[], IEnumerator>(UnHighlight));
            baseCommands.AddCommand("faceright", new Action<string[]>(FaceRight));

            //Добавляем персонажам специфичные базыданных
            CommandDatabase spriteCommands = CommandManager.instance.CreateSubDatabase(DATABASE_CHARACTERS_SPRITE);
            spriteCommands.AddCommand("setsprite", new Func<string[], IEnumerator>(SetSprite));
            spriteCommands.AddCommand("playanimation", new Action<string[]>(PlayAnimation));

            CommandManager.instance.AddSubCommandResolver(ResolveCharacterCommand);
        }

        private static bool ResolveCharacterCommand(string databaseName, string commandName, ref string[] args, out Delegate command)
        {
            command = null;
            CharacterManager manager = CharacterManager.instance;

            if (manager == null)
                return false;

            bool exists = manager.HasCharacter(databaseName);
            if (!exists && !manager.IsCharacterPending(databaseName))
                return false;

            List<string> newArgs = new List<string>(args);
            newArgs.Insert(0, databaseName);
            args = newArgs.ToArray();

            if (!exists)
            {
                string characterName = databaseName;
                string pendingCommand = commandName;
                command = new Func<string[], IEnumerator>(data => RunWhenCreated(characterName, pendingCommand, data));
                return true;
            }

            command = FindCharacterCommand(databaseName, commandName);
            return true;
        }

        private static Delegate FindCharacterCommand(string characterName, string commandName)
        {
            CommandDatabase db = CommandManager.instance.GetSubDatabase(DATABASE_CHARACTERS_BASE);
            if (db != null && db.HasCommand(commandName))
                return db.GetCommand(commandName);

            CharacterConfigData characterConfigData = CharacterManager.instance.GetCharacterConfig(characterName);
            string typeDatabaseName = null;
            switch (characterConfigData.characterType)
            {
                case Character.CharacterType.Sprite:
                case Character.CharacterType.SpriteSheet:
                    typeDatabaseName = DATABASE_CHARACTERS_SPRITE;
                    break;
                case Character.CharacterType.Live2D:
                    typeDatabaseName = DATABASE_CHARACTERS_LIVE2D;
                    break;
                case Character.CharacterType.Model3D:
                    typeDatabaseName = DATABASE_CHARACTERS_MODEL3D;
                    break;
            }

            db = typeDatabaseName != null ? CommandManager.instance.GetSubDatabase(typeDatabaseName) : null;
            if (db != null && db.HasCommand(commandName))
                return db.GetCommand(commandName);

            Debug.LogError($"Command Manager was unable to execute command '{commandName}' on character '{characterName}'. The character name or command may be invalid.");
            return null;
        }

        private static IEnumerator RunWhenCreated(string characterName, string commandName, string[] data)
        {
            bool started = false;
            CommandManager.instance.AddTerminationActionToCurrentProcess(() =>
            {
                if (started || CharacterManager.instance == null)
                    return;

                started = true;
                CharacterManager.instance.FinishPendingCreation(characterName);
                if (CharacterManager.instance.HasCharacter(characterName))
                    InvokeImmediately(FindCharacterCommand(characterName, commandName), data);
            });

            while (CharacterManager.instance != null && !CharacterManager.instance.HasCharacter(characterName))
            {
                if (!CharacterManager.instance.IsCharacterPending(characterName))
                    yield break;
                yield return null;
            }

            if (started || CharacterManager.instance == null)
                yield break;

            started = true;
            Delegate command = FindCharacterCommand(characterName, commandName);
            if (command is Func<string[], IEnumerator> routine)
                yield return routine(data);
            else
                InvokeImmediately(command, data);
        }

        private static void InvokeImmediately(Delegate command, string[] data)
        {
            switch (command)
            {
                case Action<string[]> action: action(data); break;
                case Action<string> single: single(data.Length > 0 ? data[0] : string.Empty); break;
                case Action simple: simple(); break;
                case Func<string[], IEnumerator> routine: CharacterManager.instance.StartCoroutine(routine(data)); break;
            }
        }
        private static IEnumerator CreateCharacter(string[] data)
        {
            if (data.Length == 0 || string.IsNullOrWhiteSpace(data[0]))
                yield break;

            string characterName = data[0];
            var parameters = ConvertDataToParameters(data);
            parameters.TryGetValue(PARAM_ENABLED, out bool enable, defaultValue: false);
            parameters.TryGetValue(PARAM_IMMEDIATE, out bool immediate, defaultValue: false);

            CharacterManager manager = CharacterManager.instance;
            string name = CharacterManager.GetCharacterNamePart(characterName);

            if (manager.HasCharacter(name) || manager.IsCharacterPending(name))
            {
                Debug.LogWarning($"A Character called '{name}' already exists or is being created. Did not create the character");
                yield break;
            }

            ResourceRequest request = manager.PreloadCharacter(characterName);
            bool finished = false;

            void Finish()
            {
                if (finished)
                    return;

                finished = true;
                manager.EndPendingCreation(name);
                Character character = manager.CreateCharacter(characterName);

                if (!enable || character == null)
                    return;

                if (immediate)
                    character.isVisible = true;
                else
                    character.Show();
            }

            manager.BeginPendingCreation(name, Finish);
            CommandManager.instance.AddTerminationActionToCurrentProcess(Finish);

            while (request != null && !request.isDone && !finished)
                yield return null;

            Finish();
        }

        private static void PreloadCharacters(string[] data)
        {
            foreach (string name in data)
            {
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("-"))
                    CharacterManager.instance.PreloadCharacter(name);
            }
        }

        private static void Sort(string[] data)
        {
            CharacterManager.instance.SortCharacters(data);
        }

        private static IEnumerator MoveCharacter(string[] data)
        {
            string characterName = data[0];
            Character character = CharacterManager.instance.GetCharacter(characterName);

            if (character == null)
                yield break;

            float x = 0, y = 0;
            float speed = 1;
            bool smooth = false;
            bool immediate = false;

            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(PARAM_XPOS, out x);

            parameters.TryGetValue(PARAM_YPOS,out y);

            parameters.TryGetValue(PARAM_SPEED,out speed, defaultValue: 1);

            parameters.TryGetValue(PARAM_SMOOTH,out smooth, defaultValue: false);

            parameters.TryGetValue(PARAM_IMMEDIATE,out immediate, defaultValue: false);

            Vector2 position = new Vector2(x,y);

            if (immediate)
                character.SetPosition(position);
            else
            {  
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { character?.SetPosition(position); });
                yield return character.MoveToPosition(position, speed, smooth);
            }
        }

        private static IEnumerator ShowAll(string[] data)
        {
            List<Character> characters = new List<Character>();
            bool immediate = false;

            foreach (string s in data)
            {
                Character character = CharacterManager.instance.GetCharacter(s, createIfDoesNotExist: false);
                if (character != null)
                    characters.Add(character);
            }

            if (characters.Count == 0)
                yield break;

            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(PARAM_IMMEDIATE, out immediate, defaultValue: false);

            foreach(Character character in characters)
            {
                if (immediate)
                    character.isVisible = true;
                else
                    character.Show();
            }

            if (!immediate)
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() =>
                {
                    foreach (Character character in characters)
                        character.isVisible = true;
                });
                while (characters.Any(c => c.isRevealing))
                    yield return null;
            }
        }
        private static IEnumerator HideAll(string[] data)
        {
            List<Character> characters = new List<Character>();
            bool immediate = false;
            float speed = 1f;

            foreach (string s in data)
            {
                Character character = CharacterManager.instance.GetCharacter(s, createIfDoesNotExist: false);
                if (character != null)
                    characters.Add(character);
            }

            if (characters.Count == 0)
                yield break;

            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(PARAM_IMMEDIATE, out immediate, defaultValue: false);
            parameters.TryGetValue(PARAM_SPEED, out speed, defaultValue: 1f);

            foreach (Character character in characters)
            {
                if (immediate)
                    character.isVisible = false;
                else
                    character.Hide(speed);
            }

            if (!immediate)
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() =>
                {
                    foreach (Character character in characters)
                        character.isVisible = false;
                });
                while (characters.Any(c => c.isHiding))
                    yield return null;
            }
        }

        private static IEnumerator Show(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0]);

            if (character == null)
                yield break;

            bool immediate = false;
            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(new string[] {"-i","-immediate"}, out immediate, defaultValue: false);

            if (immediate)
                character.isVisible = true;
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { if (character != null) character.isVisible = true; });

                yield return character.Show();
            }
        }

        private static IEnumerator Hide(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0]);

            if (character == null)
                yield break;

            bool immediate = false;
            var parameters = ConvertDataToParameters(data);

            parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: false);

            if (immediate)
                character.isVisible = false;
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { if (character != null) character.isVisible = false; });

                yield return character.Hide();
            }
        }

        public static void SetPosition(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0]);
            float x = 0, y = 0;

            if (character == null || data.Length < 2)
                return;

            var parameters = ConvertDataToParameters(data, 1);

            parameters.TryGetValue(PARAM_XPOS, out x, defaultValue: 0);
            parameters.TryGetValue(PARAM_YPOS, out y, defaultValue: 0);

            character.SetPosition(new Vector2(x, y));
        }

        public static void FaceRight(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0]);

            if (character == null || data.Length < 2)
                return;

            var parameters = ConvertDataToParameters(data, 1);


            character.FaceRight();
        }

        public static void SetPriority(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0], createIfDoesNotExist: false);
            int priority;

            if (character == null || data.Length < 2)
                return;

            if (!int.TryParse(data[1], out priority))
                priority = 0;

            character.SetPriority(priority);
        }

        public static IEnumerator SetColor(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0], createIfDoesNotExist: false);
            string colorName;
            float speed;
            bool immediate;

            if (character == null || data.Length < 2)
                yield break;

            var parameters = ConvertDataToParameters(data,startingIndex:1);

            parameters.TryGetValue(new string[] { "-c", "-color" }, out colorName);

            bool specifiedSpeed = parameters.TryGetValue(new string[] { "-spd", "-speed" }, out speed, defaultValue: 1f);

            if (!specifiedSpeed)
                parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: true);
            else
                immediate = false;

            Color color = Color.white;
            color = color.GetColorFromName(colorName);

            if (immediate)
                character.SetColor(color);
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { character?.SetColor(color); });
                character.TransitionColor(color, speed);
            }

            yield break;
        }

        public static IEnumerator Highlight(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0],createIfDoesNotExist:false) as Character;

            if (character == null)
                yield break;

            bool immediate = false;
            var parameters = ConvertDataToParameters(data,startingIndex: 1);

            parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: false);

            if (immediate)
                character.Highlight(immediate: true);
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { character?.Highlight(immediate: true); });

                yield return character.Highlight();
            }
        }
        public static IEnumerator UnHighlight(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0], createIfDoesNotExist: false);

            if (character == null)
                yield break;

            bool immediate = false;
            var parameters = ConvertDataToParameters(data, startingIndex: 1);

            parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: false);

            if (immediate)
                character.UnHighlight(immediate: true);
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { character?.UnHighlight(immediate: true); });

                yield return character.UnHighlight();
            }
        }

        public static IEnumerator HighlightAll(string[] data)
        {
            List<Character> characters = new List<Character>();
            bool immediate = false;
            bool handleUnspecifiedCharacters = true;
            List<Character> unspecifiedCharacters = new List<Character>();

            for (int i = 0; i < data.Length; i++)
            {
                Character character = CharacterManager.instance.GetCharacter(data[i], createIfDoesNotExist: false);
                if (character != null)
                    characters.Add(character);
            }

            if (characters.Count == 0)
                yield break;

            
            var parameters = ConvertDataToParameters(data, startingIndex: 1);

            parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: false);
            parameters.TryGetValue(new string[] { "-o", "-only" }, out handleUnspecifiedCharacters, defaultValue: false);

            foreach (Character character in characters)
                character.Highlight(immediate: immediate);

            if (handleUnspecifiedCharacters)
            {
                foreach (Character character in CharacterManager.instance.allCharacters)
                {
                    if (characters.Contains(character))
                        continue;

                    unspecifiedCharacters.Add(character);
                    character.UnHighlight(immediate: immediate);
                }
            }

            if (!immediate)
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => 
                {
                    foreach (var character in characters)
                        character.Highlight(immediate: true);

                    if (!handleUnspecifiedCharacters) return;

                    foreach (var character in unspecifiedCharacters)
                        character.UnHighlight(immediate: true);
                });
            }
        }

        public static IEnumerator UnHighlightAll(string[] data)
        {
            List<Character> characters = new List<Character>();
            bool immediate = false;
            bool handleUnspecifiedCharacters = true;
            List<Character> unspecifiedCharacters = new List<Character>();

            for (int i = 0; i < data.Length; i++)
            {
                Character character = CharacterManager.instance.GetCharacter(data[i], createIfDoesNotExist: false);
                if (character != null)
                    characters.Add(character);
            }

            if (characters.Count == 0)
                yield break;


            var parameters = ConvertDataToParameters(data, startingIndex: 1);

            parameters.TryGetValue(new string[] { "-i", "-immediate" }, out immediate, defaultValue: false);
            parameters.TryGetValue(new string[] { "-o", "-only" }, out handleUnspecifiedCharacters, defaultValue: false);

            foreach (Character character in characters)
                character.UnHighlight(immediate: immediate);

            if (handleUnspecifiedCharacters)
            {
                foreach (Character character in CharacterManager.instance.allCharacters)
                {
                    if (characters.Contains(character))
                        continue;

                    unspecifiedCharacters.Add(character);
                    character.Highlight(immediate: immediate);
                }
            }

            if (!immediate)
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() =>
                {
                    foreach (var character in characters)
                        character.UnHighlight(immediate: true);

                    if (!handleUnspecifiedCharacters) return;

                    foreach (var character in unspecifiedCharacters)
                        character.Highlight(immediate: true);
                });

                while (characters.Any(c => c.isUnHighliting) || (handleUnspecifiedCharacters && unspecifiedCharacters.Any(uc => uc.isHighliting)))
                    yield return null;
            }
        }
        public static void PlayAnimation(string[] data)
        {
            Character character = CharacterManager.instance.GetCharacter(data[0], createIfDoesNotExist: false) as Character_Sprite;

            Animator animator = character.animator;
            string animationName;
            var parameters = ConvertDataToParameters(data, startingIndex: 1);

            parameters.TryGetValue(new string[] { "-n", "-name" }, out animationName);

            animator.Play(animationName);
        }


        public static IEnumerator SetSprite(string[] data)
        {
            Character_Sprite character = CharacterManager.instance.GetCharacter(data[0], createIfDoesNotExist: false) as Character_Sprite;
            int layer = 0;
            string spriteName;
            bool immediate = false;
            float speed;

            if (character == null || data.Length < 2)
                yield break;

            var parameters = ConvertDataToParameters(data, startingIndex: 1);

            parameters.TryGetValue(new string[] { "-s", "-sprite" }, out spriteName);
            parameters.TryGetValue(new string[] { "-l", "-layer" }, out layer,defaultValue: 0);

            bool specifiedSpeed = parameters.TryGetValue(PARAM_SPEED, out speed, defaultValue: 0.1f);

            if (!specifiedSpeed)
                parameters.TryGetValue(PARAM_IMMEDIATE, out immediate, defaultValue: true);

            Sprite sprite = character.GetSprite(spriteName);

            if (sprite == null)
                yield break;

            if (immediate)
            {
                character.SetSprite(sprite, layer);
            }
            else
            {
                CommandManager.instance.AddTerminationActionToCurrentProcess(() => { character?.SetSprite(sprite, layer); });
                yield return character.TransitionSprite(sprite, layer, speed);
            }
        }
    }
}