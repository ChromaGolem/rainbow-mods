using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using RainbowAnalytics.Mods;
using UnityEngine;

namespace RainbowAnalytics.KSP
{
    /// <summary>
    /// The Rainbow Analytics plugin for KSP. On its own it sends nothing: other mods' plugins call
    /// RainbowMod.Register(this, "rbm_...") from their addon's Awake, and Rainbow reports the exceptions
    /// that run through their code to their authors, as the player's settings allow. Starts before the
    /// loading screen and lives for the whole run.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class RainbowAddon : MonoBehaviour
    {
        private static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();
        private static KspHost _host;
        private ApplicationLauncherButton _button;
        private Texture2D _icon;
        private bool _loaded;

        internal static KspSettings Settings { get; private set; }

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            try
            {
                string folder = Path.Combine(KspHost.GameData, Path.Combine("RainbowAnalytics", "PluginData"));
                Settings = new KspSettings(folder);
                _host = new KspHost(folder, Settings, MainThread.Enqueue);
                RainbowModCore.Start(_host);
                // KSP logs every exception a mod throws in a Unity callback (part modules, addons, UI), with
                // its stack, and carries on. The core keeps the ones that run through a registered mod's plugin.
                Application.logMessageReceivedThreaded += OnLog;
                GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
                GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[Rainbow Analytics] Couldn't start, so it stays off: " + e.Message);
            }
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error && type != LogType.Assert) return;
            try
            {
                var mods = _host?.Mods;
                RainbowModCore.ReportLog(condition, stackTrace, mods == null ? null : GameDataIndex.SourceOf(condition, mods));
            }
            catch (Exception)
            {
                // never let error reporting throw inside Unity's logger
            }
        }

        private void Update()
        {
            var scene = HighLogic.LoadedScene;
            if (scene == GameScenes.LOADING || scene == GameScenes.LOADINGBUFFER || scene == GameScenes.PSYSTEM) return;
            if (!_loaded)
            {
                // Loading finished: every plugin is in, and late registrations are too
                _loaded = true;
                RainbowModCore.ModListChanged();
            }
            if (!MainThread.TryDequeue(out Action action)) return;
            try { action(); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Rainbow Analytics] Couldn't show a dialog: " + e.Message); }
        }

        private void OnApplicationQuit() => RainbowModCore.Quit();

        // ─── The toolbar button: the in-game off switch ───────────

        private void AddButton()
        {
            // Only when some mod uses Rainbow: otherwise there's nothing to switch
            if (_button != null || ApplicationLauncher.Instance == null || RainbowModCore.RegisteredMods.Count == 0) return;
            if (_icon == null) _icon = ToolbarIcon.Create();
            _button = ApplicationLauncher.Instance.AddModApplication(
                ShowStatus, ShowStatus, null, null, null, null,
                ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.MAINMENU, _icon);
        }

        private void RemoveButton()
        {
            if (_button == null || ApplicationLauncher.Instance == null) return;
            ApplicationLauncher.Instance.RemoveModApplication(_button);
            _button = null;
        }

        private void ShowStatus()
        {
            _button?.SetFalse(false);
            var settings = Settings;
            if (settings == null) return;
            var core = settings.Core;
            string state = !core.CrashReports ? "off" : core.Mode == RainbowConsentMode.Ask ? "on, asking before each report" : "on";
            string text = "Error reports for the mods below are " + state + ".\n\n" +
                          "Used by: " + string.Join(", ", RainbowModCore.RegisteredMods.ToArray()) + "\n\n" +
                          "Only errors whose stack trace runs through one of those mods' plugins are sent, to that mod's author, " +
                          "with the KSP and mod versions, your GameData folder list, your OS and a random install id. " +
                          "No names, saves or craft.\n\nSettings: GameData/RainbowAnalytics/PluginData/" + KspSettings.FileName;
            var buttons = new[]
            {
                core.CrashReports
                    ? new DialogGUIButton("Turn off", () => settings.Set("sendCrashReports", false), true)
                    : new DialogGUIButton("Turn on", () => settings.Set("sendCrashReports", true), true),
                core.Mode == RainbowConsentMode.Ask
                    ? new DialogGUIButton("Send without asking", () => settings.Set("askBeforeSending", false), true)
                    : new DialogGUIButton("Ask first", () => settings.Set("askBeforeSending", true), true),
                new DialogGUIButton("Close", () => { }, true),
            };
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("RainbowAnalyticsStatus", text, "Rainbow Analytics", HighLogic.UISkin, buttons.Cast<DialogGUIBase>().ToArray()),
                false, HighLogic.UISkin, true, "");
        }
    }

    /// <summary>The toolbar icon, drawn in code so the mod ships no texture for Module Manager or KSP to load: six rainbow bands.</summary>
    internal static class ToolbarIcon
    {
        internal static readonly Color32[] Bands =
        {
            new Color32(0xef, 0x44, 0x44, 0xff), new Color32(0xf9, 0x73, 0x16, 0xff), new Color32(0xea, 0xb3, 0x08, 0xff),
            new Color32(0x22, 0xc5, 0x5e, 0xff), new Color32(0x3b, 0x82, 0xf6, 0xff), new Color32(0xa8, 0x55, 0xf7, 0xff),
        };

        public static Texture2D Create()
        {
            const int size = 38;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // Bands run diagonally, with a transparent 3 px margin like stock icons
                    bool inside = x >= 3 && y >= 3 && x < size - 3 && y < size - 3;
                    int band = Math.Min(Bands.Length - 1, (x + y - 6) * Bands.Length / (2 * (size - 6)));
                    pixels[y * size + x] = inside ? Bands[Math.Max(0, band)] : new Color32(0, 0, 0, 0);
                }
            var texture = new Texture2D(size, size, TextureFormat.ARGB32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }
    }
}
