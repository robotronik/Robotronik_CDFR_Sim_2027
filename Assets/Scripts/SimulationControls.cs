using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Builds Start / Pause / Stop / team-color buttons on the scene Canvas and
/// forwards them to the embedded Action Simulator.
/// </summary>
public class SimulationControls : MonoBehaviour
{
    private const float ButtonWidth = 140f;
    private const float TeamButtonWidth = 190f;
    private const float BlurButtonWidth = 170f;
    private const float CaptureButtonWidth = 170f;
    private const float LogButtonWidth = 140f;
    private const float TimeLabelWidth = 160f;
    private const float SpeedLabelWidth = 150f;
    private const float SliderWidth = 270f;
    private const float ButtonHeight = 48f;
    private const float Spacing = 10f;
    private const float Margin = 20f;
    private const float MatchDurationMs = 100000f;

    private Image team_image;
    private Text team_text;
    private int displayed_color = -1;
    private Image blur_image;
    private Text blur_text;
    private Transform[] blur_colliders;
    private bool blur_enabled;
    private bool native_missing;
    private GameObject log_panel;
    private ScrollRect log_scroll;
    private Text log_text;
    private Text speed_label;
    private Text remaining_time_text;
    private float next_log_refresh;
    private int capture_index;
    private bool capturing;

    private void Start()
    {
        Canvas canvas = GetComponent<Canvas>();
        if (canvas == null)
        {
            Debug.LogWarning("SimulationControls needs to be attached to a Canvas.");
            return;
        }

        RectTransform row = CreateRow(canvas.transform);
        CreateButton(row, "Start", new Color(0.16f, 0.55f, 0.25f), 0, ButtonWidth, () => Send("start"));
        CreateButton(row, "Pause", new Color(0.68f, 0.52f, 0.12f), 1, ButtonWidth, () => Send("pause"));
        CreateButton(row, "Stop", new Color(0.62f, 0.18f, 0.18f), 2, ButtonWidth, () => Send("stop"));

        Button team_button = CreateButton(
            row,
            "Team: BLUE",
            new Color(0.12f, 0.35f, 0.72f),
            3,
            TeamButtonWidth,
            ToggleTeam);
        team_image = team_button.targetGraphic as Image;
        team_text = team_button.GetComponentInChildren<Text>();
        RefreshTeamButton();

        Button blur_button = CreateButtonAt(
            row,
            "Blur: OFF",
            new Color(0.35f, 0.35f, 0.35f),
            ButtonWidth * 3f + TeamButtonWidth + Spacing * 4f,
            BlurButtonWidth,
            ToggleBlur);
        blur_image = blur_button.targetGraphic as Image;
        blur_text = blur_button.GetComponentInChildren<Text>();
        ResolveBlurColliders();
        RefreshBlurButton();

        float capture_x = ButtonWidth * 3f + TeamButtonWidth + BlurButtonWidth + Spacing * 5f;
        CreateButtonAt(
            row,
            "Capture",
            new Color(0.22f, 0.32f, 0.55f),
            capture_x,
            CaptureButtonWidth,
            CaptureBoth);
        CreateButtonAt(
            row,
            "Logs",
            new Color(0.30f, 0.30f, 0.38f),
            capture_x + CaptureButtonWidth + Spacing,
            LogButtonWidth,
            ToggleLogs);

        RectTransform speed_row = CreateSpeedRow(canvas.transform);
        remaining_time_text = CreateLabel(speed_row, "TimeLabel", "Time left: 01:40", 0f, TimeLabelWidth);
        speed_label = CreateLabel(speed_row, "SpeedLabel", "Speed: 1.00x",
            TimeLabelWidth + Spacing, SpeedLabelWidth);
        CreateSpeedSlider(speed_row, TimeLabelWidth + SpeedLabelWidth + Spacing * 2f, SliderWidth);
        Time.timeScale = 1f;
    }

    private void OnDestroy()
    {
        Time.timeScale = 1f;
    }

    private void CaptureBoth()
    {
        if (!capturing)
        {
            StartCoroutine(CaptureRoutine());
        }
    }

    private IEnumerator CaptureRoutine()
    {
        capturing = true;
        OnboardCamScript robot = FindCamera("OnboardCam");
        OnboardCamScript mat = FindCamera("MatCam");

        bool mat_was_active = mat != null && mat.gameObject.activeSelf;
        LensDistortionCamera lens = mat != null ? mat.GetComponent<LensDistortionCamera>() : null;
        bool lens_was_enabled = lens != null && lens.enabled;
        if (mat != null)
        {
            mat.gameObject.SetActive(true);
            if (lens != null) lens.enabled = true;
        }

        // Give the mat camera one frame to render into its output texture.
        yield return new WaitForEndOfFrame();

        int index = capture_index++;
        if (robot != null) SaveTexture(robot.outputTexture, $"robot_{index}.png");
        if (mat != null) SaveTexture(mat.outputTexture, $"mat_{index}.png");

        if (lens != null) lens.enabled = lens_was_enabled;
        if (mat != null) mat.gameObject.SetActive(mat_was_active);
        capturing = false;
    }

    private static OnboardCamScript FindCamera(string object_name)
    {
        foreach (OnboardCamScript cam in FindObjectsByType<OnboardCamScript>(
                     FindObjectsInactive.Include,
                     FindObjectsSortMode.None))
        {
            if (cam.name == object_name) return cam;
        }
        return null;
    }

    private static void SaveTexture(RenderTexture rt, string file_name)
    {
        if (rt == null) return;
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        Texture2D tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = previous;

        Directory.CreateDirectory("Captures");
        string path = Path.Combine("Captures", file_name);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Destroy(tex);
        Debug.Log($"Screenshot saved to {Path.GetFullPath(path)}");
    }

    private void ToggleLogs()
    {
        if (log_panel == null) BuildLogPanel();
        bool show = !log_panel.activeSelf;
        log_panel.SetActive(show);
        if (show) RefreshLog();
    }

    private void BuildLogPanel()
    {
        log_panel = new GameObject("RobotLogs", typeof(RectTransform));
        RectTransform root = (RectTransform)log_panel.transform;
        root.SetParent(transform, false);
        root.anchorMin = new Vector2(0f, 1f);
        root.anchorMax = new Vector2(1f, 1f);
        root.pivot = new Vector2(0.5f, 1f);
        root.anchoredPosition = new Vector2(0f, -Margin);
        root.sizeDelta = new Vector2(-2f * Margin, 500f);
        log_panel.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.8f);

        GameObject viewport_go = new GameObject("Viewport", typeof(RectTransform));
        RectTransform viewport = (RectTransform)viewport_go.transform;
        viewport.SetParent(root, false);
        viewport.anchorMin = Vector2.zero;
        viewport.anchorMax = Vector2.one;
        viewport.offsetMin = new Vector2(10f, 10f);
        viewport.offsetMax = new Vector2(-10f, -10f);
        viewport_go.AddComponent<RectMask2D>();

        GameObject content_go = new GameObject("Content", typeof(RectTransform));
        RectTransform content = (RectTransform)content_go.transform;
        content.SetParent(viewport, false);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = Vector2.zero;
        content_go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        log_text = content_go.AddComponent<Text>();
        log_text.font = LoadFont();
        log_text.fontSize = 14;
        log_text.color = Color.white;
        log_text.alignment = TextAnchor.UpperLeft;
        log_text.horizontalOverflow = HorizontalWrapMode.Wrap;
        log_text.verticalOverflow = VerticalWrapMode.Overflow;
        log_text.supportRichText = true;
        log_text.raycastTarget = false;

        log_scroll = log_panel.AddComponent<ScrollRect>();
        log_scroll.viewport = viewport;
        log_scroll.content = content;
        log_scroll.horizontal = false;
        log_scroll.vertical = true;
        log_scroll.movementType = ScrollRect.MovementType.Clamped;
        log_scroll.scrollSensitivity = 32f;
    }

    private void RefreshLog()
    {
        if (log_text == null) return;
        try
        {
            string[] lines = SimNative.sim_embed_get_log().Split('\n');
            int start = Mathf.Max(0, lines.Length - 150);
            StringBuilder builder = new StringBuilder();
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                string color = LogColor(line);
                if (color == null) builder.Append(line);
                else builder.Append("<color=").Append(color).Append('>').Append(line).Append("</color>");
                if (i + 1 < lines.Length) builder.Append('\n');
            }

            bool was_at_bottom = log_scroll == null || log_scroll.verticalNormalizedPosition <= 0.01f;
            log_text.text = builder.ToString();
            if (was_at_bottom && log_scroll != null)
            {
                Canvas.ForceUpdateCanvases();
                log_scroll.verticalNormalizedPosition = 0f;
            }
        }
        catch (Exception exception)
        {
            log_text.text = "<color=#ff6b6b>Logs unavailable: " + exception.Message + "</color>";
        }
    }

    private static string LogColor(string line)
    {
        if (line.Contains("[GREEN]")) return "#5cd65c";
        if (line.Contains("[WARNING]")) return "#ffc857";
        if (line.Contains("[ERROR]")) return "#ff6b6b";
        if (line.Contains("[DEBUG]")) return "#9aa0a6";
        if (line.Contains("[INFO]")) return "#e6e6e6";
        return null;
    }

    private void ResolveBlurColliders()
    {
        List<Transform> found = new List<Transform>();
        foreach (Transform candidate in FindObjectsByType<Transform>(
                     FindObjectsInactive.Include,
                     FindObjectsSortMode.None))
        {
            if (candidate.name == "BlurCollider")
            {
                found.Add(candidate);
            }
        }
        blur_colliders = found.ToArray();
        blur_enabled = blur_colliders.Length > 0 && blur_colliders[0].gameObject.activeSelf;
    }

    private void ToggleBlur()
    {
        blur_enabled = !blur_enabled;
        if (blur_colliders != null)
        {
            foreach (Transform collider in blur_colliders)
            {
                if (collider != null)
                {
                    collider.gameObject.SetActive(blur_enabled);
                }
            }
        }
        RefreshBlurButton();
    }

    private void RefreshBlurButton()
    {
        if (blur_text == null || blur_image == null)
        {
            return;
        }
        blur_text.text = blur_enabled ? "Blur: ON" : "Blur: OFF";
        blur_image.color = blur_enabled
            ? new Color(0.16f, 0.55f, 0.25f)
            : new Color(0.35f, 0.35f, 0.35f);
    }

    private void Update()
    {
        if (log_panel != null && log_panel.activeSelf &&
            Time.unscaledTime >= next_log_refresh)
        {
            next_log_refresh = Time.unscaledTime + 0.25f;
            RefreshLog();
        }
        if (native_missing)
        {
            return;
        }
        try
        {
            if (SimNative.sim_embed_get_info(out SimNative.SimRobotInfo info) != 0)
            {
                if (team_text != null && info.color_team != displayed_color)
                {
                    displayed_color = info.color_team;
                    RefreshTeamButton();
                }
                RefreshRemainingTime(info);
            }
        }
        catch (Exception)
        {
            native_missing = true;
        }
    }

    private void RefreshRemainingTime(SimNative.SimRobotInfo info)
    {
        if (remaining_time_text == null)
        {
            return;
        }
        int seconds = Mathf.CeilToInt(
            Mathf.Max(0f, (MatchDurationMs - (float)info.elapsed_ms) / 1000f));
        remaining_time_text.text = $"Time left: {seconds / 60:00}:{seconds % 60:00}";
    }

    private void ToggleTeam()
    {
        int next = displayed_color == 1 ? 2 : 1;
        try
        {
            SimNative.sim_embed_set_robot_color(next);
            displayed_color = next;
            RefreshTeamButton();
        }
        catch (Exception exception)
        {
            native_missing = true;
            Debug.LogWarning($"SimulationControls: team toggle failed: {exception.Message}");
        }
    }

    private void RefreshTeamButton()
    {
        if (team_text == null || team_image == null)
        {
            return;
        }
        switch (displayed_color)
        {
            case 1:
                team_text.text = "Team: BLUE";
                team_image.color = new Color(0.12f, 0.35f, 0.72f);
                break;
            case 2:
                team_text.text = "Team: YELLOW";
                team_image.color = new Color(0.82f, 0.62f, 0.10f);
                break;
            default:
                team_text.text = "Team: ...";
                team_image.color = new Color(0.35f, 0.35f, 0.35f);
                break;
        }
    }

    private static RectTransform CreateRow(Transform parent)
    {
        GameObject go = new GameObject("SimulationControls", typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(Margin, Margin);
        rt.sizeDelta = new Vector2(
            ButtonWidth * 3f + TeamButtonWidth + BlurButtonWidth + CaptureButtonWidth + LogButtonWidth +
            Spacing * 6f,
            ButtonHeight);
        return rt;
    }

    private static RectTransform CreateSpeedRow(Transform parent)
    {
        GameObject go = new GameObject("SimulationSpeed", typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(Margin, Margin + ButtonHeight + Spacing);
        rt.sizeDelta = new Vector2(
            TimeLabelWidth + SpeedLabelWidth + SliderWidth + Spacing * 2f,
            ButtonHeight);
        return rt;
    }

    private static Text CreateLabel(Transform parent, string object_name, string value, float x, float width)
    {
        GameObject go = new GameObject(object_name, typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(x, 0f);
        rt.sizeDelta = new Vector2(width, ButtonHeight);

        Text text = go.AddComponent<Text>();
        text.font = LoadFont();
        text.fontSize = 20;
        text.text = value;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        Outline outline = go.AddComponent<Outline>();
        outline.effectColor = Color.black;
        return text;
    }

    private void CreateSpeedSlider(Transform parent, float x, float width)
    {
        GameObject go = new GameObject("SpeedSlider", typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(x, 0f);
        rt.sizeDelta = new Vector2(width, ButtonHeight);

        Slider slider = go.AddComponent<Slider>();

        GameObject background = new GameObject("Background", typeof(RectTransform));
        RectTransform background_rt = background.GetComponent<RectTransform>();
        background_rt.SetParent(rt, false);
        background_rt.anchorMin = new Vector2(0f, 0.35f);
        background_rt.anchorMax = new Vector2(1f, 0.65f);
        background_rt.offsetMin = Vector2.zero;
        background_rt.offsetMax = Vector2.zero;
        Image background_image = background.AddComponent<Image>();
        background_image.color = new Color(0.2f, 0.2f, 0.25f, 0.95f);

        GameObject fill_area = new GameObject("Fill Area", typeof(RectTransform));
        RectTransform fill_area_rt = fill_area.GetComponent<RectTransform>();
        fill_area_rt.SetParent(rt, false);
        fill_area_rt.anchorMin = new Vector2(0f, 0.35f);
        fill_area_rt.anchorMax = new Vector2(1f, 0.65f);
        fill_area_rt.offsetMin = Vector2.zero;
        fill_area_rt.offsetMax = Vector2.zero;

        GameObject fill = new GameObject("Fill", typeof(RectTransform));
        RectTransform fill_rt = fill.GetComponent<RectTransform>();
        fill_rt.SetParent(fill_area_rt, false);
        fill_rt.sizeDelta = new Vector2(10f, 0f);
        Image fill_image = fill.AddComponent<Image>();
        fill_image.color = new Color(0.24f, 0.55f, 0.85f, 1f);

        GameObject handle_area = new GameObject("Handle Slide Area", typeof(RectTransform));
        RectTransform handle_area_rt = handle_area.GetComponent<RectTransform>();
        handle_area_rt.SetParent(rt, false);
        handle_area_rt.anchorMin = Vector2.zero;
        handle_area_rt.anchorMax = Vector2.one;
        handle_area_rt.offsetMin = new Vector2(10f, 0f);
        handle_area_rt.offsetMax = new Vector2(-10f, 0f);

        GameObject handle = new GameObject("Handle", typeof(RectTransform));
        RectTransform handle_rt = handle.GetComponent<RectTransform>();
        handle_rt.SetParent(handle_area_rt, false);
        handle_rt.sizeDelta = new Vector2(20f, 0f);
        Image handle_image = handle.AddComponent<Image>();
        handle_image.color = Color.white;

        slider.fillRect = fill_rt;
        slider.handleRect = handle_rt;
        slider.targetGraphic = handle_image;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0.1f;
        slider.maxValue = 4f;
        slider.value = 1f;
        slider.onValueChanged.AddListener(value =>
        {
            Time.timeScale = value;
            if (speed_label != null)
            {
                speed_label.text = $"Speed: {value:0.00}x";
            }
        });
    }

    private static Button CreateButton(
        RectTransform parent,
        string label,
        Color color,
        int index,
        float width,
        Action onClick)
    {
        return CreateButtonAt(
            parent,
            label,
            color,
            index * (ButtonWidth + Spacing),
            width,
            onClick);
    }

    private static Button CreateButtonAt(
        RectTransform parent,
        string label,
        Color color,
        float x,
        float width,
        Action onClick)
    {
        GameObject go = new GameObject(label + "Button", typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(x, 0f);
        rt.sizeDelta = new Vector2(width, ButtonHeight);

        Image image = go.AddComponent<Image>();
        image.color = color;

        Button button = go.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => onClick());

        GameObject textGo = new GameObject("Text", typeof(RectTransform));
        RectTransform textRt = textGo.GetComponent<RectTransform>();
        textRt.SetParent(go.transform, false);
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = Vector2.zero;
        textRt.offsetMax = Vector2.zero;

        Text text = textGo.AddComponent<Text>();
        text.font = LoadFont();
        text.text = label;
        text.fontSize = 20;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        return button;
    }

    private static Font LoadFont()
    {
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        return font;
    }

    private static void Send(string command)
    {
        try
        {
            switch (command)
            {
                case "start":
                    SimNative.sim_embed_start();
                    break;
                case "pause":
                    SimNative.sim_embed_pause();
                    break;
                case "stop":
                    SimNative.sim_embed_stop();
                    break;
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"SimulationControls: {command} failed: {exception.Message}");
        }
    }
}
