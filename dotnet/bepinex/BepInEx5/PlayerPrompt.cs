using System;
using UnityEngine;

namespace RainbowAnalytics.Mods.BepInEx
{
    /// <summary>
    /// The one-time notice and the ask-mode question, as a small IMGUI window in the corner (the way
    /// BepInEx's own config manager draws). Set from the core's thread, drawn in OnGUI.
    /// </summary>
    internal sealed class PlayerPrompt
    {
        private const float NoticeSeconds = 25f;
        private readonly object _lock = new object();
        private readonly Action _turnOff;
        private string _title, _text;
        private Action<RainbowAskAnswer> _answer;
        private float _shownAt = -1;
        private Rect _rect = new Rect(20, 20, 460, 10);

        public PlayerPrompt(Action turnOff) { _turnOff = turnOff; }

        public void ShowNotice(string title, string text)
        {
            lock (_lock) { _title = title; _text = text; _answer = null; _shownAt = -1; }
        }

        public void Ask(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
        {
            lock (_lock)
            {
                // A question still open answers No before the next one replaces it
                _answer?.Invoke(RainbowAskAnswer.No);
                _title = "Rainbow Analytics";
                _text = request.Question + "\n\n" + request.Summary + "\n\n" + request.Details;
                _answer = answer;
                _shownAt = -1;
            }
        }

        public void Draw()
        {
            string title, text;
            bool asking;
            lock (_lock)
            {
                if (_text == null) return;
                title = _title; text = _text; asking = _answer != null;
                if (_shownAt < 0) _shownAt = Time.realtimeSinceStartup;
                // The notice goes away on its own; a question waits for the player
                if (!asking && Time.realtimeSinceStartup - _shownAt > NoticeSeconds) { _text = null; return; }
            }
            try
            {
                _rect = GUILayout.Window(0x5A1B0, _rect, _ => Body(text, asking), title, GUILayout.Width(460));
            }
            catch (Exception) { lock (_lock) _text = null; }
        }

        private void Body(string text, bool asking)
        {
            GUILayout.Label(text);
            GUILayout.BeginHorizontal();
            if (asking)
            {
                if (GUILayout.Button("Don't send")) Answer(RainbowAskAnswer.No);
                if (GUILayout.Button("Send")) Answer(RainbowAskAnswer.Yes);
                if (GUILayout.Button("Always send")) Answer(RainbowAskAnswer.Always);
            }
            else
            {
                if (GUILayout.Button("OK")) Close();
                if (GUILayout.Button("Turn off")) { _turnOff(); Close(); }
            }
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        private void Answer(RainbowAskAnswer answer)
        {
            Action<RainbowAskAnswer> callback;
            lock (_lock) { callback = _answer; _answer = null; _text = null; }
            callback?.Invoke(answer);
        }

        private void Close()
        {
            lock (_lock) _text = null;
        }
    }
}
