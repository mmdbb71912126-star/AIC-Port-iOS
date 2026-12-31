using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIC.iOS
{
    /// <summary>
    /// AIC On-Screen Touch Controller for iOS
    /// Automatically injects virtual thumbstick and action buttons into XX.IN / XX.KEY.
    /// </summary>
    public class AICTouchOverlay : MonoBehaviour
    {
        private static AICTouchOverlay _instance;
        private static readonly List<string> _errLines = new List<string>(8);
        private static bool _logHooked;
        private static string _logHint = "";
        private static float _lastLogRead = -10f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        public static void AutoInit()
        {
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            Application.targetFrameRate = 60;

            if (!_logHooked)
            {
                _logHooked = true;
                Application.logMessageReceived += OnUnityLog;
            }

            if (_instance == null)
            {
                var go = new GameObject("[AIC_TouchOverlay]");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<AICTouchOverlay>();
            }
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error && type != LogType.Assert) return;
            try
            {
                string head = condition == null ? "" : condition.Replace("\r", "");
                int nl = head.IndexOf('\n');
                if (nl >= 0) head = head.Substring(0, nl);
                string trace = "";
                if (!string.IsNullOrEmpty(stackTrace))
                {
                    string[] st = stackTrace.Replace("\r", "").Split('\n');
                    int maxLines = Math.Min(st.Length, 8);
                    for (int i = 0; i < maxLines; i++)
                    {
                        if (string.IsNullOrEmpty(st[i])) continue;
                        if (trace.Length > 0) trace += " | ";
                        trace += st[i].Trim();
                    }
                }
                string line = head + (trace.Length > 0 ? "\n  " + trace : "");
                if (line.Length > 1000) line = line.Substring(0, 1000) + "...";
                lock (_errLines)
                {
                    if (!_errLines.Contains(line))
                    {
                        _errLines.Add(line);
                        if (_errLines.Count > 5) _errLines.RemoveAt(0);
                    }
                }
            }
            catch { }
        }

        // Layout constants
        private float scale = 1f;
        private Rect leftStickArea;
        private Rect btnJump, btnAtk, btnMagic, btnEvade, btnRun, btnMenu, btnMap;

        // Joystick state
        private Vector2 stickOrigin;
        private Vector2 stickCurrent;
        private bool isStickActive;
        private int stickFingerId = -1;

        // Button state
        private bool pressedJump, pressedAtk, pressedMagic, pressedEvade, pressedRun, pressedMenu, pressedMap;

        void Awake()
        {
            UpdateLayout();
        }

        void UpdateLayout()
        {
            float w = Screen.width;
            float h = Screen.height;
            // Base scale on screen height (assuming reference height 1080)
            scale = Mathf.Max(1.0f, h / 1080f);

            float padSize = 260f * scale;
            leftStickArea = new Rect(40f * scale, h - padSize - 40f * scale, padSize, padSize);

            float btnRadius = 85f * scale;
            float rightMargin = w - 40f * scale;
            float bottomMargin = h - 40f * scale;

            // Action cluster layout (Diamond layout on right)
            btnJump = new Rect(rightMargin - btnRadius * 2.2f, bottomMargin - btnRadius * 1.5f, btnRadius, btnRadius);
            btnAtk = new Rect(rightMargin - btnRadius * 3.5f, bottomMargin - btnRadius * 2.5f, btnRadius, btnRadius);
            btnMagic = new Rect(rightMargin - btnRadius * 2.2f, bottomMargin - btnRadius * 3.8f, btnRadius, btnRadius);
            btnEvade = new Rect(rightMargin - btnRadius * 0.9f, bottomMargin - btnRadius * 2.5f, btnRadius, btnRadius);
            btnRun = new Rect(rightMargin - btnRadius * 0.9f, bottomMargin - btnRadius * 4.0f, btnRadius * 0.9f, btnRadius * 0.9f);

            // Top utility buttons
            float topBtnSize = 70f * scale;
            btnMenu = new Rect(w - topBtnSize - 40f * scale, 30f * scale, topBtnSize, topBtnSize);
            btnMap = new Rect(40f * scale, 30f * scale, topBtnSize, topBtnSize);
        }

        void Update()
        {
            // Reset button states
            pressedJump = false;
            pressedAtk = false;
            pressedMagic = false;
            pressedEvade = false;
            pressedRun = false;
            pressedMenu = false;
            pressedMap = false;

            // Process Touch inputs
            int touchCount = Input.touchCount;
            bool stickStillActive = false;

            for (int i = 0; i < touchCount; i++)
            {
                Touch t = Input.GetTouch(i);
                Vector2 screenPos = new Vector2(t.position.x, Screen.height - t.position.y); // Flip Y for GUI

                // Check Left Joystick
                if (t.fingerId == stickFingerId)
                {
                    if (t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary)
                    {
                        stickCurrent = screenPos;
                        stickStillActive = true;
                    }
                    else if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
                    {
                        stickFingerId = -1;
                        isStickActive = false;
                    }
                }
                else if (leftStickArea.Contains(screenPos) && !isStickActive && t.phase == TouchPhase.Began)
                {
                    stickFingerId = t.fingerId;
                    stickOrigin = screenPos;
                    stickCurrent = screenPos;
                    isStickActive = true;
                    stickStillActive = true;
                }

                // Check Action Buttons
                if (btnJump.Contains(screenPos)) pressedJump = true;
                if (btnAtk.Contains(screenPos)) pressedAtk = true;
                if (btnMagic.Contains(screenPos)) pressedMagic = true;
                if (btnEvade.Contains(screenPos)) pressedEvade = true;
                if (btnRun.Contains(screenPos)) pressedRun = true;
                if (btnMenu.Contains(screenPos)) pressedMenu = true;
                if (btnMap.Contains(screenPos)) pressedMap = true;
            }

            if (!stickStillActive)
            {
                isStickActive = false;
                stickFingerId = -1;
            }

            // Feed into XX.IN / XX.KEY
            ApplyInputToGame();
        }

        private void ApplyInputToGame()
        {
            try
            {
                if (XX.IN.KA == null) return;

                // 1. Directional Vector from Stick
                if (isStickActive)
                {
                    Vector2 delta = stickCurrent - stickOrigin;
                    float threshold = 25f * scale;
                    if (delta.magnitude > threshold)
                    {
                        Vector2 dir = delta.normalized;
                        if (dir.x > 0.35f)
                        {
                            XX.IN.KA.mvRA = Mathf.Max(XX.IN.KA.mvRA, 1f);
                            XX.IN.pd_bits |= XX.IN.PB.R;
                        }
                        if (dir.x < -0.35f)
                        {
                            XX.IN.KA.mvLA = Mathf.Max(XX.IN.KA.mvLA, 1f);
                            XX.IN.pd_bits |= XX.IN.PB.L;
                        }
                        if (dir.y < -0.35f) // Up on screen
                        {
                            XX.IN.KA.mvTA = Mathf.Max(XX.IN.KA.mvTA, 1f);
                            XX.IN.pd_bits |= XX.IN.PB.T;
                        }
                        if (dir.y > 0.35f) // Down on screen
                        {
                            XX.IN.KA.mvBA = Mathf.Max(XX.IN.KA.mvBA, 1f);
                            XX.IN.pd_bits |= XX.IN.PB.B;
                        }
                    }
                }

                // 2. Action Buttons
                if (pressedJump) XX.IN.KA.mvJUMP = Mathf.Max(XX.IN.KA.mvJUMP, 1f);
                if (pressedAtk) XX.IN.KA.mvZ = Mathf.Max(XX.IN.KA.mvZ, 1f);
                if (pressedMagic) XX.IN.KA.mvX = Mathf.Max(XX.IN.KA.mvX, 1f);
                if (pressedEvade) XX.IN.KA.mvC = Mathf.Max(XX.IN.KA.mvC, 1f);
                if (pressedRun) XX.IN.KA.mvRUN = Mathf.Max(XX.IN.KA.mvRUN, 1f);
                if (pressedMenu) XX.IN.KA.mvMENU = Mathf.Max(XX.IN.KA.mvMENU, 1f);
                if (pressedMap) XX.IN.KA.mvCHECK = Mathf.Max(XX.IN.KA.mvCHECK, 1f);
            }
            catch
            {
                // Safety guard during scene transition
            }
        }

        void OnGUI()
        {
            // Semi-transparent style
            var prevColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.45f);

            // Draw Joystick Base & Knob
            GUI.Box(leftStickArea, "PAD");
            if (isStickActive)
            {
                float knobRadius = 60f * scale;
                Rect knobRect = new Rect(stickCurrent.x - knobRadius / 2f, stickCurrent.y - knobRadius / 2f, knobRadius, knobRadius);
                GUI.color = new Color(0.3f, 0.8f, 1f, 0.75f);
                GUI.Box(knobRect, "");
            }

            // Draw Action Buttons
            GUI.color = pressedJump ? new Color(1f, 0.9f, 0.3f, 0.8f) : new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnJump, "JUMP\n(A)");

            GUI.color = pressedAtk ? new Color(1f, 0.3f, 0.3f, 0.8f) : new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnAtk, "ATK\n(X)");

            GUI.color = pressedMagic ? new Color(0.8f, 0.4f, 1f, 0.8f) : new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnMagic, "MAGIC\n(Y)");

            GUI.color = pressedEvade ? new Color(0.3f, 1f, 0.5f, 0.8f) : new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnEvade, "DASH\n(B)");

            GUI.color = pressedRun ? new Color(1f, 0.6f, 0.2f, 0.8f) : new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnRun, "RUN");

            // Utility buttons
            GUI.color = new Color(1f, 1f, 1f, 0.45f);
            GUI.Box(btnMenu, "MENU");
            GUI.Box(btnMap, "MAP");

            // Build marker for verifying the installed IPA version
            GUI.color = new Color(1f, 0.9f, 0.35f, 0.85f);
            GUI.Label(new Rect(Screen.width * 0.5f - 80f, 4f, 160f, 24f), "AIC build 25", GUI.skin.label);

            GUI.color = prevColor;

            // Runtime error panel: only shown when Unity logged an exception/error.
            if (Time.unscaledTime - _lastLogRead > 1f)
            {
                _lastLogRead = Time.unscaledTime;
                try
                {
                    string dir = Path.Combine(Application.persistentDataPath, "Logs");
                    if (Directory.Exists(dir))
                    {
                        string[] files = Directory.GetFiles(dir, "*.txt");
                        if (files.Length > 0)
                        {
                            Array.Sort(files, delegate(string a, string b) { return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)); });
                            string txt = File.ReadAllText(files[0]);
                            int ix = txt.LastIndexOf("不明なボタンスキン");
                            if (ix >= 0)
                            {
                                int len = Math.Min(90, txt.Length - ix);
                                _logHint = txt.Substring(ix, len).Replace("\n", " ").Replace("\r", " ");
                            }
                            else if (txt.Length > 300)
                            {
                                _logHint = txt.Substring(txt.Length - 300).Replace("\n", " ");
                            }
                            else
                            {
                                _logHint = txt.Replace("\n", " ");
                            }
                        }
                    }
                }
                catch { }
            }
            List<string> errs = null;
            lock (_errLines) { if (_errLines.Count > 0) errs = new List<string>(_errLines); }
            if (errs != null)
            {
                float pw = Screen.width * 0.88f;
                float ph = Mathf.Min(Screen.height * 0.78f, 170f * scale + errs.Count * 170f * scale);
                Rect pr = new Rect((Screen.width - pw) * 0.5f, Screen.height * 0.10f, pw, ph);
                GUI.color = new Color(0f, 0f, 0f, 0.78f);
                GUI.Box(pr, "");
                GUI.color = Color.white;
                var st = new GUIStyle(GUI.skin.label);
                st.fontSize = Mathf.RoundToInt(13f * scale);
                st.wordWrap = true;
                st.normal.textColor = new Color(1f, 0.55f, 0.5f, 1f);
                string state = "scene=" + SceneManager.GetActiveScene().name + "  MTRX.prepared=" + XX.MTRX.prepared + "  KA=" + (XX.IN.KA != null);
                string body = "AIC build 25\n" + state + (_logHint.Length > 0 ? ("\nLOG: " + _logHint) : "") + "\n" + string.Join("\n", errs.ToArray());
                GUI.Label(new Rect(pr.x + 24f, pr.y + 16f, pr.width - 48f, pr.height - 32f), body, st);
            }
        }
    }
}
