using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

/// <summary>
/// Builds Start / Pause / Stop buttons on the scene Canvas and forwards them to
/// the Action Simulator's REST API (/sim/start, /sim/pause, /sim/stop).
/// </summary>
public class SimulationControls : MonoBehaviour
{
    [SerializeField] private RestApiSync api;
    [SerializeField] private string fallback_base_url = "http://localhost:8080";

    private const float ButtonWidth = 140f;
    private const float ButtonHeight = 48f;
    private const float Spacing = 10f;
    private const float Margin = 20f;

    private void Start()
    {
        Canvas canvas = GetComponent<Canvas>();
        if (canvas == null)
        {
            Debug.LogWarning("SimulationControls needs to be attached to a Canvas.");
            return;
        }

        RectTransform row = CreateRow(canvas.transform);
        CreateButton(row, "Start", new Color(0.16f, 0.55f, 0.25f), 0, () => Send("start"));
        CreateButton(row, "Pause", new Color(0.68f, 0.52f, 0.12f), 1, () => Send("pause"));
        CreateButton(row, "Stop", new Color(0.62f, 0.18f, 0.18f), 2, () => Send("stop"));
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
        rt.sizeDelta = new Vector2(ButtonWidth * 3f + Spacing * 2f, ButtonHeight);
        return rt;
    }

    private static void CreateButton(RectTransform parent, string label, Color color, int index, System.Action onClick)
    {
        GameObject go = new GameObject(label + "Button", typeof(RectTransform));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(index * (ButtonWidth + Spacing), 0f);
        rt.sizeDelta = new Vector2(ButtonWidth, ButtonHeight);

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
        text.fontSize = 22;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
    }

    private static Font LoadFont()
    {
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        return font;
    }

    private string ResolveBaseUrl()
    {
        if (api == null)
            api = FindAnyObjectByType<RestApiSync>();
        string url = api != null ? api.BaseUrl : fallback_base_url;
        return string.IsNullOrEmpty(url) ? null : url.TrimEnd('/');
    }

    private void Send(string command)
    {
        string root = ResolveBaseUrl();
        if (root == null)
        {
            Debug.LogWarning("SimulationControls: no simulator base URL configured.");
            return;
        }
        StartCoroutine(PostCommand(root + "/sim/" + command));
    }

    private IEnumerator PostCommand(string url)
    {
        using (UnityWebRequest request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
        {
            request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = 5;
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success)
                Debug.LogWarning($"SimulationControls: POST {url} failed: {request.error}");
        }
    }
}
