using System;
using System.Collections.Concurrent;
using RainbowAnalytics.Mods;
using UnityEngine;
using Verse;

namespace RainbowAnalytics.RimWorld
{
    /// <summary>
    /// A hidden object that lives for the whole run: shows Rainbow's dialogs on the main thread when no
    /// loading screen is up, and sends the last batch when the game closes.
    /// </summary>
    internal sealed class MainThread : MonoBehaviour
    {
        private static readonly ConcurrentQueue<Action> Waiting = new ConcurrentQueue<Action>();
        private static bool _started;

        public static void Start()
        {
            if (_started)
                return;
            _started = true;
            var go = new GameObject("RainbowAnalytics");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<MainThread>();
        }

        /// <summary>Runs on the main thread once the game is idle (no long event, a window stack to draw on).</summary>
        public static void WhenIdle(Action action) => Waiting.Enqueue(action);

        private void Update()
        {
            if (Waiting.IsEmpty || LongEventHandler.AnyEventNowOrWaiting || Find.WindowStack == null)
                return;
            if (!Waiting.TryDequeue(out Action action))
                return;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Warning("[Rainbow Analytics] Couldn't show a dialog: " + ex.Message);
            }
        }

        private void OnApplicationQuit() => RainbowModCore.Quit();
    }
}
