using System;
using System.Collections.Concurrent;
using Microsoft.Xna.Framework;
using RainbowAnalytics.Mods;
using Terraria;
using Terraria.ModLoader;

namespace RainbowAnalytics
{
    /// <summary>
    /// Rainbow's two chat messages: the one-time notice, and in ask mode "send this report?". The core
    /// may call from any thread; messages wait here until the game thread is in a world, where chat
    /// is visible, and the answer comes from /rainbow yes|always|no.
    /// </summary>
    public sealed class RainbowSystem : ModSystem
    {
        private static readonly ConcurrentQueue<Action> Waiting = new ConcurrentQueue<Action>();
        private static readonly ConcurrentQueue<Action<RainbowAskAnswer>> Unanswered = new ConcurrentQueue<Action<RainbowAskAnswer>>();

        public static void WhenInWorld(Action action) => Waiting.Enqueue(action);

        public static void Chat(string text) => Main.NewText(text, Color.White);

        public static void Ask(string modName, Action<RainbowAskAnswer> answer)
        {
            Unanswered.Enqueue(answer);
            WhenInWorld(() => Chat(ModContent.GetInstance<RainbowAnalytics>().GetLocalization("Ask").Format(modName)));
        }

        /// <summary>Answers the oldest waiting question; false if none is waiting.</summary>
        public static bool Answer(RainbowAskAnswer answer)
        {
            if (!Unanswered.TryDequeue(out Action<RainbowAskAnswer> callback))
                return false;
            callback(answer);
            if (answer == RainbowAskAnswer.Always)
            {
                while (Unanswered.TryDequeue(out callback))
                    callback(RainbowAskAnswer.Always);
            }
            return true;
        }

        public override void PostUpdateEverything()
        {
            if (Main.dedServ || Main.gameMenu || Waiting.IsEmpty)
                return;
            if (Waiting.TryDequeue(out Action action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Mod.Logger.Warn("Couldn't show a chat message: " + ex.Message);
                }
            }
        }

        public override void Unload()
        {
            while (Waiting.TryDequeue(out _)) { }
            while (Unanswered.TryDequeue(out _)) { }
        }
    }
}
