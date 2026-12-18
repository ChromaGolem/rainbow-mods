using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// The two in-game messages Rainbow shows: the one-time notice and, in ask mode, "send this
    /// report?". The core may ask from any thread; these wait for the game thread (UpdateTicked) and
    /// for a moment when the player is free (no menu, dialogue or cutscene), so they never interrupt
    /// a festival or a shop.
    ///
    /// The game's own types (Game1, Response, GameLocation) are reached by reflection so this mod
    /// builds against SMAPI alone. If any of them is missing in a future game version, the message
    /// stays in the SMAPI console and nothing throws.
    /// </summary>
    internal sealed class StardewUi
    {
        private readonly IMonitor _monitor;
        private readonly ITranslationHelper _i18n;
        private readonly ConcurrentQueue<Action> _waiting = new ConcurrentQueue<Action>();
        private bool _broken;

        public StardewUi(IMonitor monitor, ITranslationHelper i18n)
        {
            _monitor = monitor;
            _i18n = i18n;
        }

        public void ShowMessageWhenFree(string text) => _waiting.Enqueue(() => Game.ObjectDialogue(text));

        public void AskWhenFree(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
        {
            string modName = ModNames(request);
            string question = _i18n.Get("ask.question", new { mod = modName });
            _monitor.Log(question + " (answer in game, or turn this off with: rainbow ask off)", LogLevel.Info);
            _waiting.Enqueue(() => Game.Question(question, new[]
            {
                ("yes", (string)_i18n.Get("ask.yes")),
                ("always", (string)_i18n.Get("ask.always")),
                ("no", (string)_i18n.Get("ask.no")),
            }, key => answer(key switch
            {
                "yes" => RainbowAskAnswer.Yes,
                "always" => RainbowAskAnswer.Always,
                _ => RainbowAskAnswer.No,
            })));
        }

        /// <summary>Called every tick on the game thread: shows one waiting message once the player is free.</summary>
        public void Tick()
        {
            if (_broken || _waiting.IsEmpty || !Context.IsPlayerFree)
                return;
            if (!_waiting.TryDequeue(out Action show))
                return;
            try
            {
                show();
            }
            catch (Exception ex)
            {
                _broken = true;
                _monitor.Log($"Couldn't show an in-game message, so Rainbow will use the console only: {ex.GetBaseException().Message}", LogLevel.Trace);
            }
        }

        /// <summary>Game1.version, e.g. "1.6.15".</summary>
        public static string GameVersion()
        {
            try
            {
                return Game.Game1?.GetField("version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Thin reflection over the game's dialogue API.</summary>
        private static class Game
        {
            private static Assembly _assembly;
            private static Assembly Assembly => _assembly ??= AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "Stardew Valley");

            public static Type Game1 => Assembly?.GetType("StardewValley.Game1");

            /// <summary>Game1.drawObjectDialogue(text): the plain dialogue box signs and objects use.</summary>
            public static void ObjectDialogue(string text)
            {
                MethodInfo draw = Game1.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .First(m => m.Name == "drawObjectDialogue" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                draw.Invoke(null, new object[] { text });
            }

            /// <summary>
            /// Game1.currentLocation.createQuestionDialogue(question, Response[], afterQuestionBehavior):
            /// the question box with answers that the game uses for "Go to sleep for the night?".
            /// </summary>
            public static void Question(string question, (string key, string text)[] answers, Action<string> picked)
            {
                Type responseType = Assembly.GetType("StardewValley.Response", true);
                Type locationType = Assembly.GetType("StardewValley.GameLocation", true);
                Type behaviorType = locationType.GetNestedType("afterQuestionBehavior", BindingFlags.Public)
                    ?? throw new MissingMemberException("GameLocation.afterQuestionBehavior");

                Array responses = Array.CreateInstance(responseType, answers.Length);
                for (int i = 0; i < answers.Length; i++)
                    responses.SetValue(Activator.CreateInstance(responseType, answers[i].key, answers[i].text), i);

                // afterQuestionBehavior(Farmer who, string whichAnswer): bind to a closure taking (object, string)
                var target = new AnswerTarget(picked);
                Delegate callback = Delegate.CreateDelegate(behaviorType, target, typeof(AnswerTarget).GetMethod(nameof(AnswerTarget.Answer)));

                object location = Game1.GetProperty("currentLocation", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                    ?? Game1.GetField("currentLocation", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                MethodInfo create = locationType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .First(m => m.Name == "createQuestionDialogue"
                        && m.GetParameters().Length >= 3
                        && m.GetParameters()[0].ParameterType == typeof(string)
                        && m.GetParameters()[1].ParameterType == responses.GetType()
                        && m.GetParameters()[2].ParameterType == behaviorType);
                object[] args = create.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
                args[0] = question;
                args[1] = responses;
                args[2] = callback;
                create.Invoke(location, args);
            }
        }

        private sealed class AnswerTarget
        {
            private readonly Action<string> _picked;
            public AnswerTarget(Action<string> picked) => _picked = picked;
            public void Answer(object who, string whichAnswer) => _picked(whichAnswer);
        }

        /// <summary>"More Kegs" or "More Kegs, Better Beds": the mods this report would go to.</summary>
        internal static string ModNames(RainbowAskRequest request) =>
            request?.ModNames != null && request.ModNames.Count > 0 ? string.Join(", ", request.ModNames) : "A mod";
    }
}
