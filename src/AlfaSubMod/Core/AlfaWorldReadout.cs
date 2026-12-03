using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AlfaSubMod.Core
{
    internal static class AlfaWorldReadout
    {
        internal static TextMeshProUGUI Create(Transform parent, string name, Vector3 position,
            Quaternion rotation, Vector2 meters, float fontSize)
        {
            var display = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(Image));
            display.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rect = display.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.localPosition = position;
            rect.localRotation = rotation;
            rect.localScale = Vector3.one * 0.001f;
            rect.sizeDelta = meters * 1000f;
            var glass = display.GetComponent<Image>();
            glass.raycastTarget = false;
            glass.color = new Color(0.018f, 0.075f, 0.11f, 1f);
            var text = AlfaVanillaUiTheme.CreateTmpText(rect, "Readout", "", fontSize,
                AlfaVanillaUiTheme.TextCyan);
            text.margin = new Vector4(4f, 3f, 4f, 3f);
            return text;
        }
    }
}
