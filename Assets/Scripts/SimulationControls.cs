using System;
using System.Collections.Generic;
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
    private const float ButtonHeight = 48f;
    private const float Spacing = 10f;
    private const float Margin = 20f;

    private Image team_image;
    private Text team_text;
    private int displayed_color = -1;
    private Image blur_image;
    private Text blur_text;
    private Transform[] blur_colliders;
    private bool blur_enabled;
    private bool native_missing;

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
        if (team_text == null || native_missing)
        {
            return;
        }
        try
        {
            if (SimNative.sim_embed_get_info(out SimNative.SimRobotInfo info) != 0 &&
                info.color_team != displayed_color)
            {
                displayed_color = info.color_team;
                RefreshTeamButton();
            }
        }
        catch (Exception)
        {
            native_missing = true;
        }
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
            ButtonWidth * 3f + TeamButtonWidth + BlurButtonWidth + Spacing * 4f,
            ButtonHeight);
        return rt;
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
